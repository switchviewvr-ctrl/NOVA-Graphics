ComPtr<ID3D11ShaderResourceView> refIn[2];ComPtr<ID3D11UnorderedAccessView> refOut[2];
// Convert Unity linear HDR to display-referred RGB and flip all planes together.
ComPtr<ID3D11ComputeShader> encode,decode,regional,estimate,regionalEstimate;
ComPtr<ID3D11ShaderResourceView> weights;ComPtr<ID3D11Texture2D> maskTex;
ComPtr<ID3DDeviceContextState> own;
ComPtr<ID3D11ShaderResourceView> colorIn,velocityIn,filtered[4];
ComPtr<ID3D11UnorderedAccessView> colorOut[2],mvOut[2],targetOut;
ComPtr<ID3D11Texture2D> cachedIn,cachedOut,cachedMv;
void converters(){
 static const char* kernel=R"(
 Texture2D<float4> firstPass:register(t4);
 Texture2D<float4> mask:register(t3);
 Texture2D<float4> image:register(t0);
 Texture2D<float2> vectors:register(t1);
 RWTexture2D<float4> dest:register(u0);
 RWTexture2D<float2> motion:register(u1);
 Texture2D<float4> orig:register(t2);
 RWTexture2D<float4> saved:register(u2);
float3 lin(float3 x){return lerp(x/12.92,pow((x+.055)/1.055,2.4),step(.04045,x));}
float3 lab(float3 c){
 float3 v=pow(max(0,mul(float3x3(.41222147,.53633254,.05144599,.2119035,.68069955,.10739696,.08830246,.28171884,.6299787),lin(c))),1./3.);
 return mul(float3x3(.21045426,.79361779,-.00407205,1.9779985,-2.4285922,.4505937,.025904,.7827718,-.8086758),v);
}
float3 rgb(float3 v){
 float3 t=mul(float3x3(1,.39633778,.21580376,1,-.10556135,-.06385417,1,-.08948418,-1.29148555),v);
 return saturate(mul(float3x3(4.07674166,-3.30771159,.23096993,-1.268438,2.6097574,-.3413194,-.004196,-.7034186,1.7076147),t*t*t));
}
 [numthreads(16,16,1)]
 void convert(uint3 id:SV_DispatchThreadID){
  uint w,h;dest.GetDimensions(w,h);
  if(id.x>=w||id.y>=h)return;
  uint2 xy=uint2(id.x,h-1-id.y);
  float4 c=image[xy];
  float3 x=saturate(c.rgb);
 #ifdef INPUT
  float3 y=lerp(12.92*x,1.055*pow(x,1./2.4)-0.055,step(.0031308,x));
  saved[id.xy]=float4(y,c.a);
  motion[id.xy]=vectors[xy];
 #else

 #ifdef ESTIMATE
  x=saturate(x+.5*(x-saturate(firstPass[xy].rgb)));
 #endif
 // Suppress alternating luminance introduced by the network, retaining the native strand detail.
 float3 lum=float3(.2126,.7152,.0722);
 float mid=dot(x-orig[xy].rgb,lum);
 float axis=0,diag=0;
 [unroll]for(int j=-1;j<=1;j++)[unroll]for(int i=-1;i<=1;i++){
  if(i==0&&j==0)continue;
  int2 q=clamp(int2(xy)+int2(i,j),0,int2(w,h)-1);
  float3 t=saturate(image[q].rgb);
  #ifdef ESTIMATE
   t=saturate(t+.5*(t-saturate(firstPass[q].rgb)));
  #endif
  float residual=dot(t-orig[q].rgb,lum);
  if(i*j==0)axis+=residual;else diag+=residual;
 }
 axis*=.25;diag*=.25;
 float alt=mid-axis;
 float coherence=saturate(1.55-abs(mid-diag)/(abs(alt)+.003));
 float amp=smoothstep(.002,.016,abs(alt))*coherence;
 x=saturate(x-clamp(.56*alt,-.055,.055)*amp);
 float3 z=lab(x);
 z.yz=lerp(z.yz,lab(orig[xy].rgb).yz,.85);
 float3 y=rgb(z);
 #ifdef REGIONAL
 uint mw,mh;mask.GetDimensions(mw,mh);
 int2 uv=int2((id.xy+.5)*float2(mw,mh)/float2(w,h));
 int2 bound=int2(mw,mh)-1;
 float4 region=mask[uv];float3 control=region.rgb;
 int radius=(int)round(region.a);
 float3 base=lin(orig[xy].rgb),diff=y-base,avg=0;
 [unroll]for(int j=-1;j<=1;j++){
  [unroll]for(int i=-1;i<=1;i++){
   int2 q=clamp(int2(xy)+int2(i,j)*3,0,int2(w,h)-1);
   float3 local=saturate(image[q].rgb);
   #ifdef ESTIMATE
   local=saturate(local+.5*(local-saturate(firstPass[q].rgb)));
   #endif
   avg+=lin(local)-lin(orig[q].rgb);
   control+=mask[clamp(uv+int2(i,j)*radius,0,bound)].rgb;
  }
 }
 control*=.1;
 float tone=dot(avg/9.,float3(.2126,.7152,.0722));
 y=saturate(base+control.r*(diff*control.b+tone*(control.g-control.b)));
 #endif
#endif
  #ifdef INPUT
  dest[id.xy]=float4(y,c.a);
 #else
  #ifdef FACE
   // Independent cube faces can have different inferred exposure at a shared edge.
   float2 faceUV=(id.xy+.5)/float2(w,h);
   float2 edge=min(faceUV,1-faceUV);
   y=lerp(lin(orig[xy].rgb),y,smoothstep(.008,.135,min(edge.x,edge.y)));
  #endif
  dest[id.xy]=float4(y,orig[xy].a);

 #endif
 })";
 auto compile=[&](bool input,bool region,ComPtr<ID3D11ComputeShader>& shader){
  D3D_SHADER_MACRO flags[5]={};int count=0;
  if(&shader==&estimate||&shader==&regionalEstimate)flags[count++]={"ESTIMATE","1"};
  if(input||region)flags[count++]={region?"REGIONAL":"INPUT","1"};
  if(face&&!input)flags[count++]={"FACE","1"};
  ComPtr<ID3DBlob> code,msg;
  HR(D3DCompile(kernel,strlen(kernel),nullptr,flags,nullptr,"convert","cs_5_0",D3DCOMPILE_OPTIMIZATION_LEVEL3,0,&code,&msg));
  HR(a->CreateComputeShader(code->GetBufferPointer(),code->GetBufferSize(),nullptr,&shader));
 };
 compile(true,false,encode);compile(false,false,decode);compile(false,true,regional);
 compile(false,false,estimate);compile(false,true,regionalEstimate);
 D3D_FEATURE_LEVEL lvl=D3D_FEATURE_LEVEL_11_0;
 HR(a->CreateDeviceContextState(a->GetCreationFlags()&D3D11_CREATE_DEVICE_SINGLETHREADED,&lvl,1,D3D11_SDK_VERSION,__uuidof(ID3D11Device),nullptr,&own));
  for(int i=0;i<2;i++){
 D3D11_TEXTURE2D_DESC d={width,height,1,1,DXGI_FORMAT_R16G16B16A16_FLOAT,{1,0},D3D11_USAGE_DEFAULT,D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS};
 ComPtr<ID3D11Texture2D> r;HR(a->CreateTexture2D(&d,nullptr,&r));HR(a->CreateShaderResourceView(r.Get(),nullptr,&refIn[i]));HR(a->CreateUnorderedAccessView(r.Get(),nullptr,&refOut[i]));
 }
 for(int i=0;i<4;i++)HR(a->CreateShaderResourceView(images[i].view.Get(),nullptr,&filtered[i]));
 for(int i=0;i<2;++i){HR(a->CreateUnorderedAccessView(images[2*i].view.Get(),nullptr,&colorOut[i]));
 HR(a->CreateUnorderedAccessView(vectors[i].view.Get(),nullptr,&mvOut[i]));}
}
void transfer(const Job& j,bool input,unsigned bank){
 if(!own){converters();logmsg("NOVA NR OKLab 85% active");}
 if(cachedIn!=j.in||cachedOut!=j.out||cachedMv!=j.mv){
  D3D11_SHADER_RESOURCE_VIEW_DESC d={DXGI_FORMAT_R16G16B16A16_FLOAT,D3D11_SRV_DIMENSION_TEXTURE2D};d.Texture2D.MipLevels=1;
  HR(a->CreateShaderResourceView(j.in.Get(),&d,&colorIn));
  d.Format=DXGI_FORMAT_R16G16_FLOAT;HR(a->CreateShaderResourceView(j.mv.Get(),&d,&velocityIn));
  D3D11_UNORDERED_ACCESS_VIEW_DESC u={DXGI_FORMAT_R16G16B16A16_FLOAT,D3D11_UAV_DIMENSION_TEXTURE2D};
  HR(a->CreateUnorderedAccessView(j.out.Get(),&u,&targetOut));
  cachedIn=j.in;cachedOut=j.out;cachedMv=j.mv;
 }
 if(!input&&maskTex!=j.mask){
  weights.Reset();maskTex=j.mask;
  if(maskTex){D3D11_SHADER_RESOURCE_VIEW_DESC md{};md.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;md.ViewDimension=D3D11_SRV_DIMENSION_TEXTURE2D;md.Texture2D.MipLevels=1;HR(a->CreateShaderResourceView(maskTex.Get(),&md,&weights));}
 }
 ComPtr<ID3DDeviceContextState> prev;c->SwapDeviceContextState(own.Get(),&prev);
 ID3D11ShaderResourceView* src[]={input?colorIn.Get():filtered[2*bank+j.passes%2].Get(),input?velocityIn.Get():nullptr};
 ID3D11UnorderedAccessView* dst[]={input?colorOut[bank].Get():targetOut.Get(),input?mvOut[bank].Get():nullptr};
 bool fast=!input&&(j.reset&8);
 if(fast)c->CSSetShaderResources(4,1,filtered[2*bank+1].GetAddressOf());
 c->CSSetShader(input?encode.Get():fast?(weights?regionalEstimate.Get():estimate.Get()):weights?regional.Get():decode.Get(),nullptr,0);
 c->CSSetShaderResources(0,2,src);c->CSSetUnorderedAccessViews(0,2,dst,nullptr);
 if(input)c->CSSetUnorderedAccessViews(2,1,refOut[bank].GetAddressOf(),nullptr);else c->CSSetShaderResources(2,1,refIn[bank].GetAddressOf());
 if(!input&&weights)c->CSSetShaderResources(3,1,weights.GetAddressOf());
 c->Dispatch((width+15)/16,(height+15)/16,1);
 src[0]=src[1]=nullptr;dst[0]=dst[1]=nullptr;
 c->CSSetShaderResources(0,2,src);c->CSSetUnorderedAccessViews(0,2,dst,nullptr);
 c->CSSetShaderResources(4,2,src);c->CSSetShaderResources(2,2,src);c->CSSetUnorderedAccessViews(2,1,dst,nullptr);
 c->SwapDeviceContextState(prev.Get(),nullptr);
}