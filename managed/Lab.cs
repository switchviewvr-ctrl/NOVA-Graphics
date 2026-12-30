using UnityEngine;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Boot=Doorstop.Entrypoint;
public partial class Controller{
 internal int ptMode;
 static readonly string native=System.IO.Path.Combine(Boot.Root,@"PTLab\NovaPT.dll");
 delegate IntPtr PTEventFn();
 delegate int PTStateFn();
 delegate void PTSceneFn(float[] points,int n,int[] map,int count,int[] groups,int meshes);
 delegate int PTSubmitFn(IntPtr color,IntPtr z,float[] info,int reset,IntPtr[] vertices,float[] offsets,int meshes);
 IntPtr callback;
 internal bool only;bool refreshPT=true,restart=true;
 int triangles;
 string failure="",scenePT;
 Light[] lamps;
 float[] data=new float[176];float gain=.75f,ao=.72f,bleed=1.35f,balance=.28f;
 PTStateFn PTState;PTSceneFn PTScene;PTSubmitFn PTSubmit;
 T BindPT<T>(IntPtr dll,string name){return (T)(object)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll,name),typeof(T));}
 void SetupPT(){
 if(!qa&&!portable&&Flag("NG.Enabled",false))SelectPT(1);
 }
 void LoadPT(){
 try{
 var dll=LoadLibrary(native);if(dll==IntPtr.Zero)throw new Exception("LoadLibrary PT failed");
 PTState=BindPT<PTStateFn>(dll,"PTState");
 PTScene=BindPT<PTSceneFn>(dll,"PTSceneLive");
 PTSubmit=BindPT<PTSubmitFn>(dll,"PTSubmitLive");
 callback=BindPT<PTEventFn>(dll,"PTEvent")();
 }catch(Exception e){failure="PT load failed";Boot.Log(e.ToString());}
 }
 void SelectPT(int m){
 if(m==ptMode||portable)return;
 if(m!=0){
  if(callback==IntPtr.Zero)LoadPT();
  if(callback==IntPtr.Zero)return;

  failure="";refreshPT=true;
 }else{
  only=false;
 }
 ptMode=m;restart=true;
 }
 void ToggleGuiding(bool on){
 SelectPT(on?1:0);Set("NG.Enabled",ptMode!=0);
 }
 bool ptRunning,simulateEmpty;
 float retryAt;int retries;
 void StopDriver(){
  if(ptRunning&&callback!=IntPtr.Zero)GL.IssuePluginEvent(callback,-1);
  if(ptRunning){lamps=null;liveMeshes.Clear();}
  ptRunning=false;refreshPT=true;
 }
 void TickPT(){
 if(!qa&&!portable&&Input.GetKeyDown(KeyCode.F7)){show=!(show&&!minimized&&page==3);page=3;lightingPage=0;minimized=false;}
 if(!qa&&Input.GetKeyDown(KeyCode.F8))ToggleGuiding(ptMode==0);
 var sc=SuperController.singleton;
 if(!sc||sc.isLoading){refreshPT=true;retryAt=0;retries=0;return;}
 if(scenePT!=sc.LoadedSceneName){scenePT=sc.LoadedSceneName;refreshPT=true;retryAt=0;retries=0;failure="";}
 if(!renderLighting||!sceneCamera){StopDriver();return;}
 if(!live){restart=true;return;}
 if(callback==IntPtr.Zero)LoadPT();
 if(callback==IntPtr.Zero){Array.Clear(effects,0,effects.Length);return;}
 ptRunning=true;
 if(refreshPT){
  if(Time.realtimeSinceStartup<retryAt)return;
  try{
   if(qa&&simulateEmpty){triangles=0;simulateEmpty=false;Boot.Log("QA empty scan");}else ScanPT();
   if(triangles==0){
    retryAt=Time.realtimeSinceStartup+(++retries<12?.45f:3f);
    failure=retries<12?"Waiting for meshes":"No geometry yet";return;
   }
   retryAt=0;retries=0;failure="";
  }catch(Exception e){Boot.Log(e.ToString());failure="Scan failed";SelectPT(0);Array.Clear(effects,0,effects.Length);StopDriver();}
  refreshPT=false;restart=true;
 }
 if(PTState!=null&&PTState()<0){failure="PT failed - see pt.log";SelectPT(0);Array.Clear(effects,0,effects.Length);StopDriver();}
 }
 float EffectRow(int y,string title,float value,float max,float def){
 Label(new Rect(17,y,160,23),title+"  "+Mathf.RoundToInt(value*100)+"%",12,Color.white);
 return Track(new Rect(178,y,147,23),value,0,max,def);
 }
 void DrawPT(){
 gain=EffectRow(175,"Indirect light",gain,3,.75f);
 float oldAO=ao,oldBleed=bleed;
 ao=EffectRow(200,"Contact shadows",ao,1,.72f);
 bleed=EffectRow(225,"Color bleed",bleed,2,1.35f);

 balance=EffectRow(250,"Ambient cut",balance,.85f,.28f);
 if((oldAO==0)!=(ao==0)||Mathf.Abs(oldBleed-bleed)>.1f)restart=true;
 if(ptMode!=0&&Button(new Rect(17,302,151,26),"Indirect only",only)){only=!only;restart=true;}
 if(ptMode!=0&&Button(new Rect(175,302,151,26),"Rescan scene",false))refreshPT=true;
 var status=failure!=""?failure:!live?"Enable NOVA / exit F6":XR&&!sceneCamera?"Waiting for VR camera":ptMode==0?"Off   /   F8 toggle":nrFault!=""?nrFault:refreshPT||PTState()==0?"Starting":"Active";
 Label(new Rect(17,334,310,24),status,12,muted);
 }
 Dictionary<Texture,Color> averages=new Dictionary<Texture,Color>();
 Color MeanPT(Texture t){
 if(!t||!(t is Texture2D))return Color.white;
 Color c;if(averages.TryGetValue(t,out c))return c;
 var prev=RenderTexture.active;var rt=RenderTexture.GetTemporary(8,8,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
 var copy=new Texture2D(8,8,TextureFormat.RGBA32,false,true);
 try{
 Graphics.Blit(t,rt);RenderTexture.active=rt;copy.ReadPixels(new Rect(0,0,8,8),0,0);
 c=Color.black;foreach(Color pixel in copy.GetPixels())c+=pixel/64f;
 averages[t]=c;
 }finally{RenderTexture.active=prev;RenderTexture.ReleaseTemporary(rt);Destroy(copy);}
 return c;
 }
 sealed class LivePTMesh{
  internal DAZSkinV2 skin;
  internal DAZSkinWrap wrap;
  internal Mesh mesh;
  internal int vertices;
  internal bool clothing;
  internal ComputeBuffer Buffer(){
   if(!skin||!skin.isActiveAndEnabled||!mesh||mesh.vertexCount!=vertices)return null;
   if(!clothing)return skin.GetMesh()!=mesh?null:skin.delayDisplayOneFrame?skin.delayedVertsBuffer:(skin.useSmoothing?skin.smoothedVertsBuffer:skin.rawVertsBuffer);
   if(!wrap||!wrap.isActiveAndEnabled||wrap.renderSuspend||wrap.skin!=skin||wrapMesh?.GetValue(wrap) as Mesh!=mesh)return null;
   return (skin.delayDisplayOneFrame?delayed:draw)?.GetValue(wrap) as ComputeBuffer;
  }
 }
 const System.Reflection.BindingFlags wrapFlags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
 static readonly System.Reflection.FieldInfo wrapMesh=typeof(DAZSkinWrap).GetField("mesh",wrapFlags),delayed=typeof(DAZSkinWrap).GetField("_delayedVertsBuffer",wrapFlags),draw=typeof(DAZSkinWrap).GetField("_drawVerticesBuffer",wrapFlags);
 readonly List<LivePTMesh> liveMeshes=new List<LivePTMesh>();
 IntPtr[] verticesPT;
 float[] offsetsPT;
 void ScanPT(){
 averages.Clear();
 var p=new List<Vector3>();var cam=sceneCamera;
 int meshes=0,skins=0;
 foreach(var f in FindObjectsOfType<MeshFilter>()){
 var m=f.sharedMesh; var r=f.GetComponent<MeshRenderer>();
 if(!m||!m.isReadable||!r||!r.enabled||f.gameObject.layer!=0||m.vertexCount==0||r.bounds.size.magnitude<.11f||r.bounds.size.magnitude>75||r.bounds.SqrDistance(cam.transform.position)>225)continue;
 if(f.name.ToLowerInvariant().Contains("collider"))continue;
 var vs=m.vertices;var mat=r.localToWorldMatrix;for(int i=0;i<vs.Length;i++)vs[i]=mat.MultiplyPoint3x4(vs[i]);
 var mats=r.sharedMaterials;
 for(int k=0;k<m.subMeshCount;k++){
 if(m.GetTopology(k)!=MeshTopology.Triangles)continue;
 var matl=k<mats.Length?mats[k]:null;
 if(!matl||matl.renderQueue>=2900||matl.GetTag("RenderType",false,"")=="Transparent")continue;
 Color c=matl&&matl.HasProperty("_Color")?matl.color:Color.white;
 if(c.a<.1f)continue;
 if(matl&&matl.HasProperty("_MainTex"))c*=MeanPT(matl.mainTexture);
 float gloss=.15f;
 if(matl){
 if(matl.HasProperty("_Glossiness"))gloss=matl.GetFloat("_Glossiness");
 else if(matl.HasProperty("_Smoothness"))gloss=matl.GetFloat("_Smoothness");
 else if(matl.HasProperty("_Shininess"))gloss=Mathf.Sqrt(Mathf.Clamp01(matl.GetFloat("_Shininess")));
 // Custom assets may use _Metallic for textures. Only read the known scalar layout.
 if(matl.shader&&matl.shader.name=="Standard"&&matl.HasProperty("_Metallic"))gloss=Mathf.Max(gloss,matl.GetFloat("_Metallic")*.85f);
 }
 var rgb=new Vector3(Mathf.Clamp(c.r,.04f,.9f),Mathf.Clamp(c.g,.04f,.9f),Mathf.Clamp(c.b,.04f,.9f));
 rgb.x+=2*Mathf.RoundToInt(Mathf.Clamp01(gloss)*64);
 AddPT(p,vs,m.GetTriangles(k),rgb);
 }
 meshes++;
 }
 liveMeshes.Clear();
 var indices=new List<int>();var counts=new List<int>();int cloth=0;
 void Register(DAZSkinV2 skin,DAZSkinWrap wrap,Mesh mesh){
  if(!mesh||!mesh.isReadable)return;
  var liveMesh=new LivePTMesh{skin=skin,wrap=wrap,mesh=mesh,vertices=mesh.vertexCount,clothing=wrap!=null};
  var buf=liveMesh.Buffer();
  if(buf==null||buf.stride!=12||buf.count<mesh.vertexCount)return;
  var ix=mesh.triangles;
  if(ix.Length==0||ix.Length%3!=0||p.Count+ix.Length/3*4>7200000)return;
  indices.AddRange(ix);counts.Add((wrap==null?-1:1)*(ix.Length/3));liveMeshes.Add(liveMesh);
  if(wrap==null)skins++;else cloth++;
 }
 foreach(var s in FindObjectsOfType<DAZSkinV2>())if(s.isActiveAndEnabled)Register(s,null,s.GetMesh());
 foreach(var g in FindObjectsOfType<DAZSkinWrap>()){
  if(!g.isActiveAndEnabled||g.renderSuspend||!g.skin||!g.GetComponentInParent<DAZClothingItem>())continue;
  Register(g.skin,g,wrapMesh?.GetValue(g) as Mesh);
 }
 verticesPT=new IntPtr[liveMeshes.Count];offsetsPT=new float[liveMeshes.Count*3];
 Boot.Log("PT clothing "+cloth+" textures "+averages.Count);averages.Clear();

 triangles=p.Count/4+indices.Count/3;
 lamps=FindObjectsOfType<Light>();if(qa)Array.Sort(lamps,(a,b)=>(a.name=="QA backlight"?0:1).CompareTo(b.name=="QA backlight"?0:1));
 Boot.Log("PT triangles "+triangles+" meshes "+meshes+" skins "+skins+" lights "+lamps.Length);
 if(triangles==0)return;
 var arr=new float[triangles*12];for(int i=0;i<p.Count;i++){arr[i*3]=p[i].x;arr[i*3+1]=p[i].y;arr[i*3+2]=p[i].z;}
 PTScene(arr,arr.Length,indices.ToArray(),indices.Count,counts.ToArray(),counts.Count);failure="";
 }
 static void AddPT(List<Vector3> p,Vector3[] v,int[] ix,Vector3 col){
 for(int i=0;i+2<ix.Length&&p.Count<7200000;i+=3){p.Add(v[ix[i]]);p.Add(v[ix[i+1]]);p.Add(v[ix[i+2]]);p.Add(col);}
 }
 internal void RenderPT(Camera cam,RenderTexture color,RenderTexture z,bool reset,int eye){
 if(!renderLighting||refreshPT||!z||triangles==0)return;

 if(eye<0)return;
 var index=(Camera.StereoscopicEye)eye;
 var view=XR?cam.GetStereoViewMatrix(index):cam.worldToCameraMatrix;
 var proj=XR?cam.GetStereoProjectionMatrix(index):cam.projectionMatrix;
 var origin=XR?view.inverse.MultiplyPoint3x4(Vector3.zero):cam.transform.position;
 var vp=GL.GetGPUProjectionMatrix(proj,true)*view;
 var ivp=vp.inverse;
 for(int k=0;k<16;k++){data[k]=vp[k];data[k+16]=ivp[k];}
 for(int k=0;k<3;k++)data[48+k]=origin[k];
 int j=0;
 foreach(var l in lamps){
 if(!l||!l.isActiveAndEnabled||l.type==LightType.Area||l.intensity<=0)continue;
 int off=60+j*12;var t=l.transform;
 for(int k=0;k<3;k++){data[off+k]=t.position[k];data[off+4+k]=l.color.linear[k]*l.intensity;data[off+8+k]=t.forward[k];}
 data[off+3]=l.type==LightType.Directional?-1:l.range;
 data[off+11]=l.type==LightType.Spot?Mathf.Cos(l.spotAngle*Mathf.Deg2Rad*.5f):-1;
 if(++j==8)break;
 }
 data[56]=ptMode!=0?gain:0;data[57]=j;data[59]=only?1:0;
 data[156]=ptMode!=0?ao:0;data[157]=ptMode!=0?bleed:1;data[158]=effects[2]?level[2]*2:0;data[159]=ptMode!=0?balance:0;
 data[160]=Amount(0);data[161]=Amount(1);data[162]=Amount(4);data[163]=reflectionScale;
 
 try{
  for(int k=0;k<liveMeshes.Count;k++){
   var m=liveMeshes[k];var buf=m.Buffer();
   if(buf==null||buf.stride!=12||buf.count<m.vertices||(verticesPT[k]=buf.GetNativeBufferPtr())==IntPtr.Zero){refreshPT=true;return;}
   var offset=m.clothing?Vector3.zero:m.skin.drawOffset;
   for(int jx=0;jx<3;jx++)offsetsPT[k*3+jx]=offset[jx];
  }
 }catch(Exception e){Boot.Log(e.ToString());refreshPT=true;retryAt=Time.realtimeSinceStartup+.5f;return;}
 int slot=PTSubmit(color.GetNativeTexturePtr(),z.GetNativeTexturePtr(),data,(restart||reset?1:0)|(XR?4|(eye<<1):0),verticesPT,offsetsPT,verticesPT.Length);
 if(slot>=0){GL.IssuePluginEvent(callback,slot);restart=false;}
 }
}
