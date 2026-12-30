using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
public sealed partial class Controller {
 internal bool portable;
 internal static IntPtr renderSmall;
 internal delegate int SubmitSmall(IntPtr low,IntPtr hi,IntPtr output,int mode);
 delegate int InitSmall(string path,int vendor);
 delegate void StopSmall();
 internal static SubmitSmall submitSmall;
 static StopSmall endSmall;
 void OnApplicationQuit(){if(endSmall!=null)endSmall();}
 void InitPortable(){
  if(renderSmall!=IntPtr.Zero)return;
  string root=Path.Combine(Doorstop.Entrypoint.Root,"Portable");
  var mod=LoadLibrary(Path.Combine(root,"NovaSmall.dll"));
  if(mod==IntPtr.Zero)throw new Exception("Portable runtime missing");
  var start=(InitSmall)Marshal.GetDelegateForFunctionPointer(GetProcAddress(mod,"StartSmall"),typeof(InitSmall));
  endSmall=(StopSmall)Marshal.GetDelegateForFunctionPointer(GetProcAddress(mod,"EndSmall"),typeof(StopSmall));
  submitSmall=(SubmitSmall)Marshal.GetDelegateForFunctionPointer(GetProcAddress(mod,"QueueSmall"),typeof(SubmitSmall));
  nrState=(StateFn)Marshal.GetDelegateForFunctionPointer(GetProcAddress(mod,"CountSmall"),typeof(StateFn));
  renderSmall=GetProcAddress(mod,"RenderSmall");
  start(root,SystemInfo.graphicsDeviceVendorID);
  Doorstop.Entrypoint.Log("Small31 Vulkan started");
 }
 void PortablePanel(){
  Label(new Rect(17,85,310,25),"Neural Rendering",13,gold,true);
  if(Switch(122,"Neural Rendering",ref nrRequested))Set("Small.Enabled",nrRequested);
  int n=Options(161,new[]{"Standard","Enhanced","Ultra"},nrPasses-1)+1;
  if(n!=nrPasses){nrPasses=n;Set("Small.Passes",n);}
  NrSlider(207,"Effect Strength","Small.Amount",ref nrPercent,100);
  int count=nrState==null?0:nrState();
  string hint=CameraNotice();
  Label(new Rect(17,275,316,25),!useNR?"Off":hint!=""?hint:count<0?"Unavailable ("+count+")":count<=1?"Starting...":"Active",13,gold,true);
  Label(new Rect(17,317,315,24),"Desktop only. DLSS is unavailable in this mode.",12,muted);
 }
}
public sealed partial class NovaCameraNR {
 RenderTexture reduced;
 void PortableFrame(RenderTexture src,RenderTexture dst){
  if(Controller.nrState()<=0){Graphics.Blit(src,dst);return;}
  if(!input||!input.IsCreated()||input.width!=src.width||input.height!=src.height){
   Clear();input=Make(src.width,src.height,RenderTextureFormat.ARGBHalf);
   output=Make(src.width,src.height,RenderTextureFormat.ARGBHalf);
   reduced=new RenderTexture(640,360,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);reduced.Create();
  }
  Graphics.Blit(src,input);Graphics.Blit(input,reduced);RenderTexture.active=null;
  int i=Controller.submitSmall(reduced.GetNativeTexturePtr(),input.GetNativeTexturePtr(),output.GetNativeTexturePtr(),owner.nrPasses*256+owner.nrPercent);
  if(i>=0){GL.IssuePluginEvent(Controller.renderSmall,i);fresh=false;}
  Graphics.Blit(i>=0?output:input,dst);
 }
}
