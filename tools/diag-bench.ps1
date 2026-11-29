# 诊断：分别关闭配置线程 / hook 安装，测目录枚举开销。用完自动还原 Rootkit.c。
$ErrorActionPreference = 'Stop'
$root = 'D:\Github\Curtain'
$exe = Join-Path $root 'CurtainConsole\bin\Release\net8.0-windows\CurtainConsole.exe'
$payload = Join-Path $root 'CurtainConsole\bin\Release\net8.0-windows\payload'
$bat = Join-Path $env:TEMP 'rebuild-core-x64.bat'

$batBody = @'
@echo off
set https_proxy=
set http_proxy=
set no_proxy=
set "PATH=C:\Windows\system32;C:\Windows;C:\Windows\System32\Wbem"
call "D:\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul 2>&1
cd /d D:\Github\Curtain
set MSB="D:\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
set OPTS=-p:Configuration=Release -p:SolutionDir=D:\Github\Curtain\ -p:TrackFileAccess=false -v:q -nologo
%MSB% ctcore-x64\ctcore-x64.vcxproj -p:Platform=x64 -t:Rebuild %OPTS% > nul 2>&1 || goto fail
echo REBUILD_OK
exit /b 0
:fail
echo REBUILD_FAIL %ERRORLEVEL%
exit /b 1
'@
Set-Content -Path $bat -Value $batBody -Encoding ASCII

function Rebuild-Core {
    $out = (cmd.exe /c "`"$bat`"" 2>&1) -join "`n"
    if ($out -notmatch 'REBUILD_OK') { throw "rebuild failed: $out" }
    Copy-Item (Join-Path $root '$Build\ctcore-x64.dll') $payload -Force
}

function Bench {
    param([string]$Label)
    Remove-Item (Join-Path $env:TEMP 'curtain-cli.log') -ErrorAction SilentlyContinue
    Start-Process -FilePath $exe -ArgumentList '--bench', '--mask=1', '--dir=C:\Windows\System32' -Wait | Out-Null
    $line = Get-Content (Join-Path $env:TEMP 'curtain-cli.log') -ErrorAction SilentlyContinue
    "[$Label] $line"
}

$variants = @(
    @{ Name = 'A-full';        Config = $true;  Hooks = $true  },
    @{ Name = 'B-no-config';   Config = $false; Hooks = $true  },
    @{ Name = 'C-no-hooks';    Config = $true;  Hooks = $false },
    @{ Name = 'D-header-only'; Config = $false; Hooks = $false }
)

$orig = Get-Content (Join-Path $root 'ctcore\Rootkit.c') -Raw

foreach ($v in $variants) {
    $src = $orig
    $src = $src -replace '(?m)^\t\tInitializeConfig\(\);', $(if ($v.Config) { "`t`tInitializeConfig();" } else { "`t`t/* diag: config off */" })
    $src = $src -replace '(?m)^\t\tInitializeHooks\(featureMask\);', $(if ($v.Hooks) { "`t`tInitializeHooks(featureMask);" } else { "`t`t/* diag: hooks off */" })
    Set-Content (Join-Path $root 'ctcore\Rootkit.c') -Value $src -Encoding ascii
    Rebuild-Core
    Bench $v.Name
}

Set-Content (Join-Path $root 'ctcore\Rootkit.c') -Value $orig -Encoding ascii
Rebuild-Core
'restored'
