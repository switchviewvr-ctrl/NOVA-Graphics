param(
 [Parameter(Mandatory)][string]$VaM,
 [Parameter(Mandatory)][string]$DLSS,
 [string]$BepInEx = (Join-Path $VaM 'BepInEx')
)
$ErrorActionPreference='Stop'
$managed=(Resolve-Path "$VaM/VaM_Data/Managed").Path
$core=(Resolve-Path "$BepInEx/core/BepInEx.dll").Path
$sdk=(Resolve-Path $DLSS).Path
$vswhere="${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs=& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if(!$vs){throw 'Install Visual Studio with Desktop development with C++.'}
$kits="${env:ProgramFiles(x86)}\Windows Kits\10\bin"
$dxc=(Get-ChildItem "$kits/*/x64/dxc.exe" | Sort-Object {[version]$_.Directory.Parent.Name} | Select-Object -Last 1).FullName
if(!$dxc){throw 'Windows SDK with dxc.exe required.'}
$dotnetSdk=dotnet --version
$csc=Join-Path (Split-Path (Get-Command dotnet).Source) "sdk/$dotnetSdk/Roslyn/bincore/csc.dll"
$out="$PSScriptRoot/out"
$stage="$out/stage/BepInEx"
$pt="$stage/NOVA/PTLab"
New-Item -ItemType Directory -Force "$stage/plugins","$stage/NOVA/NR",$pt | Out-Null
Push-Location $out
try {
 $refs=foreach($name in 'mscorlib','System','System.Core','UnityEngine','UnityEngine.CoreModule','UnityEngine.VRModule','UnityEngine.IMGUIModule','UnityEngine.InputModule','UnityEngine.TextRenderingModule','Assembly-CSharp'){"/reference:$managed\$name.dll"}
 $files=foreach($unit in 'Controller','Indirect','NovaCaptureNR','NovaDirectNR','NovaRegions','Portable','Lab','Entry','Stereo'){"$PSScriptRoot/managed/$unit.cs"}
 & dotnet $csc /noconfig /nostdlib /target:library /nologo /optimize+ "/out:$stage/plugins/SwitchViewVR.NOVA.dll" $refs "/reference:$core" $files
 if($LASTEXITCODE){throw 'Managed compilation failed.'}
 & "$PSScriptRoot/native.cmd" $vs $sdk
 if($LASTEXITCODE){throw 'Native compilation failed.'}
 foreach($entry in 'trace','learn','smoothGI','combine','reflectHQ'){
  & $dxc -T cs_6_5 -HV 2021 -enable-16bit-types -E $entry -Fo "$pt/$entry.bin" "$PSScriptRoot/native/lighting/trace.hlsl"
  if($LASTEXITCODE){throw "Shader compilation failed for $entry"}
 }
 Write-Output "Built $stage. NVIDIA runtime DLLs must be supplied separately."
} finally {Pop-Location}
