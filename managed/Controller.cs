using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using BootLog=Doorstop.Entrypoint;
public sealed partial class Controller:MonoBehaviour{
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr LoadLibrary(string f);
 [DllImport("kernel32.dll",CharSet=CharSet.Ansi,ExactSpelling=true)] static extern IntPtr GetProcAddress(IntPtr m,string name);
 readonly Dictionary<string,int> settings=new Dictionary<string,int>();
 string file=Path.Combine(BootLog.Root,"settings.ini");
 bool minimized;
 bool power=true,compare,show=true,dirty,qa;
 public bool live{get{return power&&!compare;}}
 int Num(string k,int d,int lo,int hi){int v;return settings.TryGetValue(k,out v)?Mathf.Clamp(v,lo,hi):d;}
 bool Flag(string k,bool d){return Num(k,d?1:0,0,1)==1;}
 void Set(string k,int v){settings[k]=v;dirty=true;}
 void Set(string k,bool v){Set(k,v?1:0);}
 // Keep the GPU context and pass handles alive while editing the look.
 void Changed(){if(nrCam)nrCam.InvalidateNRHistory();}
 void Awake(){
  qa=false;portable=false;
  if(File.Exists(file))foreach(string line in File.ReadAllLines(file)){
   var p=line.Split('=');int v;if(p.Length==2&&int.TryParse(p[1],out v))settings[p[0]]=v;
  }
  RestoreNR();power=Flag("Enabled",true);nrRequested=Flag("NeuralRendering",false);
  foreach(string key in new[]{"NR5.Overlap","NR.Speed","NR6.FG","Small.Reuse"})if(settings.Remove(key))dirty=true;
  lightGuard=Num("NR.LightGuard",LightDefault,0,100);
  nrPasses=Num("NR4.Passes",2,1,3);nrStyle=Num("NR4.Style",0,0,2);nrTone=Num("NR4.Tone",100,0,200);nrDetail=Num("NR4.Detail",100,0,200);nrPercent=Num("NRPercent",100,0,100);
  foreach(string k in new List<string>(settings.Keys))if(k.StartsWith("GI.")){settings.Remove(k);dirty=true;}SetupPT();
 }
 void Save(){
  if(!dirty||qa)return;
  try{using(var f=new StreamWriter(file))foreach(var v in settings)f.WriteLine(v.Key+"="+v.Value);}
  catch(Exception e){BootLog.Log(e.Message);}dirty=false;
 }
 float elapsed,ms;int frames;
 void Update(){
  if(Input.GetKeyDown(KeyCode.F5))show=!show;
  if(Input.GetKeyDown(KeyCode.F6))compare=!compare;
  elapsed+=Time.unscaledDeltaTime;frames++;
  if(elapsed>.5f){ms=elapsed*1000f/frames;elapsed=0;frames=0;Save();}
  SelectCamera();TickHair();TickPT();TickGI();TickNR();
 }
 void OnDisable(){ReleaseHair();ReleaseNR();ReleaseGI();StopDriver();SelectPT(0);Save();}
 static Color gold=new Color32(239,198,92,255),muted=new Color32(206,198,179,255),black=new Color32(14,14,14,255);
 void Box(Rect r,Color c){var old=GUI.color;GUI.color=c;GUI.DrawTexture(r,Texture2D.whiteTexture);GUI.color=old;}
 GUIStyle label;
 void Label(Rect r,string text,int size,Color color,bool bold=false,TextAnchor anchor=TextAnchor.MiddleLeft){
  label.fontSize=size;label.fontStyle=bold?FontStyle.Bold:FontStyle.Normal;label.normal.textColor=color;label.alignment=anchor;GUI.Label(r,text,label);
 }
 bool Button(Rect r,string text,bool on){
  bool hit=GUI.Button(r,GUIContent.none,GUIStyle.none);
  Box(r,on?gold:r.Contains(Event.current.mousePosition)?new Color32(75,65,41,255):new Color32(42,40,36,255));
  label.normal.textColor=on?black:Color.white;label.alignment=TextAnchor.MiddleCenter;label.fontSize=12;label.fontStyle=FontStyle.Bold;GUI.Label(r,text,label);return hit;
 }
 bool Switch(int y,string name,ref bool value){
  Label(new Rect(17,y,242,24),name,13,Color.white);
  if(!Button(new Rect(270,y,56,24),value?"ON":"OFF",value))return false;
  value=!value;return true;
 }
 int Options(int y,string[] names,int current){
  float w=314f/names.Length;
  for(int i=0;i<names.Length;i++)if(Button(new Rect(17+w*i,y,w-4,25),names[i],current==i))return i;
  return current;
 }
 static float TrackPosition(Rect r,float x){
  return Mathf.InverseLerp(r.x+6,r.xMax-6,x);
 }
 void DrawTrack(Rect r,float fraction){
  float y=r.center.y;
  float fill=(r.width-12)*Mathf.Clamp01(fraction);
  Box(new Rect(r.x+6,y-2,r.width-12,4),new Color32(75,65,41,255));
  if(fill>0)Box(new Rect(r.x+6,y-2,fill,4),gold);
  Box(new Rect(r.x+fill,y-7,12,14),gold);
 }
 int trackDrag;
 float Track(Rect r,float value,float min,float max,float reset){
  int id=GUIUtility.GetControlID(FocusType.Passive);
  Event e=Event.current;
  if(e.type==EventType.MouseDown&&e.button==0&&GUIUtility.hotControl==0&&r.Contains(e.mousePosition)){
   if(e.clickCount==2){value=reset;e.Use();}
   else trackDrag=GUIUtility.hotControl=id;
  }
  if(trackDrag==id&&GUIUtility.hotControl==id&&e.button==0&&
     (e.type==EventType.MouseDown||e.type==EventType.MouseDrag||e.type==EventType.MouseUp)){
   value=Mathf.Lerp(min,max,TrackPosition(r,e.mousePosition.x));
   if(e.type==EventType.MouseUp)GUIUtility.hotControl=trackDrag=0;
   e.Use();
  }
  DrawTrack(r,Mathf.InverseLerp(min,max,value));
  return value;
 }
 void OnGUI(){
  if(trackDrag!=0&&(!show||minimized||GUIUtility.hotControl!=trackDrag||(!Input.GetMouseButton(0)&&Event.current.rawType!=EventType.MouseUp))){
   if(GUIUtility.hotControl==trackDrag)GUIUtility.hotControl=0;
   trackDrag=0;
  }
  if(srDrag!=0&&(!show||minimized||page!=1||GUIUtility.hotControl!=srDrag||!Input.GetMouseButton(0)&&Event.current.rawType!=EventType.MouseUp)){
   if(GUIUtility.hotControl==srDrag)GUIUtility.hotControl=0;
   srDrag=0;CommitSR(srPreview);
  }
  if(!show)return;
  if(label==null)label=new GUIStyle(GUI.skin.label);
  var matrix=GUI.matrix;var c=GUI.color;GUI.color=Color.white;
  float scale=Mathf.Min(1.25f,Mathf.Min(Screen.height/474f,Screen.width/370f));
  GUI.matrix=Matrix4x4.TRS(new Vector3(Screen.width-356*scale,10*scale,0),Quaternion.identity,Vector3.one*scale);
  float height=minimized?56:450;
  GUI.BeginGroup(new Rect(0,0,342,height));
  try{
   Box(new Rect(0,0,342,height),black);Box(new Rect(0,0,342,3),new Color32(158,128,45,255));
   Label(new Rect(17,12,95,34),"NOVA",23,Color.white,true);
   Label(new Rect(100,14,145,30),"SwitchViewVR",11,gold,true);
   if(Button(new Rect(230,16,54,24),power?"ON":"OFF",power)){power=!power;Set("Enabled",power);}
   if(Button(new Rect(291,16,35,24),minimized?"+":"−",false))minimized=!minimized;
   if(minimized)return;
   Label(new Rect(17,48,310,25),compare?"VaM preview    F6 to return":SystemInfo.graphicsDeviceName,12,muted);
   if(portable)PortablePanel();else DrawNRPage();
   Box(new Rect(17,380,308,1),new Color32(158,128,45,255));
   Label(new Rect(17,388,310,24),ms>0?Mathf.RoundToInt(1000/ms)+" FPS       "+ms.ToString("F2")+" ms":"Starting",14,gold,true);
   Label(new Rect(17,416,310,20),"F5   Hide menu        F6   Compare with VaM",12,muted);
  }finally{GUI.EndGroup();GUI.matrix=matrix;GUI.color=c;}
 }
}
