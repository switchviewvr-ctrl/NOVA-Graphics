# NOVA Graphics

A free desktop and VR graphics plugin by SwitchViewVR. NOVA adds neural rendering, adjustable render resolution, regional controls and lighting effects to Virt-A-Mate.

**Public beta 0.1.2** · Windows x64 · VaM 1.22.0.13 · NVIDIA RTX · Direct3D 11

> [!WARNING]
> **VR users — turn ASW (Asynchronous Spacewarp) off.** Synthesized frames can make straight edges ripple and objects wobble during motion. Change this in your VR runtime. NOVA leaves your runtime settings untouched.

## VR beta

NOVA now processes each eye separately for Neural Rendering and Super Resolution. Lighting also supports stereo rendering. Headset and runtime coverage is limited.

If performance drops, lower the headset render resolution and start with one Neural Rendering pass. Press F6 to compare with the original view. If custom hair looks transparent, press **Ctrl+H** to cycle between Fuller (default), Cutout and Original.

## Features

- **DLSS Super Resolution** lets you adjust render resolution with a slider to balance detail and FPS.
- **Neural Rendering** offers three looks (Original, Refined and Stylized). Use Targeting to adjust strength, color and detail by region.
- **Neural Guiding** gives you control over indirect light, contact shadows, color bleed and ambient light.
- **Lighting effects** include ray-traced shadows and reflections, adjustable reflection resolution, skin scattering, hair shading and HDR tonemapping.
- **Live comparison** lets you switch to the original view with F6 and check FPS and frame time in the menu.

## Could NOVA run on AMD?

**Version 0.1.2 only starts on NVIDIA GPUs.** I don't have an AMD GPU to test with, so I can't confirm Radeon compatibility or performance.

Hair shading works through Unity materials and could be a first candidate for AMD support. Neural Guiding, ray-traced shadows and reflections, skin scattering and HDR tonemapping could also be possible on Radeon GPUs with DirectX Raytracing 1.1 support. They share a lighting backend that would need to be enabled and tested on AMD.

DLSS Super Resolution and Neural Rendering rely on NVIDIA libraries in this build. There is no AMD fallback for either feature.

## Play

**[Download NOVA Graphics for Windows](https://github.com/switchviewvr-ctrl/NOVA-Graphics/releases/download/v0.1.2-beta/NOVA-0.1.2-Beta-BepInEx5-Win64.zip)** · [Beta release notes](https://github.com/switchviewvr-ctrl/NOVA-Graphics/releases/tag/v0.1.2-beta) · [Changelog](CHANGELOG.md)

The **Windows ZIP** includes both NVIDIA runtime files (`nvngx_dlss.dll` and `nvngx_dlssnr.dll`) in `BepInEx/NOVA/NR/`. No separate DLL download is needed. The **source archives** omit both files.

1. Close VaM. If you have no loader, install BepInEx 5 x64 beside VaM.exe. The Windows package includes an optional copy. Preserve any existing loader configuration.
2. Merge the release's BepInEx folder into the VaM directory.
3. Launch VaM in desktop or VR mode. F5 toggles the menu and F6 compares the original image.

Under DLSS → NR, choose Original, Refined or Stylized. Original is the first neural look. Use F6 for the unprocessed VaM view. Standard runs one pass, Enhanced runs two, and Ultra estimates a third from two passes. New configurations default to Enhanced. NOVA requests NR preset 2 and applies Light & Color in the first pass only. The second pass uses zero local tone. Existing quality selections are preserved. Targeting lets you adjust Effect Strength, Light & Color and Detail Strength per area. Under SR, Processing Order sets whether Neural Rendering runs before or after Super Resolution.

**Light Guard** limits strong changes in brightness introduced by Neural Rendering. It applies across the image. It defaults to 0% (off) to preserve the NR look. Increase it if faces appear to change lighting as the camera turns. Updates preserve saved values. Double-click the slider to reset it to 0%.

Start with 50% reflection resolution. Hidden parts of characters can disappear in reflections. Lighting effects are session-only. The experimental portable backend is outside this release.

To uninstall, remove BepInEx/plugins/SwitchViewVR.NOVA.dll and BepInEx/NOVA with VaM closed.

## Window Camera

On desktop, switch the main monitor to VaM’s Window Camera to use SR and NR on that view. The small live preview uses NR with its own frame history. Press F6 to compare with VaM. The VR spectator view has not been tested.

Update the plugin and the native adapter together with VaM closed. Mixing versions can prevent NR and SR from loading.

## Build from source

Use Windows x64, PowerShell 7, a .NET SDK with Roslyn, Visual Studio with the x64 C++ toolchain, and a Windows SDK containing dxc.exe with Shader Model 6.5 support. The build references the game's own Mono assemblies. It does not install or launch anything.

Supply a local VaM installation, [BepInEx 5.4.23.5 x64](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5) and the [NVIDIA DLSS SDK](https://github.com/NVIDIA/DLSS). Fetch Git LFS content for the SDK. It must include the headers and lib/Windows_x86_64/x64/nvsdk_ngx_s.lib.

~~~powershell
./Build.ps1 -VaM 'D:\Games\VaM' -DLSS 'D:\SDKs\DLSS'
~~~

If your BepInEx folder is elsewhere, pass -BepInEx with the directory containing core. Output goes to out/stage/BepInEx. Each build creates the managed plugin, both native adapters and five lighting shaders.

If you build from source, copy `nvngx_dlss.dll` and `nvngx_dlssnr.dll` into `out/stage/BepInEx/NOVA/NR/` before installing. The tested Windows release uses version 310.9.16.0. NR checks the file hash at startup when enabled. The native adapter named nvngx.dll is built from native/ngx and must remain beside them.

### Official NVIDIA downloads

Both DLLs are included in the NOVA Windows ZIP. For source builds, these official x64 files match the SHA-256 hashes below.

- **Super Resolution** — [NVIDIA DLSS SDK v310.9.16](https://github.com/NVIDIA/DLSS/blob/v310.9.16/lib/Windows_x86_64/rel/nvngx_dlss.dll) · [Download `nvngx_dlss.dll`](https://raw.githubusercontent.com/NVIDIA/DLSS/v310.9.16/lib/Windows_x86_64/rel/nvngx_dlss.dll)
- **Neural Rendering** — [NVIDIA RTX Remix 1.6.1](https://github.com/NVIDIAGameWorks/rtx-remix/releases/tag/remix-1.6.1) · [Download the x64 release ZIP](https://github.com/NVIDIAGameWorks/rtx-remix/releases/download/remix-1.6.1/rtx-remix-for-x64-games-release-remix-1.6.1.zip) and extract only `nvngx_dlssnr.dll` from the archive root.

| File | Tested SHA-256 |
| --- | --- |
| nvngx_dlss.dll | D00B5B0AB29C3CA101B70C3A5ECB3A01B7EF33766A3383A28A18623083E6123E |
| nvngx_dlssnr.dll | 2BC19BC09A7B89DD44F73E2AC0108FCC586E2154BDD0830F242F4F040E28789F |
| nvsdk_ngx_s.lib (build only) | 4E5D355086D2BC11E1A0842457D2519EA528EE1F3E112C45679A84960C07DFF3 |

The managed folder contains the BepInEx entry point, UI and camera integration. The portable code is dormant in this build. The native/lighting folder contains the Direct3D bridge, live geometry updates and shader code.

## License

SwitchViewVR's original NOVA source is available under the [MIT License](LICENSE). Contributions and commercial reuse of that code are welcome. Keep the copyright and license notice with copies or substantial portions.

Third-party software retains its own terms. The Git source tree excludes NVIDIA SDK files, models, runtime binaries, VaM, Unity and BepInEx. The Windows release ZIP bundles the two NVIDIA DLLs listed above, an optional BepInEx package and license files under `Licenses/`. The MIT grant does not cover those components or authorize redistribution of a linked SDK. Review the [NVIDIA SDK terms](https://github.com/NVIDIA/DLSS/blob/v310.9.16/LICENSE.txt) and applicable runtime terms before distributing builds.

NOVA is an independent community project. NVIDIA and DLSS are trademarks of NVIDIA Corporation. No endorsement by NVIDIA or Meshed VR is implied.
