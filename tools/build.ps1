param([switch]$IncludeLegacy)

# Curtain build script.
# Usage: powershell -NoProfile -File tools/build.ps1 [-IncludeLegacy]
#        (works on Windows PowerShell 5.1 and pwsh 7)
#
# Default targets are what the shipping product needs: payload DLLs + Stager + console.
# -IncludeLegacy also builds the upstream service/install/uninstall projects; they are not used by
# the current on-demand injection form, but they are kept compiling (see REQ-051),
# so the switch stays available for upstream compatibility work.
#
# Notes:
#  - Case-duplicate proxy variables (https_proxy / HTTPS_PROXY) make MSBuild ToolTask throw MSB6001
#    while copying the environment; the generated .bat clears them first.
#  - Incremental compile is unreliable here (TrackFileAccess=false), so the C++ projects Rebuild.
#  - The build number is bumped once, before any compile: payload identity changes, so copies already
#    injected into running processes are detected as stale and re-injected.
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$msbuild = 'D:\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\MSBuild.exe'
$vcvars = 'D:\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat'
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
$psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

foreach ($dep in @($msbuild, $vcvars, $dotnet, $psExe)) {
    if (-not (Test-Path -LiteralPath $dep)) { throw ('Missing build dependency: ' + $dep) }
}

$opts = '-p:Configuration=Release -p:SolutionDir={0}\ -p:TrackFileAccess=false -v:m -nologo' -f $root

$bat = New-Object System.Collections.Generic.List[string]
$bat.Add('@echo off')
$bat.Add('rem Clear case-duplicate proxy variables before MSBuild reads the environment.')
$bat.Add('set https_proxy=')
$bat.Add('set http_proxy=')
$bat.Add('set no_proxy=')
$bat.Add('set HTTPS_PROXY=')
$bat.Add('set HTTP_PROXY=')
$bat.Add('set NO_PROXY=')
$bat.Add(('"{0}" -NoProfile -ExecutionPolicy Bypass -File "{1}\tools\bump-build.ps1" || goto fail' -f $psExe, $root))
$bat.Add('set "PATH=C:\Windows\system32;C:\Windows;C:\Windows\System32\Wbem"')
$bat.Add(('call "{0}" >nul 2>&1' -f $vcvars))
$bat.Add('rem vcvars exports Platform=x64; clear it so dotnet builds stay in bin\\Release (package.ps1 expects that).')
$bat.Add('set Platform=')
$bat.Add('set PlatformName=')
$bat.Add(('cd /d "{0}"' -f $root))
$bat.Add(('set MSB="{0}"' -f $msbuild))
$bat.Add(('set OPTS={0}' -f $opts))
$bat.Add('%MSB% ctcore-x64\ctcore-x64.vcxproj -p:Platform=x64 -t:Rebuild %OPTS% || goto fail')
$bat.Add('%MSB% ctcore-x86\ctcore-x86.vcxproj -p:Platform=Win32 -t:Rebuild %OPTS% || goto fail')
$bat.Add(('"{0}" build Stager\Stager.csproj -c Release -p:SolutionDir={1}\ -nologo || goto fail' -f $dotnet, $root))
$bat.Add(('"{0}" build CurtainConsole\CurtainConsole.csproj -c Release -nologo || goto fail' -f $dotnet))
if ($IncludeLegacy) {
    $bat.Add('rem Legacy upstream chain: not used by the on-demand form, and its ctapi calls have drifted.')
    $bat.Add('%MSB% Service64\Service64.vcxproj -p:Platform=x64 %OPTS% || goto fail')
    $bat.Add('%MSB% Service32\Service32.vcxproj -p:Platform=Win32 %OPTS% || goto fail')
    $bat.Add('%MSB% Install\Install.vcxproj -p:Platform=Win32 %OPTS% || goto fail')
    $bat.Add('rem Uninstall embeds Uninstall64.exe, so build the 64-bit one first.')
    $bat.Add('%MSB% Uninstall64\Uninstall64.vcxproj -p:Platform=x64 %OPTS% || goto fail')
    $bat.Add('%MSB% Uninstall\Uninstall.vcxproj -p:Platform=Win32 %OPTS% || goto fail')
}
$bat.Add('echo BUILD_OK')
$bat.Add('exit /b 0')
$bat.Add(':fail')
$bat.Add('echo BUILD_FAIL level=%ERRORLEVEL%')
$bat.Add('exit /b 1')

$batPath = Join-Path $env:TEMP 'curtain-build.bat'
Set-Content -LiteralPath $batPath -Value ([string]::Join("`r`n", $bat)) -Encoding ASCII

$log = Join-Path $env:TEMP 'curtain-build.log'
Write-Host 'Building: bump build number -> payload DLLs -> Stager -> console ...'
$output = & $env:ComSpec /d /c ('"' + $batPath + '"') 2>&1
$code = $LASTEXITCODE
$output | Set-Content -LiteralPath $log -Encoding UTF8
$output | Select-String -Pattern 'error|BUILD_|CORE_| -> ' | ForEach-Object { $_.Line }

if ($code -ne 0) { throw ('Build failed (exit ' + $code + '). Log: ' + $log) }
Write-Host ('Output: ' + $root + '\$Build')