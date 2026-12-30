struct MeshFrame {ComPtr<ID3D11Buffer> vertices;float offset[3];};
struct LiveGeometry{
 Bridge::Pair packed;
 ComPtr<ID3D11ComputeShader> shader;
 ComPtr<ID3D11ShaderResourceView> map;
 ComPtr<ID3D11UnorderedAccessView> dest;
 ComPtr<ID3D11Buffer> params;
 UINT rows=0,first=0;
 struct Control{UINT start,count;float xyz[3];UINT pad[3];};
 void init(Bridge& bridge,const std::vector<int>& indices,UINT count){
  if(indices.empty())return;
  UINT num=UINT(indices.size()/3);
  first=count-num;rows=(num+255)/256;
  packed=bridge.make(768,rows,DXGI_FORMAT_R32G32B32A32_FLOAT);
  auto a=bridge.a.Get();
  HR(a->CreateUnorderedAccessView(packed.view.Get(),nullptr,&dest));
  const char* code=R"(
   StructuredBuffer<uint> ix:register(t0);
   StructuredBuffer<float3> verts:register(t1);
   RWTexture2D<float4> outputMesh:register(u0);
   cbuffer P{uint start,count;float2 xy;float z;uint skin;};
   [numthreads(64,1,1)]void main(uint t:SV_DispatchThreadID){
    if(t>=count)return;
    uint i=start+t;uint2 q=uint2((i%256)*3,i/256);
    float3 off=float3(xy,z);
    float3 a=verts[ix[3*i]]+off,b=verts[ix[3*i+1]]+off,c=verts[ix[3*i+2]]+off;
    outputMesh[q]=float4(a,b.x);
    outputMesh[q+uint2(1,0)]=float4(b.yz,c.xy);
    outputMesh[q+uint2(2,0)]=float4(c.z,skin?float3(.55,-.29,.19):float3(.35,.35,.35));
   })";
  ComPtr<ID3DBlob> blob,error;
  HR(D3DCompile(code,strlen(code),nullptr,nullptr,nullptr,"main","cs_5_0",0,0,&blob,&error));
  HR(a->CreateComputeShader(blob->GetBufferPointer(),blob->GetBufferSize(),nullptr,&shader));
  D3D11_BUFFER_DESC d={UINT(indices.size()*4),D3D11_USAGE_IMMUTABLE,D3D11_BIND_SHADER_RESOURCE,0,D3D11_RESOURCE_MISC_BUFFER_STRUCTURED,4};
  D3D11_SUBRESOURCE_DATA sub={indices.data()};ComPtr<ID3D11Buffer> buf;
  HR(a->CreateBuffer(&d,&sub,&buf));HR(a->CreateShaderResourceView(buf.Get(),nullptr,&map));
  d={sizeof(Control),D3D11_USAGE_DEFAULT,D3D11_BIND_CONSTANT_BUFFER};
  HR(a->CreateBuffer(&d,nullptr,&params));
 }
 void gather(ID3D11DeviceContext* c,ID3D11Device* a,const std::vector<MeshFrame>& meshes,const std::vector<int>& counts){
  if(!rows)return;
  std::vector<ComPtr<ID3D11ShaderResourceView>> views(meshes.size());
  for(size_t i=0;i<meshes.size();i++)HR(a->CreateShaderResourceView(meshes[i].vertices.Get(),nullptr,&views[i]));
  ComPtr<ID3D11ComputeShader> old;ComPtr<ID3D11Buffer> cb;ComPtr<ID3D11UnorderedAccessView> u;
  ID3D11ShaderResourceView* srv[2]{};
  c->CSGetShader(&old,nullptr,nullptr);c->CSGetConstantBuffers(0,1,&cb);c->CSGetUnorderedAccessViews(0,1,&u);c->CSGetShaderResources(0,2,srv);
  c->CSSetShader(shader.Get(),nullptr,0);c->CSSetConstantBuffers(0,1,params.GetAddressOf());c->CSSetUnorderedAccessViews(0,1,dest.GetAddressOf(),nullptr);
  Control ctl{};
  for(size_t i=0;i<meshes.size();i++){
   ctl.count=abs(counts[i]);ctl.pad[0]=counts[i]<0;
   memcpy(ctl.xyz,meshes[i].offset,12);
   c->UpdateSubresource(params.Get(),0,nullptr,&ctl,0,0);
   ID3D11ShaderResourceView* input[]={map.Get(),views[i].Get()};
   c->CSSetShaderResources(0,2,input);c->Dispatch((ctl.count+63)/64,1,1);ctl.start+=ctl.count;
  }
  c->CSSetUnorderedAccessViews(0,1,u.GetAddressOf(),nullptr);c->CSSetShaderResources(0,2,srv);
  c->CSSetConstantBuffers(0,1,cb.GetAddressOf());c->CSSetShader(old.Get(),nullptr,0);
  for(auto v:srv)if(v)v->Release();
 }
};
