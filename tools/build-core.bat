@echo off
rem 只重建两个 ctcore DLL（避开本机 MSBuild 环境变量重复键问题）
rem 必须 Rebuild：本机 TrackFileAccess=false 下增量检查不可靠，改过的 .c 可能不重编。
rem 先递增构建号：载荷身份变了，已注入的旧副本会被注入器识别并自动重注。
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0bump-build.ps1" || goto fail
set https_proxy=
set http_proxy=
set no_proxy=
set "PATH=C:\Windows\system32;C:\Windows;C:\Windows\System32\Wbem"
call "D:\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul 2>&1
cd /d D:\Github\Curtain
set MSB="D:\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
set OPTS=-p:Configuration=Release -p:SolutionDir=D:\Github\Curtain\ -p:TrackFileAccess=false -v:q -nologo
%MSB% ctcore-x64\ctcore-x64.vcxproj -p:Platform=x64 -t:Rebuild %OPTS% || goto fail
%MSB% ctcore-x86\ctcore-x86.vcxproj -p:Platform=Win32 -t:Rebuild %OPTS% || goto fail
echo CORE_OK
exit /b 0
:fail
echo CORE_FAIL level=%ERRORLEVEL%
exit /b 1
