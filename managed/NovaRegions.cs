using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

// Only allocated while regional processing is enabled.
sealed class NovaRegions:IDisposable {
 sealed class Surface{
  public Mesh src,draw;
  public Vector3[] positions;
  public int[] ids;
 }
 readonly Dictionary<int,Surface> surfaces=new Dictionary<int,Surface>();
 readonly Material[] paint=new Material[6];
 DAZSkinV2[] skins;
 DAZSkinWrap[] wraps;
 float refresh;
 public RenderTexture map;
 readonly CommandBuffer cb=new CommandBuffer();
 readonly Camera cam;
 static readonly BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
 public NovaRegions(Camera c,int w,int h){
  cam=c;
  var shader=Shader.Find("Hidden/Internal-Colored");
  if(!shader)throw new Exception("Missing mask shader");
  map=new RenderTexture(w,h,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
  map.Create();
  for(int i=0;i<6;i++){
   var m=paint[i]=new Material(shader);
   m.SetInt("_ZWrite",0);m.SetInt("_Cull",0);m.SetInt("_ZTest",4);
   m.SetInt("_SrcBlend",1);m.SetInt("_DstBlend",0);
  }
  cb.name="NOVA region weights";cam.AddCommandBuffer(CameraEvent.BeforeImageEffects,cb);
 }
 static int Classify(string value){
  string n=(value??"").ToLowerInvariant();
  if(n=="defaultmat")return 4;
  if(n.Contains("forearm"))return 3;
  foreach(var k in new[]{"genital","labia","vagina","anus","penis","scrot","glans","vulva","foreskin"})if(n.Contains(k))return 4;
  foreach(var k in new[]{"face","head","lip","ear","lacrimal","gum","eye","lash","nostril","mouth","tongue","teeth","tear","cornea","iris","pupil","sclera"})if(n.Contains(k))return 1;
  foreach(var k in new[]{"limb","hand","arm","foot","feet","nail","leg","toe","shoulder"})if(n.Contains(k))return 3;
  return 2;
 }
 void Draw(int id,Mesh src,ComputeBuffer buf,Vector3 offset,DAZSkinV2 skin){
  if(!src||buf==null||buf.stride!=12||buf.count<src.vertexCount)return;
  Surface s;
  if(!surfaces.TryGetValue(id,out s)||s.src!=src){
   if(s!=null)UnityEngine.Object.Destroy(s.draw);
   s=new Surface{src=src,draw=UnityEngine.Object.Instantiate(src),positions=new Vector3[src.vertexCount],ids=new int[src.subMeshCount]};
   s.draw.MarkDynamic();surfaces[id]=s;
   for(int i=0;i<s.ids.Length;i++)s.ids[i]=skin&&i<skin.materialNames.Length?Classify(skin.materialNames[i]):5;
  }
  buf.GetData(s.positions,0,0,s.positions.Length);s.draw.vertices=s.positions;
  // Move a few millimetres towards the eye to tolerate tessellation differences.
  var eye=cam.transform.position;
  var matrix=Matrix4x4.Translate(eye)*Matrix4x4.Scale(Vector3.one*(skin ? .9985f : .997f))*Matrix4x4.Translate(offset-eye);
  for(int i=0;i<s.ids.Length;i++){
   if(skin&&i<skin.materialsEnabled.Length&&!skin.materialsEnabled[i])continue;
   cb.DrawMesh(s.draw,matrix,paint[s.ids[i]],i,0);
  }
 }
 public void Render(Controller o){
  if(skins==null||Time.unscaledTime>refresh){
   skins=UnityEngine.Object.FindObjectsOfType<DAZSkinV2>();
   wraps=UnityEngine.Object.FindObjectsOfType<DAZSkinWrap>();refresh=Time.unscaledTime+2;
  }
  for(int i=0;i<6;i++)paint[i].SetColor("_Color",new Color(o.areaAmount[i]*.01f,o.areaTone[i]*.01f,o.areaDetail[i]*.01f,o.feather));
  cb.Clear();cb.SetRenderTarget(map,BuiltinRenderTextureType.Depth);
  cb.ClearRenderTarget(false,true,paint[0].GetColor("_Color"));
  foreach(var s in skins){
   if(!s||!s.isActiveAndEnabled)continue;
   var buf=s.delayDisplayOneFrame?s.delayedVertsBuffer:(s.useSmoothing?s.smoothedVertsBuffer:s.rawVertsBuffer);
   foreach(var g in wraps){
    if(!g||!g.isActiveAndEnabled||g.renderSuspend||g.skin!=s||!g.GetComponentInParent<DAZClothingItem>())continue;
    var mesh=typeof(DAZSkinWrap).GetField("mesh",flags)?.GetValue(g) as Mesh;
    var vertices=typeof(DAZSkinWrap).GetField(s.delayDisplayOneFrame?"_delayedVertsBuffer":"_drawVerticesBuffer",flags)?.GetValue(g) as ComputeBuffer;
    Draw(g.GetInstanceID(),mesh,vertices,Vector3.zero,null);
   }
   Draw(s.GetInstanceID(),s.GetMesh(),buf,s.drawOffset,s);
  }
  cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
 }
 public void Dispose(){
  if(cam)cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffects,cb);cb.Release();
  foreach(var s in surfaces.Values)UnityEngine.Object.Destroy(s.draw);
  foreach(var m in paint)UnityEngine.Object.Destroy(m);
  UnityEngine.Object.Destroy(map);
 }
}
