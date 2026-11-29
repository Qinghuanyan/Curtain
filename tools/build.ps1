# 构建脚本（绕开本机 MSBuild 环境变量大小写重复键问题）
# 用法：pwsh -NoProfile -File tools/build.ps1
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$msbuild = 'D:\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\MSBuild.exe'
$vcvars = 'D:\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat'
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'

if (-not (Test-Path $msbuild)) { throw "找不到 MSBuild：$msbuild" }
if (-not (Test-Path $dotnet)) { throw "找不到 dotnet：$dotnet（先跑 dotnet-install.ps1）" }

$bat = @"
@echo off
rem 本机存在 HTTPS_PROXY/https_proxy 这类大小写重复键，MSBuild ToolTask 复制环境时会抛 MSB6001
rem 先递增载荷构建号（同时刷新 BuildInfo.g.cs），再全量 Rebuild：增量检查在本机不可靠。
set https_proxy=
set http_proxy=
set no_proxy=
powershell -NoProfile -ExecutionPolicy Bypass -File "$root\tools\bump-build.ps1" || goto :fail
set "PATH=C:\Windows\system32;C:\Windows;C:\Windows\System32\Wbem"
call "$vcvars" >nul 2>&1
cd /d $root
set MSB="$msbuild"
set OPTS=-p:Configuration=Release -p:SolutionDir=$root\ -p:TrackFileAccess=false -v:m -nologo
%MSB% ctcore-x64\ctcore-x64.vcxproj -p:Platform=x64 -t:Rebuild %OPTS% || goto :fail
%MSB% ctcore-x86\ctcore-x86.vcxproj -p:Platform=Win32 -t:Rebuild %OPTS% || goto :fail
%MSB% Service64\Service64.vcxproj -p:Platform=x64 %OPTS% || goto :fail
%MSB% Service32\Service32.vcxproj -p:Platform=Win32 %OPTS% || goto :fail
"$dotnet" build Stager\Stager.csproj -c Release -p:SolutionDir=$root\ -nologo || goto :fail
"$dotnet" build CurtainConsole\CurtainConsole.csproj -c Release -nologo || goto :fail
%MSB% Install\Install.vcxproj -p:Platform=Win32 %OPTS% || goto :fail
rem Uninstall 的 rc 要嵌入 Uninstall64.exe，必须先编 64 位
%MSB% Uninstall64\Uninstall64.vcxproj -p:Platform=x64 %OPTS% || goto :fail
%MSB% Uninstall\Uninstall.vcxproj -p:Platform=Win32 %OPTS% || goto :fail
echo BUILD_OK
exit /b 0
:fail
echo BUILD_FAIL level=%ERRORLEVEL%
exit /b 1
"@

$batPath = Join-Path $env:TEMP 'curtain-build.bat'
Set-Content -LiteralPath $batPath -Value $bat -Encoding ASCII

# 用干净环境启动，避免把当前会话的重复变量带进去
$log = Join-Path $env:TEMP 'curtain-build.log'
$process = Start-Process -FilePath cmd.exe `
    -ArgumentList '/c', "`"$batPath`" > `"$log`" 2>&1" `
    -UseNewEnvironment -Wait -PassThru -WindowStyle Hidden

Get-Content -LiteralPath $log | Select-String -Pattern 'error|BUILD_' | ForEach-Object { $_.Line }
if ($process.ExitCode -ne 0) { throw "构建失败，日志：$log" }
Write-Host "产物：$root\`$Build"
