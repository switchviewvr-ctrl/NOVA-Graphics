using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

public partial class Controller {
 internal static bool XR {get{return XRSettings.enabled && !string.IsNullOrEmpty(XRSettings.loadedDeviceName);}}
 internal Camera sceneCamera;
 Camera[] cameras=new Camera[8];
 string lastRig;
 CameraControl windowControl;
 float nextWindowSearch;
 void FindWindow(){
  var sc=SuperController.singleton;
  if(!sc||sc.isLoading){windowControl=null;nextWindowSearch=0;return;}
  if(windowControl||Time.realtimeSinceStartup<nextWindowSearch)return;
  nextWindowSearch=Time.realtimeSinceStartup+1;
  var atom=sc.GetAtomByUid("WindowCamera");
  if(atom)windowControl=atom.GetComponentInChildren<CameraControl>(true);
 }
 internal Camera WindowView{
  get{
   var c=windowControl?windowControl.cameraToControl:null;
   return c&&c.isActiveAndEnabled&&!c.stereoEnabled?c:null;
  }
 }
 internal Camera WindowPreview{
  get{
   var c=windowControl?windowControl.cameraToControl2:null;
   return c&&c.isActiveAndEnabled&&c.targetTexture&&!c.stereoEnabled?c:null;
  }
 }
 void SelectCamera(){
  FindWindow();
  var c=Camera.main;
  if(XR){
   if(!StereoScene(c)){
    c=null;
    if(cameras.Length<Camera.allCamerasCount)cameras=new Camera[Camera.allCamerasCount+4];
    int count=Camera.GetAllCameras(cameras);
    for(int i=0;i<count;i++){
     var candidate=cameras[i];
     if(StereoScene(candidate)&&(!c||candidate.depth<c.depth))c=candidate;
    }
   }
   if(XRSettings.eyeTextureDesc.dimension!=TextureDimension.Tex2D)c=null;
   string rig=c?c.name:"waiting for stereo camera";
   if(lastRig!=rig){
    lastRig=rig;
    Doorstop.Entrypoint.Log("XR "+XRSettings.loadedDeviceName+" "+rig+" "+XRSettings.eyeTextureWidth+"x"+XRSettings.eyeTextureHeight+" "+XRSettings.eyeTextureDesc.vrUsage);
   }
  }else{
   // VaM can keep MonitorRig tagged MainCamera while rendering WindowCamera.
   var window=WindowView;
   if(window&&window.targetDisplay==0&&(!window.targetTexture||window==sceneCamera)){
    var monitor=SuperController.singleton.MonitorCenterCamera;
    c=monitor&&monitor.isActiveAndEnabled&&monitor.targetDisplay==0&&monitor.depth>window.depth?monitor:window;
   }
   if(c&&c.stereoEnabled)c=null;
  }
  if(c!=sceneCamera||wasXR!=XR){ReleaseNR();ReleaseGI();StopDriver();sceneCamera=c;wasXR=XR;}
 }
 bool wasXR;
 static bool StereoScene(Camera c){
  return c&&c.isActiveAndEnabled&&c.stereoEnabled&&c.stereoTargetEye==StereoTargetEyeMask.Both&&
   !c.targetTexture&&!c.orthographic&&(c.cullingMask&1)!=0;
 }
 internal static bool Packed(RenderTexture src){
  return XR&&src.dimension==TextureDimension.Tex2D&&src.width==2*XRSettings.eyeTextureWidth&&src.height==XRSettings.eyeTextureHeight;
 }
 // Avoid Unity's automatic stereo UV adjustment for double-wide transfers.
 // Use a single-eye conversion only if the two textures have different formats.
 internal static void PassThrough(RenderTexture src,RenderTexture dst){
  if(Packed(src))Transfer(src,dst);else Graphics.Blit(src,dst);
 }
 internal static void Transfer(RenderTexture src,RenderTexture dst){
  if(!dst||src.width!=dst.width||src.height!=dst.height||src.antiAliasing!=1||dst.antiAliasing!=1||
     src.dimension!=TextureDimension.Tex2D||dst.dimension!=TextureDimension.Tex2D){
   Graphics.Blit(src,dst);return;
  }
  // Unity may defer allocation of the next image-effect target until first use.
  if(!dst.IsCreated()&&!dst.Create()){Graphics.Blit(src,dst);return;}
  RenderTexture.active=dst;
  if(src.format==dst.format&&src.sRGB==dst.sRGB){
   Graphics.CopyTexture(src,0,0,dst,0,0);
  }else{
   int w=src.width/2,h=src.height;
   var a=RenderTexture.GetTemporary(w,h,0,src.format,src.sRGB?RenderTextureReadWrite.sRGB:RenderTextureReadWrite.Linear);
   var b=RenderTexture.GetTemporary(w,h,0,dst.format,dst.sRGB?RenderTextureReadWrite.sRGB:RenderTextureReadWrite.Linear);
   try{
    if(!a.IsCreated())a.Create();
    if(!b.IsCreated())b.Create();
    for(int eye=0;eye<2;eye++){
     Slice(src,eye,a);Graphics.Blit(a,b);Join(b,eye,dst);
    }
   }finally{RenderTexture.ReleaseTemporary(a);RenderTexture.ReleaseTemporary(b);}
  }
  RenderTexture.active=dst;
 }
 internal static void Slice(RenderTexture src,int eye,RenderTexture dst){
  Graphics.CopyTexture(src,0,0,eye*dst.width,0,dst.width,dst.height,dst,0,0,0,0);
 }
 internal static void Join(RenderTexture src,int eye,RenderTexture dst){
  Graphics.CopyTexture(src,0,0,0,0,src.width,src.height,dst,0,0,eye*src.width,0);
 }
 internal static int Eye(Camera c,RenderTexture src){
  if(!XR)return c.stereoEnabled?-1:0;
  if(!StereoScene(c)||src.dimension!=TextureDimension.Tex2D||src.vrUsage==VRTextureUsage.TwoEyes)return -1;
  return c.stereoActiveEye==Camera.MonoOrStereoscopicEye.Left?0:c.stereoActiveEye==Camera.MonoOrStereoscopicEye.Right?1:-1;
 }
}

public sealed partial class NovaCameraNR {
 // Split double-wide stereo before processing. Keep Unity's eye target and projection intact. The capture
 // engine is reserved for the right eye while desktop capture hooks are off.
 int vrReady,vrFrame=-1,vrEyes,vrPercent;
 bool vrFirst,vrSR,vrNR,vrDisplay;
 int vrLogged;
 RenderTexture packedColor,packedResult,packedMotion,packedDepth,oneColor,oneMotion,oneDepth,oneMask;
 void ClearPacked(){
  Drop(ref packedColor);Drop(ref packedResult);Drop(ref packedMotion);Drop(ref packedDepth);
  Drop(ref oneColor);Drop(ref oneMotion);Drop(ref oneDepth);Drop(ref oneMask);
 }
 void StereoFrame(RenderTexture src,RenderTexture dst){
  int eye=Controller.Eye(cam,src);
  if(vrDiagnostics++==0)Doorstop.Entrypoint.Log("Stereo transfer v2 "+src.format+" MSAA "+src.antiAliasing+" target="+(dst?dst.format.ToString():"screen"));
  if(vrDiagnostics<=4)Doorstop.Entrypoint.Log("XR callback "+Time.frameCount+" "+cam.stereoActiveEye+" "+src.width+"x"+src.height+" "+src.vrUsage+" dst="+(dst?dst.width+"x"+dst.height:"screen"));
  bool packed=Controller.Packed(src);
  if(!packed&&(eye<0||src.width!=XRSettings.eyeTextureWidth)){Graphics.Blit(src,dst);return;}
  int width=packed?src.width/2:src.width;
  bool sr=owner.srOn,first=sr&&owner.srFirst;
  int w=sr?owner.SrSize(width):width,h=sr?owner.SrSize(src.height):src.height;
  int nw=first?w:width,nh=first?h:src.height;
  if(!input||!input.IsCreated()||input.width!=w||input.height!=h||output.width!=nw||output.height!=nh||
     packed!=(packedColor!=null)||vrSR!=sr||vrFirst!=first||vrNR!=owner.useNR||vrPercent!=owner.srPercent||
     (sr&&(scaled.width!=width||scaled.height!=src.height))){
   Clear();vrSR=sr;vrFirst=first;vrNR=owner.useNR;vrPercent=owner.srPercent;
   vrReady=vrEyes=vrLogged=0;vrFrame=-1;vrDisplay=false;
   input=Make(w,h,RenderTextureFormat.ARGBHalf);output=Make(nw,nh,RenderTextureFormat.ARGBHalf);
   motion=Make(w,h,RenderTextureFormat.RGHalf);
   cmd=new CommandBuffer();cmd.name="NOVA eye motion and depth";
   if(packed){
    packedColor=Make(src.width,src.height,RenderTextureFormat.ARGBHalf);
    packedResult=Make(src.width,src.height,RenderTextureFormat.ARGBHalf);
    oneColor=Make(width,src.height,RenderTextureFormat.ARGBHalf);
    packedMotion=Make(src.width,src.height,RenderTextureFormat.RGHalf);
    oneMotion=Make(width,src.height,RenderTextureFormat.RGHalf);
    if(sr){packedDepth=Make(src.width,src.height,RenderTextureFormat.RFloat);oneDepth=Make(width,src.height,RenderTextureFormat.RFloat);}
   }
   cmd.Blit(BuiltinRenderTextureType.MotionVectors,packed?packedMotion:motion);
   if(sr){
    depth=Make(w,h,RenderTextureFormat.RFloat);cmd.Blit(BuiltinRenderTextureType.Depth,packed?packedDepth:depth);
    scaled=Make(width,src.height,RenderTextureFormat.ARGBHalf);
    if(!first){bigMotion=Make(nw,nh,RenderTextureFormat.RGHalf);if(!packed)cmd.Blit(BuiltinRenderTextureType.MotionVectors,bigMotion);}
   }
   cam.AddCommandBuffer(CameraEvent.BeforeImageEffects,cmd);
   vrSetup=Time.frameCount;
  }
  int frame=Time.frameCount;
  if(frame==vrSetup){if(packed)Controller.Transfer(src,dst);else Graphics.Blit(src,dst);return;}
  if(vrFrame!=frame){
   vrDisplay=vrEyes==3&&(packed||vrFrame==frame-1)&&(!vrNR||(Controller.nrState()>0&&Controller.captureState()>0))&&(!sr||Controller.srState()>0);
   // Both eyes arrive together in single-pass VR. After a gap reset temporal
   // inputs, but do not flash an unprocessed frame if both engines are warm.
   if(vrEyes!=3||vrFrame!=frame-1){
    if(vrFrame>=0&&vrEyes==3&&++vrGaps<=3)Doorstop.Entrypoint.Log("XR frame gap "+(frame-vrFrame));
    vrReady=0;
   }
   vrEyes=0;vrFrame=frame;
  }
  if(packed){
   Controller.Transfer(src,packedColor);
   for(int i=0;i<2;i++){
    Controller.Slice(packedColor,i,oneColor);
    Controller.Slice(packedMotion,i,oneMotion);
    if(oneMotion.width==motion.width&&oneMotion.height==motion.height)Graphics.CopyTexture(oneMotion,motion);
    else Graphics.Blit(oneMotion,motion);
    if(bigMotion)Graphics.CopyTexture(oneMotion,bigMotion);
    if(sr){Controller.Slice(packedDepth,i,oneDepth);Graphics.Blit(oneDepth,depth);}
    if(masks!=null){
     if(!oneMask)oneMask=Make(input.width,input.height,RenderTextureFormat.ARGBHalf);
     Controller.Slice(masks.map,i,oneMask);
    }
    ProcessEye(oneColor,packedResult,i,true);
   }
   Controller.Transfer(vrDisplay&&vrEyes==3?packedResult:src,dst);
  }else ProcessEye(src,dst,eye,false);
 }
 void ProcessEye(RenderTexture src,RenderTexture dst,int eye,bool packed){
  bool sr=vrSR,first=vrFirst;
  int bit=1<<eye;
  if((vrEyes&bit)!=0||Controller.nrState()<0&&vrNR||Controller.captureState()<0&&vrNR||sr&&Controller.srState()<0){if(!packed)Graphics.Blit(src,dst);return;}
  int reset=(vrReady&bit)==0?1:0;
  if(packed&&src.width==input.width&&src.height==input.height)Graphics.CopyTexture(src,input);else Graphics.Blit(src,input);
  RenderTexture current=input;
  if(sr&&!first)current=StereoSR(current,eye,reset);
  if(current&&vrNR){
   int slot=Controller.enqueue(current.GetNativeTexturePtr(),output.GetNativeTexturePtr(),(bigMotion?bigMotion:motion).GetNativeTexturePtr(),
    masks==null?IntPtr.Zero:(packed?oneMask:masks.map).GetNativeTexturePtr(),owner.nrPasses,owner.nrStyle,reset,owner.nrPercent*.01f,owner.nrTone*.01f,owner.nrDetail*.01f,owner.lightGuard*.01f);
   if(slot>=0){GL.IssuePluginEvent(eye==0?Controller.nrEvent:Controller.captureEvent,slot);current=output;}
   else current=null;
  }
  if(current&&first)current=StereoSR(current,eye,reset);
  if(current){
   vrReady|=bit;vrEyes|=bit;
   if(vrDisplay&&(vrLogged&bit)==0){vrLogged|=bit;Doorstop.Entrypoint.Log("XR output eye="+eye+" "+src.width+"x"+src.height+" NR="+vrNR+" SR="+sr);}
  }
  if(packed){if(current)Controller.Join(current,eye,dst);}else Graphics.Blit(vrDisplay&&current?current:src,dst);
 }
 int vrSetup,vrDiagnostics,vrGaps;
 RenderTexture StereoSR(RenderTexture color,int eye,int reset){
  int slot=Controller.srSubmit(color.GetNativeTexturePtr(),scaled.GetNativeTexturePtr(),depth.GetNativeTexturePtr(),motion.GetNativeTexturePtr(),reset|(eye<<1),0,0,Time.unscaledDeltaTime*1000,owner.srMode);
  if(slot<0)return null;
  GL.IssuePluginEvent(Controller.srEvent,slot);return scaled;
 }
}

public partial class Controller {
 internal int vrHairMode=1;
 static readonly string[] hairModes={"Original","Fuller","Cutout"};
 void HairMode(int mode){
  vrHairMode=mode;
  Doorstop.Entrypoint.Log("VR hair "+hairModes[mode]);
 }
 void TickHair(){
  if(XR&&Input.GetKeyDown(KeyCode.H)&&(Input.GetKey(KeyCode.LeftControl)||Input.GetKey(KeyCode.RightControl)))
   HairMode((vrHairMode+1)%hairModes.Length);
  bool need=XR&&live&&sceneCamera&&SuperController.singleton&&!SuperController.singleton.isLoading;
  if(hairGuard&&(!need||hairGuard.gameObject!=sceneCamera.gameObject))ReleaseHair();
  if(need&&!hairGuard)hairGuard=sceneCamera.gameObject.AddComponent<NovaStereoHair>();
  if(hairGuard)hairGuard.mode=vrHairMode;
 }
 NovaStereoHair hairGuard;
 void ReleaseHair(){if(hairGuard){hairGuard.enabled=false;Destroy(hairGuard);hairGuard=null;}}
}

// No image effect and no render queue changes. Limit the override to the VR
// camera and restore the artist's material after every render, including F6.
public sealed class NovaStereoHair:MonoBehaviour {
 internal int mode;
 const string Coverage="_UseAlphaToCoverage",Cut="_Cutoff",Keyword="_USEALPHATOCOVERAGE_ON";
 sealed class State {
  internal Material mat;
  internal float cutoff,coverage;
  internal bool keyword,changed,hard;
 }
 readonly System.Collections.Generic.List<State> hair=new System.Collections.Generic.List<State>();
 float nextScan;
 int logged=-1;
 void Restore(){
  foreach(var h in hair){
   if(!h.changed)continue;
   h.changed=false;
   var m=h.mat;if(!m)continue;
   m.SetFloat(Cut,h.cutoff);
   if(h.hard){
    m.SetFloat(Coverage,h.coverage);
    if(h.keyword)m.EnableKeyword(Keyword);
   }
  }
 }
 void OnPostRender(){Restore();}
 void OnDisable(){Restore();}
 void OnPreCull(){
  Restore();
  if(mode==0||!Controller.XR)return;
  if(Time.unscaledTime>=nextScan){
   nextScan=Time.unscaledTime+2;
   hair.Clear();
   foreach(var m in Resources.FindObjectsOfTypeAll<Material>()){
    if(!m||!m.shader||m.shader.name!="Custom/Hair_Shader_V3"||!m.HasProperty(Coverage)||!m.HasProperty(Cut))continue;
    hair.Add(new State{mat=m});
   }
   if(logged!=hair.Count){logged=hair.Count;Doorstop.Entrypoint.Log("VR hair materials "+logged);}
  }
  foreach(var h in hair){
   var m=h.mat;
   if(!m||!m.shader||m.shader.name!="Custom/Hair_Shader_V3"||m.GetFloat(Coverage)<.5f)continue;
   h.coverage=m.GetFloat(Coverage);h.cutoff=m.GetFloat(Cut);h.keyword=m.IsKeywordEnabled(Keyword);
   h.changed=true;h.hard=mode==2;
   m.SetFloat(Cut,Mathf.Min(h.cutoff,Mathf.Max(.08f,h.cutoff*.6f)));
   if(h.hard){
    m.SetFloat(Coverage,0);
    if(h.keyword)m.DisableKeyword(Keyword);
   }
  }
 }
}
