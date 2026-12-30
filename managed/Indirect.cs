using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
public partial class Controller{
 NovaIndirectBase giCam;
 internal bool IsTestRun{get{return qa;}}
 static readonly string[] labels={"Raytraced shadows","Skin scattering","Raytraced reflections","Hair shading","HDR tonemapping"};
 internal readonly bool[] effects=new bool[labels.Length];
 static readonly float[] defaults={.7f,.75f,.8f,.65f,.8f};
 internal readonly float[] level=(float[])defaults.Clone();
 static readonly string[] lightingPages={"Neural Guiding","Effects"};
 int lightingPage;
 int reflectionScale=33;
 internal bool renderLighting{get{return ptMode!=0||effects[0]||effects[1]||effects[2]||effects[4];}}
 float Amount(int i){return effects[i]?level[i]:0;}
 void ReleaseGI(){if(giCam){giCam.enabled=false;Destroy(giCam);giCam=null;}}
 void TickGI(){
  var cam=sceneCamera;
  if(portable||(!renderLighting&&!effects[3])||!live||!cam||!SuperController.singleton||SuperController.singleton.isLoading){
   if(giCam){ReleaseNR();ReleaseGI();}return;
  }
  if(giCam&&giCam.gameObject==cam.gameObject)return;
  ReleaseNR();ReleaseGI();giCam=XR?(NovaIndirectBase)cam.gameObject.AddComponent<NovaStereoLighting>():cam.gameObject.AddComponent<NovaIndirect>();giCam.owner=this;
 }
 void DrawLighting(){
  lightingPage=Options(118,lightingPages,lightingPage);
  if(lightingPage==0){
   bool on=ptMode!=0;
   if(Switch(148,"Neural Guiding",ref on))ToggleGuiding(on);
   DrawPT();return;
  }
  for(int i=0;i<labels.Length;i++){
   int y=150+(i+(i>2?1:0))*30;
   if(Button(new Rect(17,y,45,23),effects[i]?"ON":"OFF",effects[i])){
    effects[i]=!effects[i];failure="";restart=true;only=false;
    if(giCam)giCam.RefreshMaterials();
   }
   Label(new Rect(69,y,148,23),labels[i],11,Color.white);
   level[i]=Track(new Rect(214,y,68,23),level[i],0,1,defaults[i]);
   Label(new Rect(284,y,44,23),Mathf.RoundToInt(level[i]*100)+"%",10,gold,true,TextAnchor.MiddleRight);
  }
  const int ry=240;
  Label(new Rect(69,ry,145,23),"Reflection resolution",11,Color.white);
  reflectionScale=Mathf.RoundToInt(Track(new Rect(214,ry,68,23),reflectionScale,33,100,33));
  Label(new Rect(284,ry,44,23),reflectionScale+"%",10,gold,true,TextAnchor.MiddleRight);
  if(XR){
   Label(new Rect(17,314,114,21),"VR hair  Ctrl+H",11,Color.white);
   for(int i=0;i<3;i++)if(Button(new Rect(129+i*67,314,63,21),hairModes[i],vrHairMode==i))HairMode(i);
  }
  if(Button(new Rect(17,338,80,25),"Effects off",false)){if(XR)HairMode(0);Array.Clear(effects,0,effects.Length);restart=true;failure="";}
  if(Button(new Rect(102,338,83,25),"Rescan",false))refreshPT=true;
  Label(new Rect(190,338,140,25),failure!=""?failure:!live?"NOVA inactive":renderLighting&&refreshPT?"Scanning":"Session only",11,muted);
 }
}
public sealed class NovaIndirect:NovaIndirectBase {
 [ImageEffectOpaque]
 void OnRenderImage(RenderTexture src,RenderTexture dst){ApplyLighting(src,dst);}
}

// Keep the XR camera's native transparent pass intact. Never insert an opaque
// image effect between the skinned mesh and transparent CUA draws in stereo.
public sealed class NovaStereoLighting:NovaIndirectBase {
 void OnRenderImage(RenderTexture src,RenderTexture dst){ApplyLighting(src,dst);}
}

public abstract class NovaIndirectBase:MonoBehaviour{
 internal Controller owner;

 Vector3 lastPos; Quaternion lastRot;
 Camera cam;DepthTextureMode added;
 CommandBuffer capture;
 RenderTexture source,z,eyeColor,eyeZ;

 int setupFrame=-1;
 bool fresh=true;

 protected void OnEnable(){cam=GetComponent<Camera>();added=DepthTextureMode.Depth&~cam.depthTextureMode;cam.depthTextureMode|=added;}
 // VaM and some CUAs put alpha materials into the opaque queue without matching depth.
 // Defer these draws for this camera only. Keep the order within the early alpha group.
 readonly System.Collections.Generic.List<Material> alpha=new System.Collections.Generic.List<Material>();
 readonly System.Collections.Generic.Dictionary<Material,int> restore=new System.Collections.Generic.Dictionary<Material,int>();
 float nextScan;
 sealed class Highlight{
  public Material mat;public string key;public float original,target;
  public Color color;public bool active;
 }
 readonly List<Highlight> highlights=new List<Highlight>();
 void Accent(Material m,string key,float target){
  if(m.HasProperty(key))highlights.Add(new Highlight{mat=m,key=key,target=target});
 }
 void CacheHighlights(){
  highlights.Clear();
  if(!owner.effects[3])return;
  foreach(var m in Resources.FindObjectsOfTypeAll<Material>()){
   if(!m||!m.shader||!m.shader.name.StartsWith("Custom/Hair"))continue;
   Accent(m,"_AnisoColor",0);Accent(m,"_AnisoPower",14);Accent(m,"_AnisoWidth",31);
   Accent(m,"_Gloss",.83f);Accent(m,"_specularambiance",.38f);
   Accent(m,"_SpecInt",2.5f);Accent(m,"_Fresnel",.78f);
  }
 }
 internal void RefreshMaterials(){nextScan=0;}
 void RestoreOrder(){
  foreach(var pair in restore)if(pair.Key&&pair.Key.renderQueue==LateQueue(pair.Value))pair.Key.renderQueue=pair.Value;
  restore.Clear();
  foreach(var h in highlights)if(h.active){if(h.mat){if(h.key=="_AnisoColor")h.mat.SetColor(h.key,h.color);else h.mat.SetFloat(h.key,h.original);}h.active=false;}
 }
 static int LateQueue(int q){return Mathf.Clamp(q+200,2501,2700);}
 protected void OnPostRender(){RestoreOrder();}
 protected void OnPreCull(){
  RestoreOrder();
  if(!owner||!owner.live)return;
  if(Time.unscaledTime>=nextScan){
   CacheHighlights();
   if(owner.IsTestRun)Doorstop.Entrypoint.Log("Hair parameters "+highlights.Count);
   nextScan=Time.unscaledTime+2;
   alpha.Clear();
   if(!Controller.XR)foreach(var r in FindObjectsOfType<Renderer>())foreach(var m in r.sharedMaterials){
    if(!m||!m.shader||m.renderQueue>2500)continue;
    var type=m.GetTag("RenderType",false,"");
    if(type=="HairTool"||(type=="Transparent"&&m.shader.name.StartsWith("Custom/Subsurface/"))||
       (type=="TransparentCutout"&&m.shader.name.IndexOf("hair",StringComparison.OrdinalIgnoreCase)>=0)){
     if(!alpha.Contains(m))alpha.Add(m);
    }
   }
  }
  foreach(var h in highlights){
   if(!h.mat||!owner.effects[3])continue;
   h.active=true;
   float strength=owner.level[3]*(h.mat.HasProperty("_AnisoColor")?.28f:1f);
   if(h.key=="_AnisoColor"){
    h.color=h.mat.GetColor(h.key);
    h.mat.SetColor(h.key,Color.Lerp(h.color,new Color(1.05f,1.02f,1f,h.color.a),strength));
   }else{
    h.original=h.mat.GetFloat(h.key);
    h.mat.SetFloat(h.key,Mathf.Lerp(h.original,h.target,strength));
   }
  }
  if(Controller.XR||!owner.renderLighting)return;
  foreach(var m in alpha){
   if(!m||m.renderQueue>2500)continue;
   int q=m.renderQueue;restore.Add(m,q);m.renderQueue=LateQueue(q);
  }
 }
 void ClearGI(){
  if(capture!=null){if(cam)cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque,capture);capture.Release();capture=null;}
  if(eyeColor)Destroy(eyeColor);if(eyeZ)Destroy(eyeZ);eyeColor=eyeZ=null;
  if(source)Destroy(source);if(z)Destroy(z);fresh=true;
 }
 protected void OnDisable(){
  RestoreOrder();
  ClearGI();if(cam)cam.depthTextureMode&=~added;
 }
 protected void ApplyLighting(RenderTexture src,RenderTexture dst){
  bool packed=Controller.Packed(src);
  if(!owner||!owner.live||!owner.renderLighting||cam.orthographic){Controller.PassThrough(src,dst);return;}
  int eye=Controller.Eye(cam,src);
  if((!packed&&eye<0)||setupFrame==Time.frameCount){Controller.PassThrough(src,dst);return;}
  int w=src.width,h=src.height;
  if(!source||packed!=(eyeColor!=null)||source.width!=w||source.height!=h||!source.IsCreated()||!z.IsCreated()){
   setupFrame=Time.frameCount;ClearGI();source=NovaCameraNR.Make(w,h,RenderTextureFormat.ARGBHalf);z=NovaCameraNR.Make(w,h,RenderTextureFormat.RFloat);
   Doorstop.Entrypoint.Log("Lighting "+GetType().Name+" "+w+"x"+h+" "+src.format+" target="+(dst?dst.format.ToString():"screen"));
   if(packed){eyeColor=NovaCameraNR.Make(w/2,h,RenderTextureFormat.ARGBHalf);eyeZ=NovaCameraNR.Make(w/2,h,RenderTextureFormat.RFloat);}
   capture=new CommandBuffer();capture.name="NOVA indirect light depth";capture.Blit(BuiltinRenderTextureType.Depth,z);
   cam.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque,capture);
   Controller.PassThrough(src,dst);return;
  }
  if(packed)Controller.Transfer(src,source);else Graphics.Blit(src,source);
  if(!Controller.XR)RenderTexture.active=null;
  {
   var tr=cam.transform;
   bool reset=fresh||Vector3.Distance(lastPos,tr.position)>.5f||Quaternion.Angle(lastRot,tr.rotation)>30;
   lastPos=tr.position;lastRot=tr.rotation;
   if(packed){
    for(int i=0;i<2;i++){
     Controller.Slice(source,i,eyeColor);Controller.Slice(z,i,eyeZ);
     owner.RenderPT(cam,eyeColor,eyeZ,reset,i);
     Controller.Join(eyeColor,i,source);
    }
   }else owner.RenderPT(cam,source,z,reset,eye);
   fresh=false;if(packed)Controller.Transfer(source,dst);else Graphics.Blit(source,dst);
  }
 }
}
