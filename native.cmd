@echo off
setlocal
call "%~1\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1
cl /EHsc /std:c++20 /O2 /nologo /I "%~2\include" /LD "%~dp0native\ngx\Neural.cpp" d3d11.lib d3d12.lib dxgi.lib d3dcompiler.lib advapi32.lib user32.lib "%~2\lib\Windows_x86_64\x64\nvsdk_ngx_s.lib" /Fe:stage\BepInEx\NOVA\NR\nvngx.dll /link /IMPLIB:nvngx.lib
if errorlevel 1 exit /b 1
cl /std:c++20 /EHsc /O2 /nologo /LD "%~dp0native\lighting\pt.cpp" d3dcompiler.lib d3d12.lib d3d11.lib dxgi.lib /Fe:stage\BepInEx\NOVA\PTLab\NovaPT.dll /link /IMPLIB:NovaPT.lib
exit /b %errorlevel%
