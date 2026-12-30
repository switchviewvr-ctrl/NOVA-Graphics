using BepInEx;
using System.IO;
using UnityEngine;
namespace Doorstop {
 [BepInPlugin("com.switchviewvr.nova","NOVA by SwitchViewVR","0.1.0")]
 [BepInProcess("VaM.exe")]
 public sealed class Entrypoint : BaseUnityPlugin {
  internal static readonly string Root=Path.Combine(Paths.BepInExRootPath,"NOVA");
  static BepInEx.Logging.ManualLogSource log;
  internal static void Log(string text){if(log!=null)log.LogInfo(text);}
  void Awake(){
   log=Logger;
   if(SystemInfo.graphicsDeviceVendorID!=0x10de||SystemInfo.graphicsDeviceType!=UnityEngine.Rendering.GraphicsDeviceType.Direct3D11){
    Logger.LogWarning("NOVA requires NVIDIA RTX and Direct3D 11.");return;
   }
   if(!Directory.Exists(Root)){Logger.LogError("Missing BepInEx/NOVA. Extract the complete NOVA package.");return;}
   if(gameObject.GetComponent<Controller>()==null)gameObject.AddComponent<Controller>();
   Log("NOVA ready. F5 toggles the menu.");
  }
 }
}
