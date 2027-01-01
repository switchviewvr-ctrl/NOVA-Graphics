#define NOMINMAX
#include <windows.h>
#include <d3d11_4.h>
#include <d3d12.h>
#include <wrl/client.h>
#include <nvsdk_ngx.h>
#include <d3dcompiler.h>
#include <filesystem>
#include <mutex>
#include <atomic>
#include <cstdio>
#include <vector>
#include <chrono>
#include <fstream>
using namespace Microsoft::WRL;
#define HR(x) do{auto hr=(x);if(FAILED(hr)){printf("%d %s %08x\n",__LINE__,#x,hr);throw std::runtime_error(std::string(#x)+" hr="+std::to_string(hr));}}while(0)
// Keep a single process-lifetime reference across independent NGX sessions.
// Driver callbacks can outlive a feature, even on the D3D11 rendering path.
static HMODULE driverCore();

struct Bridge{
 ComPtr<ID3D11Device5> a;
 ComPtr<ID3D11DeviceContext4> c;
 ComPtr<ID3D12Device> b;
 ComPtr<ID3D12CommandQueue> q;
 ComPtr<ID3D11Fence> f11;
 ComPtr<ID3D12Fence> f12;
 // Only the producer signals its timeline. A later camera capture must never
 // satisfy a wait for a result that is still in flight on the other queue.
 ComPtr<ID3D11Fence> captured11;
 ComPtr<ID3D12Fence> captured12;
 UINT64 value=0;
 void bind(ID3D11Device* host){
  HR(host->QueryInterface(IID_PPV_ARGS(&a)));
  ComPtr<ID3D11DeviceContext> ctx;host->GetImmediateContext(&ctx);HR(ctx.As(&c));
  ComPtr<IDXGIDevice> dx;HR(a.As(&dx));ComPtr<IDXGIAdapter> adapter;HR(dx->GetAdapter(&adapter));
  HR(D3D12CreateDevice(adapter.Get(),D3D_FEATURE_LEVEL_11_0,IID_PPV_ARGS(&b)));
  D3D12_COMMAND_QUEUE_DESC desc={};desc.Type=D3D12_COMMAND_LIST_TYPE_COMPUTE;HR(b->CreateCommandQueue(&desc,IID_PPV_ARGS(&q)));
  HR(b->CreateFence(0,D3D12_FENCE_FLAG_SHARED,IID_PPV_ARGS(&f12)));
  HANDLE h;HR(b->CreateSharedHandle(f12.Get(),nullptr,GENERIC_ALL,nullptr,&h));
  auto hr0=a->OpenSharedFence(h,IID_PPV_ARGS(&f11));CloseHandle(h);HR(hr0);
  HR(b->CreateFence(0,D3D12_FENCE_FLAG_SHARED,IID_PPV_ARGS(&captured12)));
  HR(b->CreateSharedHandle(captured12.Get(),nullptr,GENERIC_ALL,nullptr,&h));
  hr0=a->OpenSharedFence(h,IID_PPV_ARGS(&captured11));CloseHandle(h);HR(hr0);
 }
 struct Pair{ComPtr<ID3D11Texture2D> view;ComPtr<ID3D12Resource> tex;UINT w,h;ComPtr<ID3D12Resource> buffer;};
 Pair make(UINT w,UINT height,DXGI_FORMAT format){Pair p; p.w=w;p.h=height;
  D3D11_TEXTURE2D_DESC desc={p.w,p.h,1,1,format,{1,0},D3D11_USAGE_DEFAULT,D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS|D3D11_BIND_RENDER_TARGET,0,D3D11_RESOURCE_MISC_SHARED_NTHANDLE|D3D11_RESOURCE_MISC_SHARED};
  HR(a->CreateTexture2D(&desc,nullptr,&p.view));
  ComPtr<IDXGIResource1> dx;HR(p.view.As(&dx));
  HANDLE h;HR(dx->CreateSharedHandle(nullptr,DXGI_SHARED_RESOURCE_READ|DXGI_SHARED_RESOURCE_WRITE,nullptr,&h));
  auto hr0=b->OpenSharedHandle(h,IID_PPV_ARGS(&p.tex));CloseHandle(h);HR(hr0);
  return p;
 }
};
using P=NVSDK_NGX_Parameter;
using H=NVSDK_NGX_Handle;
using L=ID3D12GraphicsCommandList;
using D=ID3D12Device;
using R=NVSDK_NGX_Result;
using V=NVSDK_NGX_Version;
namespace fs=std::filesystem;
extern "C" IMAGE_DOS_HEADER __ImageBase;
fs::path folder(HMODULE m=(HMODULE)&__ImageBase){
 wchar_t name[2048];if(!m||!GetModuleFileNameW(m,name,2048))throw std::runtime_error("module");
 return fs::path(name).parent_path();
}
void logmsg(const char* msg){std::ofstream(folder()/"NovaNeural.log",std::ios::app)<<msg<<std::endl;}
template<class... A> auto api(HMODULE m,const char* key){
 auto f=GetProcAddress(m,(std::string("NVSDK_NGX_D3D12_")+key).c_str());
 if(!f)throw std::runtime_error(key);
 return (R(*)(A...))f;
}
// Preserve signed NGX results in the per-view state. Small negatives are local errors.
struct NRFailure:std::runtime_error{
 int code;
 NRFailure(int c,const std::string& msg):std::runtime_error(msg),code(c){}
};
static HMODULE driverCore(){
 // NGX feature DLLs retain driver callbacks after Shutdown1. Hold one loader
 // reference until process exit, independently of per-device feature lifetimes.
 static HMODULE const driver=[](){
  auto display=GetModuleHandleW(L"nvwgf2umx.dll");
  if(!display)throw NRFailure(-2,"NVIDIA display driver missing");
  auto path=folder(display)/L"_nvngx.dll";
  auto h=LoadLibraryExW(path.c_str(),nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
  if(!h)throw NRFailure(-2,"NGX driver load error "+std::to_string(GetLastError()));
  char line[96];sprintf_s(line,"NOVA retained NGX driver %p",(void*)h);logmsg(line);
  return h;
 }();
 return driver;
}
#define NG(x) do{auto result=(x);if(result!=NVSDK_NGX_Result_Success){char t[256];sprintf_s(t,"NGX line %d result %08x %.160s",__LINE__,(unsigned)result,#x);throw NRFailure(int(result)<0?int(result):-1,t);}}while(0)
struct Job{
 ComPtr<ID3D11Texture2D> in,out,mv;
 int passes,style,reset;
 float strength,tone,detail;
 ComPtr<ID3D11Texture2D> mask;
 float lightGuard;
};
struct Engine:Bridge{
 HMODULE core{},nr{};
 inline static unsigned coreUsers=0,nrUsers=0;
 bool driver=false,ready=false,captureOnly=false,face=false;
 P* par[3]{};H* handle[3]{};
 R(*eval)(L*,const H*,const P*,PFN_NVSDK_NGX_ProgressCallback){};
 Pair images[4],vectors[2];
 ComPtr<ID3D12CommandAllocator> alloc[3];
 ComPtr<L> list;
 UINT64 done[3]{};
 UINT width=0,height=0,index=0;
 int last=0,style=-1;unsigned preset=2;int quality=2;
 void init(ID3D11Device* host,UINT w,UINT h){
  bind(host);width=w;height=h;
  core=driverCore();
  using Id=unsigned long long;
  constexpr Id id=0x4e4f5641;
  auto dir=folder();
  auto initCore=api<Id,const wchar_t*,D*,V>(core,"Init");
  logmsg("core");if(!coreUsers)NG(initCore(id,dir.c_str(),b.Get(),NVSDK_NGX_Version_API));++coreUsers;driver=true;
  nr=LoadLibraryExW((dir/L"nvngx_dlssnr.dll").c_str(),nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
  if(!nr)throw NRFailure(-3,"nvngx_dlssnr.dll load error "+std::to_string(GetLastError()));
  auto start=api<Id,const wchar_t*,D*,V,const P*>(nr,"Init_Ext");
  logmsg("init");if(!nrUsers)NG(start(id,dir.c_str(),b.Get(),NVSDK_NGX_Version_API,nullptr));++nrUsers;ready=true;
  logmsg("eval");eval=api<L*,const H*,const P*,PFN_NVSDK_NGX_ProgressCallback>(nr,"EvaluateFeature");
  for(auto& x:alloc)HR(b->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_COMPUTE,IID_PPV_ARGS(&x)));
  HR(b->CreateCommandList(0,D3D12_COMMAND_LIST_TYPE_COMPUTE,alloc[0].Get(),nullptr,IID_PPV_ARGS(&list)));
  HR(list->Close());
  for(auto& im:images)im=make(w,h,DXGI_FORMAT_R16G16B16A16_FLOAT);
  for(auto& motion:vectors)motion=make(w,h,DXGI_FORMAT_R16G16_FLOAT);
  logmsg("NOVA compute queue / double buffer / preset 2 / second pass local tone off");
 }
 void create(int i){
  P*& p=par[i];NG(api<P**>(core,"AllocateParameters")(&p));
  p->Set("CreationNodeMask",1u);p->Set("VisibilityNodeMask",1u);
  p->Set("DLSSNR.Width",width);p->Set("DLSSNR.Height",height);
  p->Set("DLSSNR.Hint.Render.Preset",preset);p->Set("DLSSNR.ScalingRatio",1.f);
  p->Set("PerfQualityValue",quality);
  auto makeFeature=api<L*,NVSDK_NGX_Feature,P*,H**>(nr,"CreateFeature");
  NG(makeFeature(list.Get(),NVSDK_NGX_Feature_Reserved18,p,&handle[i]));
  logmsg("Created NR pass");
 }
 void wait(UINT64 v){
  if(v && f12->GetCompletedValue()<v)HR(f12->SetEventOnCompletion(v,nullptr));
 }
#include "Color.inl"
 int previousMode=0;

 void run(const Job& job){
  Job j=job;
  // Three-pass mode uses two evaluations and extrapolates the third.
  if(j.passes==3){j.passes=2;j.reset|=8;}
  const int mode=j.reset&8;
  if(mode!=previousMode){j.reset|=1;previousMode=mode;}
  auto& slot=alloc[index];wait(done[index]);HR(slot->Reset());HR(list->Reset(slot.Get(),nullptr));
  unsigned bank=unsigned(value&1);
  Pair* rgb=images+2*bank;
  auto& motion=vectors[bank];
  transfer(j,true,bank);

  HR(c->Signal(captured11.Get(),++value));c->Flush();HR(q->Wait(captured12.Get(),value));
  constexpr auto read=D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,write=D3D12_RESOURCE_STATE_UNORDERED_ACCESS,idle=D3D12_RESOURCE_STATE_COMMON;
  auto change=[&](Pair& buf,D3D12_RESOURCE_STATES from,D3D12_RESOURCE_STATES to){
   D3D12_RESOURCE_BARRIER bar={};bar.Transition={buf.tex.Get(),0,from,to};list->ResourceBarrier(1,&bar);
  };
  change(motion,idle,read);
  for(int i=0;i<j.passes;i++){
   if(!handle[i])create(i);
   auto p=par[i];auto& src=rgb[i%2];auto& dst=rgb[1-i%2];
   change(src,i?write:idle,read);change(dst,i?read:idle,write);
   p->Set("DLSSNR.Color",src.tex.Get());p->Set("DLSSNR.Output",dst.tex.Get());
   p->Set("DLSSNR.MVec",motion.tex.Get());
   float step=1.f;
   p->Set("DLSSNR.MVecScaleX",-(float)width*step);p->Set("DLSSNR.MVecScaleY",height*step);
   p->Set("DLSSNR.Intensity",j.strength);p->Set("DLSSNR.LocalToneStrength",i==0 ? j.tone : 0.f);
   p->Set("DLSSNR.LocalStructureStrength",j.detail);p->Set("DLSSNR.GlobalToneStrength",1.f);
   p->Set("DLSSNR.UseAutoMask",1);p->Set("DLSSNR.MaskBlendMode",0u);
   p->Set("DLSSNR.SkinStructureStrength",j.detail);p->Set("DLSSNR.Style",(unsigned)j.style);
   p->Set("DLSSNR.Reset",int((j.reset&1)||i>=last||style!=j.style));p->Set("DLSSNR.Enabled",1);
   p->Set("DLSSNR.UICorrection",0);p->Set("DLSSNR.DepthInverted",1);
   NG(eval(list.Get(),handle[i],p,nullptr));
  }
  auto& target=rgb[j.passes%2];
  change(target,write,idle);change(rgb[1-j.passes%2],read,idle);change(motion,read,idle);
  HR(list->Close());ID3D12CommandList* batch[]={list.Get()};q->ExecuteCommandLists(1,batch);
  HR(q->Signal(f12.Get(),value));done[index]=value;
  // Consume the preceding bank while the GPU evaluates this frame.
  // Never reuse an image from before a cut or a change in pass count.
  HR(c->Wait(f11.Get(),value));transfer(j,false,bank);
  index=(index+1)%3;last=j.passes;style=j.style;
 }
 ~Engine(){logmsg("shutdown");
  try{
   if(q&&f12){HR(q->Signal(f12.Get(),++value));wait(value);}
   for(int i=2;i>=0;i--){
    if(handle[i])api<H*>(nr,"ReleaseFeature")(handle[i]);
    if(par[i])api<P*>(core,"DestroyParameters")(par[i]);
   }
   if(ready&&!--nrUsers)api<D*>(nr,"Shutdown1")(b.Get());
   UINT count=0;if(driver&&!--coreUsers)api<D*,UINT*>(core,"Shutdown1")(b.Get(),&count);
   if(nr)FreeLibrary(nr);
  }catch(...){}
 }
};
#ifdef PROBE
extern "C" __declspec(dllexport) int NovaProbe(int preset,int quality){
 try{
  ComPtr<ID3D11Device> host;
  HR(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&host,nullptr,nullptr));
  Engine e;e.preset=preset;e.quality=quality;e.init(host.Get(),1920,1080);
  Job j{e.make(1920,1080,DXGI_FORMAT_R16G16B16A16_FLOAT).view,e.make(1920,1080,DXGI_FORMAT_R16G16B16A16_FLOAT).view,e.make(1920,1080,DXGI_FORMAT_R16G16_FLOAT).view,3,0,0,1,2,2};
  for(int i=0;i<12;i++)e.run(j);
  e.wait(e.value);
  auto start=GetTickCount64();
  for(int i=0;i<60;i++)e.run(j);
  e.wait(e.value);HR(e.b->GetDeviceRemovedReason());return (int)(GetTickCount64()-start);
 }catch(const std::exception& e){logmsg(e.what());puts(e.what());return 2;}
}
#endif





namespace{
std::mutex guard;
Job pending[128];
unsigned ticket;
Engine* active;
std::atomic<int> status{0};
Engine* windowEngine;
std::atomic<int> windowStatus{0};
Engine* captureEngine;
std::atomic<int> captureStatus{0};
static void dispatchNR(int slot,Engine*& active,std::atomic<int>& status,bool exporting){
 if(slot==-1){
  delete active;active=nullptr;status=0;return;
 }
 if(slot<0||slot>=128)return;
 Job j;
 {std::lock_guard lock(guard);j=std::move(pending[slot]);}
 if(!j.in||!j.out||!j.mv)return;
 ComPtr<ID3D11Device> host;j.in->GetDevice(&host);
 // Earlier frames may already be queued when the first failure reaches Unity.
 if(status>=0)try{
  D3D11_TEXTURE2D_DESC desc{},m{};j.in->GetDesc(&desc);j.mv->GetDesc(&m);
  if(desc.Width!=m.Width||desc.Height!=m.Height||desc.SampleDesc.Count!=1||m.SampleDesc.Count!=1)
    throw NRFailure(-4,"invalid motion buffer");
  if(!active||active->face!=bool(j.reset&4)||active->width!=desc.Width||active->height!=desc.Height||active->a.Get()!=host.Get()){
   delete active;active=nullptr;active=new Engine;
   active->captureOnly=exporting;active->face=bool(j.reset&4);
   active->init(host.Get(),desc.Width,desc.Height);
   char line[160];sprintf_s(line,"NOVA %ux%u format %u motion %u passes %d style %d strength %.2f tone %.2f detail %.2f",desc.Width,desc.Height,desc.Format,m.Format,j.passes,j.style,j.strength,j.tone,j.detail);
   logmsg(line);logmsg(j.passes==3?"NR evaluations 2 + estimate":"NR direct");status=0;
  }
  active->run(j);
  int frame=++status;
  if(frame==1||frame%1000==0)logmsg((std::string(exporting?"Capture NR frames submitted ":"NR frames submitted ")+std::to_string(frame)).c_str());
  return;
 }catch(const NRFailure& e){
  status=e.code;logmsg(e.what());
 }catch(const std::exception& e){
  status=-1;logmsg(e.what());
 }
 {
  ComPtr<ID3D11DeviceContext> ctx;host->GetImmediateContext(&ctx);
  ctx->CopyResource(j.out.Get(),j.in.Get());
 }
}
}
static void __stdcall RenderNR(int slot){
 if(slot==-2){
  dispatchNR(-1,captureEngine,captureStatus,true);
  slot=-1;
 }
 dispatchNR(slot,active,status,false);
}
static void __stdcall RenderWindow(int slot){dispatchNR(slot,windowEngine,windowStatus,true);}
extern "C" __declspec(dllexport) void* NovaWindowEvent(){return (void*)RenderWindow;}
extern "C" __declspec(dllexport) int NovaWindowState(){return windowStatus.load();}
static void __stdcall CaptureNR(int slot){dispatchNR(slot,captureEngine,captureStatus,true);}
extern "C" __declspec(dllexport) void* NovaCaptureEvent(){return (void*)CaptureNR;}
extern "C" __declspec(dllexport) int NovaCaptureState(){return captureStatus.load();}
extern "C" __declspec(dllexport) int NovaNRState(){return status.load();}
extern "C" __declspec(dllexport) void* NovaRenderEvent(){return (void*)RenderNR;}
extern "C" __declspec(dllexport) int NovaNRFrame7(ID3D11Texture2D* src,ID3D11Texture2D* dst,ID3D11Texture2D* mv,ID3D11Texture2D* mask,int passes,int style,int reset,float strength,float tone,float detail,float lightGuard){
 std::lock_guard lock(guard);
 if(!src||!dst||!mv||passes<1||passes>3||status<0)return -1;
 int slot=(++ticket)&127;
 if(pending[slot].in)return -1;
 pending[slot]=Job{src,dst,mv,passes,style,reset,strength,tone,detail,mask,lightGuard};
 return slot;
}



// Keep the previous ABI usable with the correction disabled.
extern "C" __declspec(dllexport) int NovaNRFrame6(ID3D11Texture2D* src,ID3D11Texture2D* dst,ID3D11Texture2D* mv,ID3D11Texture2D* mask,int passes,int style,int reset,float strength,float tone,float detail){
 return NovaNRFrame7(src,dst,mv,mask,passes,style,reset,strength,tone,detail,0.f);
}

#include "SuperResolution.inl"

