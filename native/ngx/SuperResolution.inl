#include <array>
#include <nvsdk_ngx_helpers_d3d.h>
struct SrFrame {
 ComPtr<ID3D11Texture2D> in,out,depth,mv;
 int reset;float x,y,dt;int mode;
};
struct SuperResolution{
 ComPtr<ID3D11Device> dev;
 ComPtr<ID3D11DeviceContext> ctx;
 P* params{};
 struct View{H* feature{};UINT w{},h{},ow{},oh{};int mode=-1;} views[2];
 bool started=false;
 ~SuperResolution(){
  for(auto& v:views)if(v.feature)NVSDK_NGX_D3D11_ReleaseFeature(v.feature);
  if(params)NVSDK_NGX_D3D11_DestroyParameters(params);
  if(started)NVSDK_NGX_D3D11_Shutdown1(dev.Get());
 }
 void run(SrFrame& j){
  // The right eye owns a distinct temporal feature on the same D3D11 device.
  auto& [feature,w,h,ow,oh,mode]=views[(j.reset>>1)&1];
  j.reset&=1;
  D3D11_TEXTURE2D_DESC a{},b{};j.in->GetDesc(&a);j.out->GetDesc(&b);
  if(!started){
   j.in->GetDevice(&dev);dev->GetImmediateContext(&ctx);
   static auto dir=folder();static const wchar_t* path=dir.c_str();
   NVSDK_NGX_FeatureCommonInfo info{};info.PathListInfo.Length=1;info.PathListInfo.Path=&path;
   driverCore();NG(NVSDK_NGX_D3D11_Init(0x4e4f5641,path,dev.Get(),&info));started=true;
   NG(NVSDK_NGX_D3D11_GetCapabilityParameters(&params));
  }
  if(!feature||mode!=j.mode||w!=a.Width||h!=a.Height||ow!=b.Width||oh!=b.Height){
   if(feature){NG(NVSDK_NGX_D3D11_ReleaseFeature(feature));feature=nullptr;}
   w=a.Width;h=a.Height;ow=b.Width;oh=b.Height;
   NVSDK_NGX_DLSS_Create_Params cp{};
   cp.Feature.InWidth=w;cp.Feature.InHeight=h;cp.Feature.InTargetWidth=ow;cp.Feature.InTargetHeight=oh;
   static constexpr auto modes=std::array{NVSDK_NGX_PerfQuality_Value_DLAA,NVSDK_NGX_PerfQuality_Value_MaxQuality,NVSDK_NGX_PerfQuality_Value_Balanced,NVSDK_NGX_PerfQuality_Value_MaxPerf,NVSDK_NGX_PerfQuality_Value_UltraPerformance};
   mode=j.mode;cp.Feature.InPerfQualityValue=modes.at(mode);
   cp.InFeatureCreateFlags=NVSDK_NGX_DLSS_Feature_Flags_MVLowRes|NVSDK_NGX_DLSS_Feature_Flags_DepthInverted|NVSDK_NGX_DLSS_Feature_Flags_IsHDR|NVSDK_NGX_DLSS_Feature_Flags_AutoExposure;
   NG(NGX_D3D11_CREATE_DLSS_EXT(ctx.Get(),&feature,params,&cp));
   j.reset=1;
   char line[128];sprintf_s(line,"NOVA SR %ux%u -> %ux%u mode=%d",w,h,ow,oh,mode);logmsg(line);
  }
  NVSDK_NGX_D3D11_DLSS_Eval_Params ep{};
  ep.Feature.pInColor=j.in.Get();ep.Feature.pInOutput=j.out.Get();
  ep.pInDepth=j.depth.Get();ep.pInMotionVectors=j.mv.Get();
  ep.InMVScaleX=-float(w);ep.InMVScaleY=-float(h);
  ep.InJitterOffsetX=j.x;ep.InJitterOffsetY=j.y;
  ep.InReset=j.reset;ep.InRenderSubrectDimensions={w,h};ep.InPreExposure=1;ep.InExposureScale=1;ep.InFrameTimeDeltaInMsec=j.dt;
  NG(NGX_D3D11_EVALUATE_DLSS_EXT(ctx.Get(),feature,params,&ep));
 }
};
static std::mutex srLock;
static SrFrame srJobs[8];static int srIndex;
static std::atomic<int> srCount{0};
static SuperResolution* srEngine;
static void __stdcall SrRender(int slot){
 if(slot==-1){delete srEngine;srEngine=nullptr;srCount=0;return;}
 if(slot<0||slot>=8)return;
 SrFrame j;
 {std::lock_guard lock(srLock);j=std::move(srJobs[slot]);}
 if(!j.in||srCount<0)return;
 try{
  if(!srEngine)srEngine=new SuperResolution;
  srEngine->run(j);if(++srCount==1)logmsg("NOVA SR evaluated");
 }catch(const std::exception& e){srCount=-1;logmsg(e.what());logmsg("SR failed");}
}
extern "C" __declspec(dllexport) int NovaSRMode(ID3D11Texture2D* src,ID3D11Texture2D* dst,ID3D11Texture2D* depth,ID3D11Texture2D* mv,int reset,float x,float y,float dt,int mode){
 std::lock_guard lock(srLock);int i=(++srIndex)&7;
 if(!src||!dst||!depth||!mv||srJobs[i].in||srCount<0)return -1;
 srJobs[i]=SrFrame{src,dst,depth,mv,reset,x,y,dt,mode};return i;
}
extern "C" __declspec(dllexport) void* NovaSREvent(){return (void*)SrRender;}
extern "C" __declspec(dllexport) int NovaSRState(){return srCount.load();}
