#include "bridge.h"
#include <memory>
#include <array>
#include <algorithm>
namespace fs=std::filesystem;
extern "C" IMAGE_DOS_HEADER __ImageBase;
fs::path dir(){wchar_t file[1024];GetModuleFileNameW((HMODULE)&__ImageBase,file,1024);return fs::path(file).parent_path();}
void logpt(std::string s){std::ofstream(dir()/"pt.log",std::ios::app)<<s<<"\n";}
using Res=ComPtr<ID3D12Resource>;
using Tex=ComPtr<ID3D11Texture2D>;
#include "Live.h"
struct Job{std::vector<MeshFrame> meshes;Tex color,z;float data[176];int reset;};
struct Scene{std::vector<int> counts,indices;std::vector<float> tri;};
using S=std::shared_ptr<Scene>;
struct Pending{Job job;S scene;};
std::mutex lockPT;
S current;
Pending jobs[16];
bool used[16]{};
std::atomic<int> state;
struct PT:Bridge{
 S geom;
 ComPtr<ID3D12Device5> dev;
 ComPtr<ID3D12GraphicsCommandList4> list;
 ComPtr<ID3D12CommandAllocator> alloc[3];
 UINT64 done[3]{},submitted=0;
 Pair img,z,out;
 LiveGeometry live; Res staging; Res initial;
 Res tris,idx,blas,tlas,inst,scratch,scratch2,cb[3],g,fx,fxHistory[4],history[4],weights,grad;
 ComPtr<ID3D12DescriptorHeap> heap;
 ComPtr<ID3D12RootSignature> sig;
 ComPtr<ID3D12PipelineState> steps[5];
 int W,H,w,h,frames[2]{};bool stereo=false;UINT stride;
 float matrices[2][16]{};
 void wait(UINT64 v){
  if(v&&f12->GetCompletedValue()<v)HR(f12->SetEventOnCompletion(v,nullptr));
 }
 ~PT(){if(f12&&submitted)f12->SetEventOnCompletion(submitted,nullptr);}
 Res buf(size_t size,bool upload=false,bool accel=false){
  D3D12_HEAP_PROPERTIES hp={upload?D3D12_HEAP_TYPE_UPLOAD:D3D12_HEAP_TYPE_DEFAULT};Res res;
  D3D12_RESOURCE_DESC d={D3D12_RESOURCE_DIMENSION_BUFFER,0,size,1,1,1,DXGI_FORMAT_UNKNOWN,{1,0},D3D12_TEXTURE_LAYOUT_ROW_MAJOR,upload?D3D12_RESOURCE_FLAG_NONE:D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS};
  HR(b->CreateCommittedResource(&hp,D3D12_HEAP_FLAG_NONE,&d,upload?D3D12_RESOURCE_STATE_GENERIC_READ:accel?D3D12_RESOURCE_STATE_RAYTRACING_ACCELERATION_STRUCTURE:D3D12_RESOURCE_STATE_UNORDERED_ACCESS,nullptr,IID_PPV_ARGS(&res)));
  return res;
 }
 void put(Res& r,const void* ptr,size_t n){void* p;HR(r->Map(0,nullptr,&p));memcpy(p,ptr,n);r->Unmap(0,nullptr);}
 void sync(){D3D12_RESOURCE_BARRIER bar={D3D12_RESOURCE_BARRIER_TYPE_UAV};list->ResourceBarrier(1,&bar);}
 void accel(D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS in,Res& dst,Res& temp){
  if(live.rows)in.Flags=D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_ALLOW_UPDATE;
  bool update=dst.Get()!=nullptr;
  if(!update){
  D3D12_RAYTRACING_ACCELERATION_STRUCTURE_PREBUILD_INFO sz={};dev->GetRaytracingAccelerationStructurePrebuildInfo(&in,&sz);
  if(!sz.ResultDataMaxSizeInBytes)throw std::runtime_error("BLAS sizes");
  dst=buf(sz.ResultDataMaxSizeInBytes,false,true);temp=buf(std::max(sz.ScratchDataSizeInBytes,sz.UpdateScratchDataSizeInBytes));}
  D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_DESC d={};d.Inputs=in;d.DestAccelerationStructureData=dst->GetGPUVirtualAddress();d.ScratchAccelerationStructureData=temp->GetGPUVirtualAddress();
  if(update){
   d.SourceAccelerationStructureData=d.DestAccelerationStructureData;
   d.Inputs.Flags|=D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PERFORM_UPDATE;
  }
  list->BuildRaytracingAccelerationStructure(&d,0,nullptr);sync();
 }
 void build(){
  size_t count=geom->tri.size()/12;
  if(!value){
   tris=buf(count*48);initial=buf(count*48,true);put(initial,geom->tri.data(),count*48);
   std::vector<UINT> ids(count*3);for(UINT i=0;i<ids.size();i++)ids[i]=i+i/3;
   idx=buf(ids.size()*4,true);put(idx,ids.data(),ids.size()*4);
  }
  D3D12_RESOURCE_BARRIER bar={};bar.Transition={tris.Get(),0,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,D3D12_RESOURCE_STATE_COPY_DEST};
  if(value)bar.Transition.StateBefore=D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
  list->ResourceBarrier(1,&bar);
  if(!value&&(!live.rows||live.first))list->CopyBufferRegion(tris.Get(),0,initial.Get(),0,(live.rows?live.first:count)*48);
  if(live.rows){
   auto transition=[&](Res& resource,D3D12_RESOURCE_STATES before,D3D12_RESOURCE_STATES after){
    D3D12_RESOURCE_BARRIER b={};b.Transition={resource.Get(),0,before,after};list->ResourceBarrier(1,&b);
   };
   transition(staging,value?D3D12_RESOURCE_STATE_COPY_SOURCE:D3D12_RESOURCE_STATE_UNORDERED_ACCESS,D3D12_RESOURCE_STATE_COPY_DEST);
   transition(live.packed.tex,D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_COPY_SOURCE);
   D3D12_TEXTURE_COPY_LOCATION src={live.packed.tex.Get(),D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX};
   D3D12_TEXTURE_COPY_LOCATION dst={staging.Get(),D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT};
   dst.PlacedFootprint={0,{DXGI_FORMAT_R32G32B32A32_FLOAT,768,live.rows,1,768*16}};
   list->CopyTextureRegion(&dst,0,0,0,&src,nullptr);
   transition(live.packed.tex,D3D12_RESOURCE_STATE_COPY_SOURCE,D3D12_RESOURCE_STATE_COMMON);
   transition(staging,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_COPY_SOURCE);
   list->CopyBufferRegion(tris.Get(),live.first*48,staging.Get(),0,(count-live.first)*48);
  }
  bar.Transition.StateBefore=D3D12_RESOURCE_STATE_COPY_DEST;bar.Transition.StateAfter=D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;list->ResourceBarrier(1,&bar);
  D3D12_RAYTRACING_GEOMETRY_DESC geo={};geo.Flags=D3D12_RAYTRACING_GEOMETRY_FLAG_OPAQUE;
  geo.Triangles={0,DXGI_FORMAT_R32_UINT,DXGI_FORMAT_R32G32B32_FLOAT,UINT(count*3),UINT(count*4),idx->GetGPUVirtualAddress(),{tris->GetGPUVirtualAddress(),12}};
  D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS in={};in.Type=D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_BOTTOM_LEVEL;in.NumDescs=1;in.pGeometryDescs=&geo;
  accel(in,blas,scratch);
  D3D12_RAYTRACING_INSTANCE_DESC desc={};desc.Transform[0][0]=desc.Transform[1][1]=desc.Transform[2][2]=1;desc.InstanceMask=255;desc.AccelerationStructure=blas->GetGPUVirtualAddress();
  if(!value){inst=buf(sizeof(desc),true);put(inst,&desc,sizeof(desc));}
  in.Type=D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_TOP_LEVEL;in.InstanceDescs=inst->GetGPUVirtualAddress();accel(in,tlas,scratch2);
 }
 Res tex(bool full=false){
  Res r;D3D12_HEAP_PROPERTIES hp={D3D12_HEAP_TYPE_DEFAULT};D3D12_RESOURCE_DESC d={D3D12_RESOURCE_DIMENSION_TEXTURE2D,0,UINT64(full?W:w),UINT(full?H:h),1,1,full?DXGI_FORMAT_R16G16B16A16_FLOAT:DXGI_FORMAT_R32G32B32A32_FLOAT,{1,0},D3D12_TEXTURE_LAYOUT_UNKNOWN,D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS};
  HR(b->CreateCommittedResource(&hp,D3D12_HEAP_FLAG_NONE,&d,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,nullptr,IID_PPV_ARGS(&r)));return r;
 }
 void init(ID3D11Device* host,int width,int height,S s){
  geom=s;W=width;H=height;w=(W+2)/3;h=(H+2)/3;
  bind(host);HR(b.As(&dev));D3D12_FEATURE_DATA_D3D12_OPTIONS5 o={};HR(dev->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS5,&o,sizeof(o)));if(o.RaytracingTier<D3D12_RAYTRACING_TIER_1_1)throw std::runtime_error("DXR 1.1 required");
  for(int i=0;i<3;i++){HR(b->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT,IID_PPV_ARGS(&alloc[i])));cb[i]=buf(2048,true);}
  HR(dev->CreateCommandList1(0,D3D12_COMMAND_LIST_TYPE_DIRECT,D3D12_COMMAND_LIST_FLAG_NONE,IID_PPV_ARGS(&list)));
  img=make(W,H,DXGI_FORMAT_R16G16B16A16_FLOAT);z=make(W,H,DXGI_FORMAT_R32_FLOAT);out=make(W,H,DXGI_FORMAT_R16G16B16A16_FLOAT);
  live.init(*this,s->indices,UINT(s->tri.size()/12));if(live.rows)staging=buf(live.rows*768*16);
  g=tex();fx=tex(true);for(int i=0;i<(stereo?4:2);++i){fxHistory[i]=tex();history[i]=tex();}weights=buf(128);grad=buf(128);
  D3D12_ROOT_PARAMETER p[6]{};
  p[0].ParameterType=D3D12_ROOT_PARAMETER_TYPE_CBV;
  for(int i=1;i<=2;i++){p[i].ParameterType=D3D12_ROOT_PARAMETER_TYPE_SRV;p[i].Descriptor.ShaderRegister=i-1;}
  D3D12_DESCRIPTOR_RANGE ranges[]={{D3D12_DESCRIPTOR_RANGE_TYPE_SRV,1,2,0,0},{D3D12_DESCRIPTOR_RANGE_TYPE_UAV,4,11,0,1},{D3D12_DESCRIPTOR_RANGE_TYPE_UAV,4,0,0,5}};
  p[3].ParameterType=D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;p[3].DescriptorTable={3,ranges};
  for(int i=4;i<6;i++){p[i].ParameterType=D3D12_ROOT_PARAMETER_TYPE_UAV;p[i].Descriptor.ShaderRegister=i;}
  D3D12_ROOT_SIGNATURE_DESC d={6,p};ComPtr<ID3DBlob> blob,err;
  HR(D3D12SerializeRootSignature(&d,D3D_ROOT_SIGNATURE_VERSION_1,&blob,&err));HR(b->CreateRootSignature(0,blob->GetBufferPointer(),blob->GetBufferSize(),IID_PPV_ARGS(&sig)));
  D3D12_DESCRIPTOR_HEAP_DESC hd={D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,stereo?36u:18u,D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE};
  HR(b->CreateDescriptorHeap(&hd,IID_PPV_ARGS(&heap)));stride=b->GetDescriptorHandleIncrementSize(hd.Type);
  auto ptr=heap->GetCPUDescriptorHandleForHeapStart();
  for(int i=0;i<(stereo?4:2);i++){
   for(auto r:{img.tex}){b->CreateShaderResourceView(r.Get(),nullptr,ptr);ptr.ptr+=stride;}
   for(auto r:{z.tex,fx,fxHistory[i],fxHistory[i^1],g,out.tex,history[i],history[i^1]}){b->CreateUnorderedAccessView(r.Get(),nullptr,nullptr,ptr);ptr.ptr+=stride;}
  }
  int i=0;for(auto name:{"trace","learn","smoothGI","combine","reflectHQ"}){
   std::ifstream f(dir()/(std::string(name)+".bin"),std::ios::binary);
   std::vector<char> code((std::istreambuf_iterator<char>(f)),{});
   D3D12_COMPUTE_PIPELINE_STATE_DESC ps={};ps.pRootSignature=sig.Get();ps.CS={code.data(),code.size()};
   HR(b->CreateComputePipelineState(&ps,IID_PPV_ARGS(&steps[i])));i++;
  }
  logpt("DXR "+std::to_string(w)+"x"+std::to_string(h)+" triangles "+std::to_string(geom->tri.size()/12));
 }
 void run(Job& j){
  int i=int(value%3);wait(done[i]);
  HR(alloc[i]->Reset());HR(list->Reset(alloc[i].Get(),nullptr));if(value>=3)initial.Reset();
  live.gather(c.Get(),a.Get(),j.meshes,geom->counts);
  if(!value||live.rows)build();
  // Bits 0/1/2 denote reset, right eye and stereo respectively.
  int eye=(j.reset>>1)&1;
  int& frame=frames[eye];auto& prev=matrices[eye];
  if(j.reset&1)frame=0;
  c->CopyResource(img.view.Get(),j.color.Get());c->CopyResource(z.view.Get(),j.z.Get());
  HR(c->Signal(captured11.Get(),++value));c->Flush();HR(q->Wait(captured12.Get(),value));
  struct Params{float data[176];} par{};
  memcpy(par.data,j.data,sizeof(j.data));memcpy(par.data+32,prev,64);memcpy(prev,j.data,64);
  par.data[52]=float(W);par.data[53]=float(H);par.data[54]=float(w);par.data[55]=float(h);par.data[58]=float(frame);
  int scale=j.data[158]>0?std::clamp(int(j.data[163]),33,100):33;
  int rw=(W*scale+99)/100,rh=(H*scale+99)/100;
  par.data[164]=scale>33?float(rw):0;par.data[165]=scale>33?float(rh):0;
  // Geometry is packed as environment followed by live skin and clothes.
  par.data[166]=float(live.rows?live.first:geom->tri.size()/12);
  put(cb[i],&par,sizeof(par));
  auto bindAll=[&](){
   list->SetComputeRootSignature(sig.Get());ID3D12DescriptorHeap* heaps[]={heap.Get()};list->SetDescriptorHeaps(1,heaps);
   list->SetComputeRootConstantBufferView(0,cb[i]->GetGPUVirtualAddress());list->SetComputeRootShaderResourceView(1,tlas->GetGPUVirtualAddress());list->SetComputeRootShaderResourceView(2,tris->GetGPUVirtualAddress());
   auto h0=heap->GetGPUDescriptorHandleForHeapStart();h0.ptr+=(eye*2+frame%2)*9*stride;list->SetComputeRootDescriptorTable(3,h0);
   list->SetComputeRootUnorderedAccessView(4,weights->GetGPUVirtualAddress());list->SetComputeRootUnorderedAccessView(5,grad->GetGPUVirtualAddress());
  };
  auto dispatch=[&](int shader,UINT x,UINT y){list->SetPipelineState(steps[shader].Get());list->Dispatch((x+7)/8,(y+7)/8,1);sync();};
  auto transition=[&](Pair& v,D3D12_RESOURCE_STATES to,bool back){D3D12_RESOURCE_BARRIER bar={};bar.Transition={v.tex.Get(),0,D3D12_RESOURCE_STATE_COMMON,to};if(back)std::swap(bar.Transition.StateBefore,bar.Transition.StateAfter);list->ResourceBarrier(1,&bar);};
  auto shared=[&](bool back){transition(img,D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,back);transition(z,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,back);transition(out,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,back);};
  shared(false);bindAll();
  dispatch(1,8,1);dispatch(0,w,h);
  dispatch(2,w,h);
  // smoothGI has consumed surface, so it can now hold the reflection plane.
  if(scale>33)dispatch(4,rw,rh);
  dispatch(3,W,H);shared(true);HR(list->Close());
  ID3D12CommandList* cmds[]={list.Get()};q->ExecuteCommandLists(1,cmds);
  HR(q->Signal(f12.Get(),value));done[i]=submitted=value;
  HR(c->Wait(f11.Get(),value));c->CopyResource(j.color.Get(),out.view.Get());frame++;state=frame;
  if(frame==1||frame%300==0)logpt("Guiding frame "+std::to_string(frame));
 }
};
static PT* engine=nullptr;
static void __stdcall render(int id){
 try{
  if(id<0){delete engine;engine=nullptr;state=0;return;}
  Pending p;{std::lock_guard guard(lockPT);p=std::move(jobs[id]);used[id]=false;}
  if(!p.scene||state<0)return;
  D3D11_TEXTURE2D_DESC d{};p.job.color->GetDesc(&d);
  bool stereo=(p.job.reset&6)!=0;
  if(!engine||engine->stereo!=stereo||engine->geom!=p.scene||engine->W!=d.Width||engine->H!=d.Height){
   delete engine;engine=nullptr;ComPtr<ID3D11Device> host;p.job.color->GetDevice(&host);
   auto fresh=std::make_unique<PT>();fresh->stereo=stereo;fresh->init(host.Get(),d.Width,d.Height,p.scene);engine=fresh.release();
  }
  engine->run(p.job);
 }catch(std::exception& e){logpt(e.what());state=-1;}
}
#define API extern "C" __declspec(dllexport)
API void* PTEvent(){return (void*)render;}
API int PTState(){return state;}
API void PTSceneV2(float* data,int n,int* ix,int len){auto s=std::make_shared<Scene>();
 s->tri.assign(data,data+n);std::lock_guard guard(lockPT);current=s;}
API void PTSceneLive(float* data,int n,int* ix,int len,int* counts,int m){
 auto s=std::make_shared<Scene>();s->tri.assign(data,data+n);
 if(m){s->counts.assign(counts,counts+m);s->indices.assign(ix,ix+len);}
 std::lock_guard guard(lockPT);current=s;
}
API int PTSubmitLive(ID3D11Texture2D* color,ID3D11Texture2D* z,float* d,int reset,ID3D11Buffer** verts,float* offsets,int m){
 if(!z||!color)return -1;
 D3D11_TEXTURE2D_DESC a{},b{};color->GetDesc(&a);z->GetDesc(&b);
 if((b.Format!=DXGI_FORMAT_R32_FLOAT&&b.Format!=DXGI_FORMAT_R32_TYPELESS)||b.Width!=a.Width||b.Height!=a.Height||b.SampleDesc.Count!=1)return -1;
 std::lock_guard guard(lockPT);
 if(!current||current->counts.size()!=m)return -1;
 for(int k=0;k<m;k++)if(!verts[k])return -1;
 for(int i=0;i<16;i++)if(!used[i]){
 used[i]=true;auto& p=jobs[i];p.scene=current;p.job.meshes.resize(m);
 for(int k=0;k<m;k++){p.job.meshes[k].vertices=verts[k];memcpy(p.job.meshes[k].offset,offsets+3*k,12);}
 p.job.color=color;p.job.z=z;p.job.reset=reset;memcpy(p.job.data,d,sizeof(p.job.data));return i;}return -1;
}