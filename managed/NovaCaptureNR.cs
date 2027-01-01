using System;
using System.Reflection;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

public sealed partial class NovaCameraNR {
 Camera overlay;
 Battlehub.RTCommon.GLCamera sceneHandles,overlayHandles;
 bool handlesMoved;
 void RestoreHandles(){
  if(handlesMoved&&sceneHandles)sceneHandles.enabled=true;
  handlesMoved=false;
  if(overlayHandles)overlayHandles.enabled=false;
 }
 int removed;
 readonly List<NovaCaptureNR> captures=new List<NovaCaptureNR>();
 float lastCapture=-1;
 internal void Captured(){lastCapture=Time.realtimeSinceStartup;}
 void ReleaseCapture(){
  if(lastCapture>=0)GL.IssuePluginEvent(Controller.captureEvent,-1);
  lastCapture=-1;
  foreach(var c in captures)if(c)c.Free();
 }
 void PrepareExtras(){
  if(lastCapture>=0&&(!owner.useNR||Time.realtimeSinceStartup-lastCapture>4))ReleaseCapture();
  if(!owner.useNR&&!low&&!owner.srOn){RestoreHandles();if(overlay)overlay.enabled=false;return;}
  if(!overlay){
   var go=new GameObject("NOVA controls");go.hideFlags=HideFlags.HideAndDontSave;
   overlay=go.AddComponent<Camera>();
  }
  overlay.CopyFrom(cam);
  overlay.stereoTargetEye=StereoTargetEyeMask.None;
  overlay.targetTexture=null;overlay.depth=cam.depth+.02f;
  overlay.clearFlags=CameraClearFlags.Depth;overlay.depthTextureMode=DepthTextureMode.None;
  overlay.renderingPath=RenderingPath.Forward;overlay.useOcclusionCulling=false;
  overlay.cullingMask=cam.cullingMask&LayerMask.GetMask("UI","LoadUI","ScreenUI","GUI","ControlColliders");
  overlay.enabled=overlay.cullingMask!=0&&(!cam.targetTexture||cam.targetTexture==low);
  // Battlehub draws rotation rings via OnPostRender, independently of Unity layers.
  if(!overlay.enabled){RestoreHandles();return;}
  if(!sceneHandles){handlesMoved=false;sceneHandles=cam.GetComponent<Battlehub.RTCommon.GLCamera>();}
  if(sceneHandles&&sceneHandles.enabled){
   if(!overlayHandles)overlayHandles=overlay.gameObject.AddComponent<Battlehub.RTCommon.GLCamera>();
   sceneHandles.enabled=false;handlesMoved=true;
  }
  if(overlayHandles){
   overlayHandles.enabled=handlesMoved&&sceneHandles;
   if(overlayHandles.enabled)overlayHandles.CullingMask=sceneHandles.CullingMask;
  }
 }
 void SplitOverlay(){
  if(!overlay||!overlay.enabled)return;
  overlay.transform.position=cam.transform.position;overlay.transform.rotation=cam.transform.rotation;
  overlay.worldToCameraMatrix=cam.worldToCameraMatrix;overlay.projectionMatrix=cam.projectionMatrix;
  removed=cam.cullingMask&overlay.cullingMask;cam.cullingMask&=~removed;
 }
 void RestoreOverlay(){if(cam&&removed!=0)cam.cullingMask|=removed;removed=0;}
 NovaWindowNR secondary;
 void SyncWindow(){
  Camera view=owner.useNR&&!owner.portable?owner.WindowView:null;
  // Desktop uses the normal pipeline for the full window. In XR the headset
  // keeps both eye contexts and the spectator gets the independent NR slot.
  Camera target=!view?null:Controller.XR||view.targetTexture&&view!=cam?view:owner.WindowPreview;
  if(secondary&&(!target||target.gameObject!=secondary.gameObject)){
   secondary.enabled=false;Destroy(secondary);secondary=null;
  }
  if(target&&target!=cam&&!secondary){
   secondary=target.gameObject.AddComponent<NovaWindowNR>();
   secondary.owner=owner;
   Doorstop.Entrypoint.Log("Window NR attached "+target.name);
  }
 }
 void StopExtras(){
  if(secondary){secondary.enabled=false;Destroy(secondary);secondary=null;}
  RestoreHandles();
  ReleaseCapture();
  foreach(var c in captures)if(c){c.enabled=false;Destroy(c);}
  captures.Clear();
  if(overlay){overlay.enabled=false;Destroy(overlay.gameObject);}
 }
 void ObserveCamera(Camera c){
  if(Controller.XR||!owner||owner.portable||!owner.useNR||!c||c==cam||c==overlay||!c.targetTexture||c.enabled)return;
  if(c.name!="VRRender_SubCamera"&&c.name!="SubCamera"&&c.name!="HiResScreenshotCamera(Clone)")return;
  var effect=c.GetComponent<NovaCaptureNR>();
  if(!effect){
   foreach(var plugin in FindObjectsOfType<MVRScript>()){
    var type=plugin.GetType();
    if(type.FullName!="Misiv.VRRender"&&type.FullName!="Eosin.VRRenderer")continue;
    foreach(var key in new[]{"renderCam","previewCamera"}){
     var field=type.GetField(key,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public);
     if(field==null||field.GetValue(plugin) as Camera!=c)continue;
     effect=c.gameObject.AddComponent<NovaCaptureNR>();
     effect.parent=this;effect.renderView=key=="renderCam";captures.RemoveAll(x=>!x);captures.Add(effect);
     Debug.Log("NOVA capture attached "+type.FullName+" "+key+" "+c.targetTexture.width+"x"+c.targetTexture.height);
     break;
    }
    if(effect)break;
   }
  }
  if(effect&&effect.parent==this)effect.Prepare(c,owner);
 }
}

public sealed class NovaCaptureNR:MonoBehaviour {
 internal NovaCameraNR parent;
 RenderTexture input,output,motion;
 NovaRegions masks;
 internal bool renderView;
 bool eligible,face;
 internal void Free(){
  if(masks!=null){masks.Dispose();masks=null;}
  if(input)Destroy(input);if(output)Destroy(output);if(motion)Destroy(motion);
  input=output=motion=null;eligible=false;
 }
 void OnDisable(){Free();}
 internal void Prepare(Camera c,Controller o){
  var rt=c.targetTexture;
  int w=rt.width,h=rt.height;
  face=renderView&&w==h&&c.fieldOfView>=89;
  eligible=w>=256&&h>=256&&(long)w*h<=16777216&&
   (rt.format==RenderTextureFormat.ARGB32||rt.format==RenderTextureFormat.ARGBHalf||rt.format==RenderTextureFormat.ARGBFloat);
  if(!eligible)return;
  if(!input||!input.IsCreated()||!output||!output.IsCreated()||!motion||!motion.IsCreated()||input.width!=w||input.height!=h){
   Free();
   input=NovaCameraNR.Make(w,h,RenderTextureFormat.ARGBHalf);
   output=NovaCameraNR.Make(w,h,RenderTextureFormat.ARGBHalf);
   motion=NovaCameraNR.Make(w,h,RenderTextureFormat.RGHalf);
   var prev=RenderTexture.active;RenderTexture.active=motion;GL.Clear(false,true,Color.clear);RenderTexture.active=prev;
   eligible=input.IsCreated()&&output.IsCreated()&&motion.IsCreated();
  }
  if(o.regions){
   if(masks==null)masks=new NovaRegions(c,w,h);
   masks.Render(o);
  }else if(masks!=null){masks.Dispose();masks=null;}
 }
 void OnRenderImage(RenderTexture src,RenderTexture dst){
  var o=parent?parent.owner:null;
  if(!eligible||!o||!o.live||!o.useNR||!input||input.width!=src.width||input.height!=src.height||Controller.captureState()<0){Graphics.Blit(src,dst);return;}
  Graphics.Blit(src,input);RenderTexture.active=null;
  // Manual renders can alternate eyes or cube faces. Never reuse another view's history.
  int slot=Controller.enqueue(input.GetNativeTexturePtr(),output.GetNativeTexturePtr(),motion.GetNativeTexturePtr(),masks==null?IntPtr.Zero:masks.map.GetNativeTexturePtr(),o.nrPasses,o.nrStyle,face?5:1,o.nrPercent*.01f,o.nrTone*.01f,o.nrDetail*.01f,o.lightGuard*.01f);
  if(slot<0){Graphics.Blit(src,dst);return;}
  GL.IssuePluginEvent(Controller.captureEvent,slot);parent.Captured();Graphics.Blit(output,dst);
 }
}

// Live WindowCamera preview or mono spectator. Never share temporal state
// with screenshots, the main view or the right eye.
public sealed class NovaWindowNR:MonoBehaviour{
 internal Controller owner;
 Camera cam;
 DepthTextureMode added;
 CommandBuffer copy;
 RenderTexture input,output,motion;
 int last=-1;
 Vector3 pos;
 Quaternion rot;
 void OnEnable(){
  cam=GetComponent<Camera>();
  added=(DepthTextureMode.Depth|DepthTextureMode.MotionVectors)&~cam.depthTextureMode;
  cam.depthTextureMode|=added;
 }
 void Clear(){
  if(copy!=null){if(cam)cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffects,copy);copy.Release();copy=null;}
  if(input)Destroy(input);if(output)Destroy(output);if(motion)Destroy(motion);
  input=output=motion=null;last=-1;
 }
 void OnDisable(){
  Clear();
  if(cam)cam.depthTextureMode&=~added;
  if(Controller.windowEvent!=IntPtr.Zero)GL.IssuePluginEvent(Controller.windowEvent,-1);
 }
 void OnRenderImage(RenderTexture src,RenderTexture dst){
  int w=src.width,h=src.height;
  if(!owner||!owner.live||!owner.useNR||cam.stereoEnabled||w<256||h<256||
     (long)w*h>16777216||Controller.windowState()<0){Graphics.Blit(src,dst);return;}
  if(!input||!input.IsCreated()||input.width!=w||input.height!=h||!output.IsCreated()||!motion.IsCreated()){
   Clear();
   input=NovaCameraNR.Make(w,h,RenderTextureFormat.ARGBHalf);
   output=NovaCameraNR.Make(w,h,RenderTextureFormat.ARGBHalf);
   motion=NovaCameraNR.Make(w,h,RenderTextureFormat.RGHalf);
   copy=new CommandBuffer();copy.name="NOVA window motion";
   copy.Blit(BuiltinRenderTextureType.MotionVectors,motion);
   cam.AddCommandBuffer(CameraEvent.BeforeImageEffects,copy);
   Graphics.Blit(src,dst);return;
  }
  var t=cam.transform;
  bool reset=last!=Time.frameCount-1||Vector3.Distance(t.position,pos)>.5f||Quaternion.Angle(rot,t.rotation)>30;
  Graphics.Blit(src,input);
  int slot=Controller.enqueue(input.GetNativeTexturePtr(),output.GetNativeTexturePtr(),motion.GetNativeTexturePtr(),IntPtr.Zero,
    owner.nrPasses,owner.nrStyle,reset?1:0,owner.nrPercent*.01f,owner.nrTone*.01f,owner.nrDetail*.01f,owner.lightGuard*.01f);
  if(slot<0){Graphics.Blit(src,dst);return;}
  last=Time.frameCount;pos=t.position;rot=t.rotation;
  GL.IssuePluginEvent(Controller.windowEvent,slot);
  Graphics.Blit(Controller.windowState()>0?output:src,dst);
 }
}
