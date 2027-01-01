using System;
using System.IO;

using UnityEngine;
using UnityEngine.Rendering;
using System.Runtime.InteropServices;
public partial class Controller{
 internal bool nrRequested;
 internal int nrPercent=100,nrTone=100,nrDetail=100,nrPasses=2,nrStyle;
 const int LightDefault=0;
 internal int lightGuard=LightDefault;
 const int SrDefault=67;
 internal int srPercent=SrDefault;
 int srPreview=SrDefault,srDrag;
 // NGX still needs a quality hint. The actual texture size follows the percentage.
 internal int srMode{get{return srPercent==100?0:srPercent>=63?1:srPercent>=54?2:srPercent>=42?3:4;}}
 static int RenderSize(int size,int percent){
  if(percent==100)return size;
  return Mathf.Max(2,Mathf.RoundToInt(size*percent/200f)*2);
 }
 internal int SrSize(int size){return RenderSize(size,srPercent);}
 void CommitSR(int percent){
  srPreview=Mathf.Clamp(percent,33,100);
  if(srPercent!=srPreview){srPercent=srPreview;Set("NR6.SRPercent",srPercent);}
 }
 void DrawResolution(){
  Rect hit=new Rect(17,207,309,26);
  int id=GUIUtility.GetControlID(FocusType.Passive);
  Event e=Event.current;
  if(e.type==EventType.MouseDown&&e.button==0&&hit.Contains(e.mousePosition)){
   if(e.clickCount==2){CommitSR(SrDefault);e.Use();}
   else{srDrag=GUIUtility.hotControl=id;}
  }
  if(srDrag==id&&GUIUtility.hotControl==id&&e.button==0&&
     (e.type==EventType.MouseDown||e.type==EventType.MouseDrag||e.type==EventType.MouseUp)){
   srPreview=Mathf.RoundToInt(Mathf.Lerp(33,100,TrackPosition(hit,e.mousePosition.x)));
   if(e.type==EventType.MouseUp){GUIUtility.hotControl=srDrag=0;CommitSR(srPreview);}
   e.Use();
  }
  int percent=srDrag==0?srPercent:srPreview;
  Label(new Rect(17,182,200,24),"Render Scale",13,Color.white);
  Label(new Rect(214,182,112,24),percent==100?"100%  DLAA":percent+"%",13,gold,true,TextAnchor.MiddleRight);
  DrawTrack(hit,(percent-33)/67f);
  Label(new Rect(17,232,310,23),XR?"VR / per-eye processing scale":RenderSize(Screen.width,percent)+" x "+RenderSize(Screen.height,percent)+"  ->  "+Screen.width+" x "+Screen.height,13,Color.white);
  Label(new Rect(17,253,310,20),srDrag!=0?"Release to apply":"Double-click to reset to 67%",11,muted);
 }
 internal bool srOn,srFirst,regions;
 internal static IntPtr captureEvent;
 internal static StateFn captureState;
 internal int[] areaAmount=new int[6],areaTone=new int[6],areaDetail=new int[6];
 internal int feather;
 static readonly string[] mainPages={"DLSS","Lighting"},nrPages={"NR","SR","Targeting"};
 static readonly string[] orderNames={"SR -> NR","NR -> SR"};
 static readonly string[] areaLabels={"Scene","Head","Torso","Limbs","Genitals","Clothing"};
 int lastDlssPage;
 static readonly string[] areas={"Scene","Head","Torso","Limbs","Gens","Clothes"};
 int page,area;
 internal static IntPtr srEvent;
 internal delegate int SrFn(IntPtr src,IntPtr dst,IntPtr depth,IntPtr mv,int reset,float x,float y,float dt,int mode);
 internal static SrFn srSubmit;
 internal static StateFn srState;
 internal bool useNR{get{return nrRequested&&nrPercent>0;}}
 void RestoreNR(){
  int legacy=new int[]{100,67,58,50,33}[Num("NR6.SRMode",1,0,4)];
  srPreview=srPercent=Num("NR6.SRPercent",legacy,33,100);
  srOn=Flag("NR6.SR",false);srFirst=Flag("NR6.SRFirst",false);
  regions=Flag("NR6.Regions",false);feather=Num("NR6.Feather",2,0,8);
  for(int i=0;i<6;i++){
   string key="NR6."+areas[i];
   areaAmount[i]=Num(key+".Amount",100,0,100);areaTone[i]=Num(key+".Tone",100,0,200);areaDetail[i]=Num(key+".Detail",100,0,200);
  }
 }

 NovaCameraNR nrCam;
 static readonly string[] nrLooks={"Original","Refined","Stylized"}, nrSteps={"Standard","Enhanced","Ultra"};
 // The driver and other plugins can already have an nvngx.dll loaded.
 // Only load the NOVA adapter from this installation.
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
 static extern IntPtr LoadLibraryExW(string path,IntPtr file,uint flags);
 [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr module);
 static T Export<T>(IntPtr module,string symbol) where T:class {
  var address=GetProcAddress(module,symbol);
  if(address==IntPtr.Zero)throw new EntryPointNotFoundException("nvngx.dll missing "+symbol+". Install matching NOVA files.");
  return (T)(object)Marshal.GetDelegateForFunctionPointer(address,typeof(T));
 }
 static IntPtr EventAddress(IntPtr module,string symbol){
  var address=Export<EventFn>(module,symbol)();
  if(address==IntPtr.Zero)throw new EntryPointNotFoundException(symbol+" returned no render callback");
  return address;
 }
 internal static IntPtr windowEvent;
 internal static StateFn windowState;
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
 static extern uint GetModuleFileNameW(IntPtr module,System.Text.StringBuilder buffer,int size);
 static void BindBridge(string path){
  // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32
  var module=LoadLibraryExW(Path.GetFullPath(path),IntPtr.Zero,0x1100);
  if(module==IntPtr.Zero){
   int code=Marshal.GetLastWin32Error();
   throw new DllNotFoundException(path+" or dependency unavailable (Win32 "+code+")");
  }
  try{
   var loaded=new System.Text.StringBuilder(32768);
   var size=GetModuleFileNameW(module,loaded,loaded.Capacity);
   if(size==0||size>=loaded.Capacity||!string.Equals(Path.GetFullPath(path),loaded.ToString(),StringComparison.OrdinalIgnoreCase))
    throw new EntryPointNotFoundException("Expected "+path+" but loaded "+loaded);
   var queue=Export<FrameFn>(module,"NovaNRFrame7");
   var nr=Export<StateFn>(module,"NovaNRState");
   var submit=Export<SrFn>(module,"NovaSRMode");
   var sr=Export<StateFn>(module,"NovaSRState");
   var capture=Export<StateFn>(module,"NovaCaptureState");
   var srCallback=EventAddress(module,"NovaSREvent");
   var captureCallback=EventAddress(module,"NovaCaptureEvent");
   var window=Export<StateFn>(module,"NovaWindowState");
   var windowCallback=EventAddress(module,"NovaWindowEvent");
   var renderCallback=EventAddress(module,"NovaRenderEvent");
   // Publish only a complete binding. Unity can retain the callbacks until exit.
   windowState=window;windowEvent=windowCallback;
   enqueue=queue;nrState=nr;srSubmit=submit;srState=sr;captureState=capture;
   srEvent=srCallback;captureEvent=captureCallback;nrEvent=renderCallback;
  }catch{FreeLibrary(module);throw;}
 }

 internal static IntPtr nrEvent;
 delegate IntPtr EventFn();
 internal delegate int FrameFn(IntPtr src,IntPtr dst,IntPtr motion,IntPtr mask,int passes,int style,int reset,float amount,float tone,float detail,float guard);
 internal delegate int StateFn();
 internal static FrameFn enqueue;
 internal static StateFn nrState;
 string nrFault="";
 bool verifiedNR,verifiedSR;
 int lastNRFailure;
 int NRStatus(){
  if(!nrCam||portable)return 0;
  int main=nrState();
  if(XR&&main>=0){int eye=captureState();if(eye<0)return eye;}
  return main;
 }
 static string NRReason(int state){
  switch(unchecked((uint)state)){
   case 0xBAD00001:return "NR unsupported by this setup";
   case 0xBAD00002:return "NGX platform error";
   case 0xBAD00004:return "NGX feature missing";
   case 0xBAD00007:case 0xBAD0000B:return "NGX initialization failed";
   case 0xBAD00008:case 0xBAD0000E:return "Unsupported image format";
   case 0xBAD0000C:return "Update NVIDIA driver or runtime";
   case 0xBAD0000D:return "VRAM full. Lower resolution";
   case 0xBAD0000F:return "Check NGX folder permissions";
   case 0xBAD00011:return "NGX access denied";
  }
  if(state==-2)return "Check NVIDIA driver installation";
  if(state==-3)return "Cannot load nvngx_dlssnr.dll";
  if(state==-4)return "Invalid motion buffer";
  return state==-1?"See NovaNeural.log":"NGX error "+state.ToString("X8");
 }
 void RetryNR(){
  nrFault="";
  if(NRStatus()>=0)return;
  // Recreate both eyes together on the render thread. SR has a separate history.
  GL.IssuePluginEvent(nrEvent,XR?-2:-1);
  // TickNR clears the logged code once the render thread acknowledges the reset.
 }

 void TickNR(){
  Camera cam=sceneCamera;
  if((!useNR&&!srOn)||!live||!cam||!SuperController.singleton||SuperController.singleton.isLoading){
   ReleaseNR();return;
  }
  if(nrFault!="")return;
  int state=useNR?NRStatus():0;
  if(state<0&&lastNRFailure!=state)
   Doorstop.Entrypoint.Log("Neural Rendering - "+NRReason(state)+" state="+state.ToString("X8")+" GPU="+SystemInfo.graphicsDeviceName+" "+SystemInfo.graphicsDeviceVersion+" See BepInEx/NOVA/NR/NovaNeural.log");
  lastNRFailure=state<0?state:0;
  if(nrCam&&nrCam.gameObject==cam.gameObject&&(!useNR||verifiedNR)&&(!srOn||verifiedSR||portable))return;
  ReleaseNR();
  try{
   if(portable&&SystemInfo.graphicsDeviceType==GraphicsDeviceType.Direct3D11){InitPortable();verifiedNR=true;nrCam=cam.gameObject.AddComponent<NovaCameraNR>();nrCam.owner=this;return;}
   if(SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D11||SystemInfo.graphicsDeviceVendorID!=0x10de)
    throw new NotSupportedException("NVIDIA D3D11 required");
   string dir=Path.Combine(Doorstop.Entrypoint.Root,"NR");
   string dll=Path.Combine(dir,"nvngx.dll");
   if(nrEvent==IntPtr.Zero&&!File.Exists(dll))throw new FileNotFoundException("Missing nvngx.dll. Extract the full NOVA ZIP.",dll);
   if(srOn&&!File.Exists(Path.Combine(dir,"nvngx_dlss.dll")))throw new FileNotFoundException("Missing nvngx_dlss.dll");
   if(srOn)verifiedSR=true;
   if(useNR&&!verifiedNR){
    if(!File.Exists(Path.Combine(dir,"nvngx_dlssnr.dll")))throw new FileNotFoundException("Missing nvngx_dlssnr.dll");
    using(var sha=System.Security.Cryptography.SHA256.Create())
    using(var f=File.OpenRead(Path.Combine(dir,"nvngx_dlssnr.dll")))
     if(BitConverter.ToString(sha.ComputeHash(f)).Replace("-","")!="2BC19BC09A7B89DD44F73E2AC0108FCC586E2154BDD0830F242F4F040E28789F")
      throw new InvalidDataException("NR DLL mismatch. Reinstall ZIP");
    verifiedNR=true;
   }
   if(nrEvent==IntPtr.Zero)BindBridge(dll);
   nrCam=cam.gameObject.AddComponent<NovaCameraNR>();nrCam.owner=this;
   Doorstop.Entrypoint.Log("NOVA NR attached "+cam.name+" "+QualitySettings.activeColorSpace+" x"+nrPasses+" tone="+nrTone+" structure="+nrDetail);
  }catch(Exception e){Doorstop.Entrypoint.Log(e.ToString());nrFault=e is EntryPointNotFoundException?"NOVA files mismatch. Reinstall ZIP":e is FileNotFoundException||e is InvalidDataException||e is NotSupportedException?e.Message:"NOVA unavailable. Check BepInEx log";}
 }
 void ReleaseNR(){
  if(nrCam){nrCam.enabled=false;Destroy(nrCam);nrCam=null;}
 }
 void NrSlider(int y,string label,string key,ref int value,int max,int resetValue=100){
  Label(new Rect(17,y,103,23),label,12,Color.white);
  int v=Mathf.RoundToInt(Track(new Rect(124,y,150,23),value,0,max,resetValue));
  if(v!=value){value=v;Set(key,v);Changed();}
  Label(new Rect(277,y,52,23),value+"%",12,gold,true,TextAnchor.MiddleRight);
 }
 string CameraNotice(){
  if(!power)return "NOVA is off";
  if(compare)return "VaM preview    F6 to return";

  if(!SuperController.singleton||SuperController.singleton.isLoading)return "Waiting for scene";
  if(XR&&!sceneCamera)return "Waiting for VR camera";
  if(nrFault!="")return nrFault;
  return !nrCam?"Waiting for camera":"";
 }
 int LookRow(int y,string title,string[] choices,int current){
  Label(new Rect(17,y,58,25),title,12,Color.white);
  for(int i=0;i<choices.Length;i++)
   if(Button(new Rect(77+i*84,y,81,25),choices[i],current==i))return i;
  return current;
 }
 void DrawNRPage(){
  string notice=CameraNotice();
  if(page<3)lastDlssPage=page;
  int nav=Options(85,mainPages,page==3?1:0);
  if(nav==1){page=3;DrawLighting();return;}
  page=lastDlssPage=Options(118,nrPages,lastDlssPage);
  if(page==1){
   if(Switch(151,"DLSS Super Resolution",ref srOn)){nrFault="";Set("NR6.SR",srOn);}
   DrawResolution();
   Label(new Rect(17,278,130,25),"Processing Order",12,Color.white);
   for(int i=0;i<2;i++){
    bool before=i==1;
    if(Button(new Rect(151+i*89,278,86,25),orderNames[i],srFirst==before)&&srFirst!=before){
     srFirst=before;Set("NR6.SRFirst",srFirst);
    }
   }
   int st=nrCam?srState():0;
   Label(new Rect(17,310,315,24),!srOn?"DLSS SR off":notice!=""?notice:st<0?"DLSS SR unavailable":st==0?"Starting DLSS SR":srPercent==100?"DLAA active":"Active   /   "+srPercent+"%",12,gold,true);
   if(srOn&&useNR&&notice==""&&st>0){
    Label(new Rect(17,338,312,24),srFirst?"Neural Rendering runs before SR.":"Neural Rendering runs after SR.",12,muted);
   }
   return;
  }
  if(page==2){
   if(Switch(151,"Selective Enhancement",ref regions))Set("NR6.Regions",regions);
   for(int i=0;i<6;i++)if(Button(new Rect(17+i%3*105,182+i/3*28,101,25),areaLabels[i],area==i))area=i;
   string key="NR6."+areas[area];
   NrSlider(239,"Effect Strength",key+".Amount",ref areaAmount[area],100);
   NrSlider(266,"Light & Color",key+".Tone",ref areaTone[area],200);
   NrSlider(293,"Detail Strength",key+".Detail",ref areaDetail[area],200);
   Label(new Rect(17,320,103,23),"Edge Softness",12,Color.white);
   int f=Mathf.RoundToInt(Track(new Rect(124,320,150,23),feather,0,8,2));
   if(f!=feather){feather=f;Set("NR6.Feather",f);}
   Label(new Rect(278,320,53,23),f+" px",12,gold);
   Label(new Rect(17,348,315,24),"100% matches the overall NR settings.",11,muted);return;
  }
  if(Switch(151,"Neural Rendering",ref nrRequested)){if(nrRequested)RetryNR();else nrFault="";Set("NeuralRendering",nrRequested);}
  int style=LookRow(185,"Look",nrLooks,nrStyle),passes=1+LookRow(319,"Quality",nrSteps,nrPasses-1);
  if(style!=nrStyle||passes!=nrPasses){nrStyle=style;nrPasses=passes;Set("NR4.Style",style);Set("NR4.Passes",passes);Changed();}
  NrSlider(212,"Effect Strength","NRPercent",ref nrPercent,100);
  NrSlider(238,"Light & Color","NR4.Tone",ref nrTone,200);
  NrSlider(264,"Detail Strength","NR4.Detail",ref nrDetail,200);
  NrSlider(290,"Light Guard","NR.LightGuard",ref lightGuard,100,LightDefault);
  int state=NRStatus();
  string status=!nrRequested?"Neural Rendering off":!useNR?"Effect Strength is 0%":notice!=""?notice:state<0?NRReason(state):state==0?"Starting Neural Rendering":"Active";
  bool retry=useNR&&live&&!portable&&((notice==""&&state<0)||nrFault!="");
  Label(new Rect(17,348,retry?249:312,24),status,12,gold,true);
  if(retry&&Button(new Rect(267,348,62,24),"Retry",false))RetryNR();
 }
}
public sealed partial class NovaCameraNR:MonoBehaviour{
 internal Controller owner;
 Camera cam;DepthTextureMode added;
 RenderTexture input,output,motion,depth,low,scaled,bigMotion;
 CommandBuffer cmd;
 Quaternion rot;Vector3 pos;bool fresh=true;
 bool resetNR;
 internal void InvalidateNRHistory(){resetNR=true;vrReady=0;}
 Matrix4x4 projection;bool jittered;
 float dx,dy;
 NovaOutput display;
 NovaRegions masks;
 int tick,mode,phases,appliedPercent;bool nrBefore;
 void OnEnable(){
  cam=GetComponent<Camera>();added=(DepthTextureMode.MotionVectors|DepthTextureMode.Depth)&~cam.depthTextureMode;
  cam.depthTextureMode|=added;Camera.onPreCull+=ObserveCamera;
 }
 internal static RenderTexture Make(int w,int h,RenderTextureFormat format,int z=0){
  var rt=new RenderTexture(w,h,z,format,RenderTextureReadWrite.Linear);
  rt.enableRandomWrite=z==0&&format==RenderTextureFormat.ARGBHalf;rt.hideFlags=HideFlags.HideAndDontSave;rt.Create();return rt;
 }
 static void Drop(ref RenderTexture r){if(r)Destroy(r);r=null;}
 void Clear(){
  ClearPacked();
  if(cmd!=null){if(cam)cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffects,cmd);cmd.Release();cmd=null;}
  if(masks!=null){masks.Dispose();masks=null;}
  Drop(ref reduced);Drop(ref input);Drop(ref output);Drop(ref motion);Drop(ref depth);Drop(ref scaled);Drop(ref bigMotion);fresh=true;
 }
 void Restore(){
  if(cam&&low&&(!cam.targetTexture||cam.targetTexture==low)){cam.targetTexture=null;cam.ResetAspect();cam.ResetProjectionMatrix();cam.nonJitteredProjectionMatrix=cam.projectionMatrix;}
  if(display){display.enabled=false;display.GetComponent<Camera>().enabled=false;Destroy(display.gameObject);display=null;}
  Drop(ref low);Clear();
 }
 void OnDisable(){
  Camera.onPreCull-=ObserveCamera;StopExtras();OnPostRender();Restore();if(cam)cam.depthTextureMode&=~added;
  if(Controller.nrEvent!=IntPtr.Zero)GL.IssuePluginEvent(Controller.nrEvent,vrDiagnostics>0?-2:-1);
  if(Controller.srEvent!=IntPtr.Zero)GL.IssuePluginEvent(Controller.srEvent,-1);
 }
 void LateUpdate(){
  if(!owner||!cam)return;
  SyncWindow();
  if(Controller.XR||cam.stereoEnabled)return;
  PrepareExtras();
  if(low&&Controller.srState()<0){owner.srOn=false;Debug.LogWarning("NOVA SR unavailable. Restoring native resolution.");}
  if(low&&(!owner.srOn||appliedPercent!=owner.srPercent||nrBefore!=owner.srFirst||display.width!=Screen.width||display.height!=Screen.height||(cam.targetTexture&&cam.targetTexture!=low))){
   Restore();GL.IssuePluginEvent(Controller.srEvent,-1);
  }
  if(low){if(!cam.targetTexture)cam.targetTexture=low;return;}
  if(!owner.srOn||cam.targetTexture||Screen.width<320||Screen.height<240)return;
  appliedPercent=owner.srPercent;mode=owner.srMode;nrBefore=owner.srFirst;tick=0;
  phases=Mathf.RoundToInt(8f*Mathf.Pow(Screen.width/(float)owner.SrSize(Screen.width),2));
  low=Make(owner.SrSize(Screen.width),owner.SrSize(Screen.height),RenderTextureFormat.ARGBHalf,24);
  var go=new GameObject("NOVA SR output");go.hideFlags=HideFlags.HideAndDontSave;
  var c=go.AddComponent<Camera>();c.depth=cam.depth+.01f;c.cullingMask=0;c.clearFlags=CameraClearFlags.Nothing;
  c.allowMSAA=false;c.stereoTargetEye=StereoTargetEyeMask.None;
  display=go.AddComponent<NovaOutput>();display.sceneCamera=cam;display.internalTarget=low;display.width=Screen.width;display.height=Screen.height;display.source=low;
  cam.targetTexture=low;cam.aspect=Screen.width/(float)Screen.height;cam.ResetProjectionMatrix();
 }
 static float Halton(int k,int b){float v=0,f=1;while(k>0){f/=b;v+=f*(k%b);k/=b;}return v-.5f;}
 void OnPreCull(){
  if(!Controller.XR)SplitOverlay();
  if(owner&&owner.regions&&input&&owner.useNR){
   try{
    if(masks==null)masks=new NovaRegions(cam,packedColor?input.width*2:input.width,input.height);
    masks.Render(owner);
   }catch(Exception e){Debug.LogException(e);owner.regions=false;if(masks!=null)masks.Dispose();masks=null;}
  }else if(masks!=null){masks.Dispose();masks=null;}
  // Keep the projection used by motion vectors in sync when changing FOV after SR.
  if(!low&&owner&&!owner.srOn&&!Controller.XR&&!cam.stereoEnabled)
   cam.nonJitteredProjectionMatrix=cam.projectionMatrix;
  if(!low||!owner||!owner.srOn||Controller.srState()<0)return;
  int i=1+(tick++%phases);dx=Halton(i,2);dy=Halton(i,3);
  projection=cam.projectionMatrix;cam.nonJitteredProjectionMatrix=projection;
  // Raw Unity render target uses the same sampling sign on both axes.
  var p=projection;p.m02-=2*dx/low.width;p.m12-=2*dy/low.height;cam.projectionMatrix=p;jittered=true;
 }
 void OnPostRender(){RestoreOverlay();if(jittered&&cam){cam.ResetProjectionMatrix();cam.nonJitteredProjectionMatrix=cam.projectionMatrix;jittered=false;}}
 void OnRenderImage(RenderTexture src,RenderTexture dst){
  if(!owner||!owner.live){Controller.PassThrough(src,dst);return;}
  if(Controller.XR){StereoFrame(src,dst);return;}
  if(cam.stereoEnabled){Graphics.Blit(src,dst);return;}
  if(owner.portable){PortableFrame(src,dst);return;}
  bool sr=low&&owner.srOn,first=sr&&nrBefore;
  int w=src.width,h=src.height,nw=sr&&!first?display.width:w,nh=sr&&!first?display.height:h;
  if(!input||!input.IsCreated()||input.width!=w||input.height!=h||output.width!=nw||output.height!=nh||sr!=(scaled!=null)){
   Clear();
   input=Make(w,h,RenderTextureFormat.ARGBHalf);
   output=Make(nw,nh,RenderTextureFormat.ARGBHalf);
   motion=Make(w,h,RenderTextureFormat.RGHalf);
   cmd=new CommandBuffer();cmd.name="NOVA motion and depth";cmd.Blit(BuiltinRenderTextureType.MotionVectors,motion);
   if(sr){
    depth=Make(w,h,RenderTextureFormat.RFloat);cmd.Blit(BuiltinRenderTextureType.Depth,depth);
   }
   if(sr){
    scaled=Make(display.width,display.height,RenderTextureFormat.ARGBHalf);
    if(!first)bigMotion=Make(nw,nh,RenderTextureFormat.RGHalf);
    display.source=low;
   }
   cam.AddCommandBuffer(CameraEvent.BeforeImageEffects,cmd);
   Graphics.Blit(src,dst);return;
  }
  var t=cam.transform;
  bool reset=fresh||Vector3.Distance(t.position,pos)>.5f||Quaternion.Angle(rot,t.rotation)>30;
  pos=t.position;rot=t.rotation;
  Graphics.Blit(src,input);RenderTexture.active=null;
  RenderTexture current=input;
  if(sr&&!first){
   Graphics.Blit(motion,bigMotion);RenderTexture.active=null;
   current=Upscale(current,reset);
   if(current!=scaled){fresh=true;display.source=low;Graphics.Blit(src,dst);return;}
  }
  if(owner.useNR&&Controller.nrState()>=0){
   int i=Controller.enqueue(current.GetNativeTexturePtr(),output.GetNativeTexturePtr(),(bigMotion?bigMotion:motion).GetNativeTexturePtr(),masks==null?IntPtr.Zero:masks.map.GetNativeTexturePtr(),owner.nrPasses,owner.nrStyle,(reset||resetNR)?1:0,owner.nrPercent*.01f,owner.nrTone*.01f,owner.nrDetail*.01f,owner.lightGuard*.01f);
   if(i>=0){resetNR=false;GL.IssuePluginEvent(Controller.nrEvent,i);if(Controller.nrState()>0)current=output;}
  }
  // Check SR at the stage that produced it. Downstream NR writes a separate texture.
  if(first){
   current=Upscale(current,reset);
   if(current!=scaled){fresh=true;display.source=current;Graphics.Blit(src,dst);return;}
  }
  fresh=false;
  if(sr){display.source=current;Graphics.Blit(src,dst);}else Graphics.Blit(current,dst);
 }
 RenderTexture Upscale(RenderTexture color,bool reset){
  int i=Controller.srSubmit(color.GetNativeTexturePtr(),scaled.GetNativeTexturePtr(),depth.GetNativeTexturePtr(),motion.GetNativeTexturePtr(),reset?1:0,dx,dy,Time.unscaledDeltaTime*1000,mode);
  if(i>=0){GL.IssuePluginEvent(Controller.srEvent,i);if(Controller.srState()>0)return scaled;}
  return color;
 }
}
public sealed class NovaOutput:MonoBehaviour{
 internal int width,height;
 internal RenderTexture source,internalTarget;
 internal Camera sceneCamera;
 // Keep VaM raycasting and canvas layout in screen coordinates between frames.
 void OnPostRender(){
  if(sceneCamera&&sceneCamera.targetTexture==internalTarget)sceneCamera.targetTexture=null;
 }
 void OnRenderImage(RenderTexture src,RenderTexture dst){Graphics.Blit(source?source:src,dst);}
}
