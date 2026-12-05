# 用 Inno Setup 6 把 release\Curtain-Setup 打成安装器。
# 没装 Inno Setup 时只提示，不报错——仍然可以用同目录的 Setup.cmd。
# 用法：pwsh -NoProfile -File tools\build-installer.ps1 [-Version 1.9.8]
param(
    [string]$Version
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'release\Curtain-Setup'
$script = Join-Path $root 'tools\installer\curtain.iss'

if (-not $Version) {
    $header = Get-Content (Join-Path $root 'ctapi\ctbuild.h') -Raw
    $match = [regex]::Match($header, '#define\s+CT_VERSION_STRING\s+"([^"]+)"')
    $Version = if ($match.Success) { $match.Groups[1].Value } else { '0.0.0' }
}

if (-not (Test-Path $source)) { throw "缺少安装目录：$source（先跑 tools\package.ps1）" }

$candidates = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    # 本机已有的 Inno Setup 7 缓存（DBVideo 打包用同一个，复用即可，不必另装）
    "D:\AIGC\DBVideo\packaging\.cache\innosetup\ISCC.exe"
)
$iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    Write-Host "未安装 Inno Setup 6，跳过安装器生成；Setup.cmd 仍可用。"
    Write-Host "安装后可获得带卸载注册项的 Curtain-Setup-<version>.exe。"
    return
}

& $iscc "/DAppVersion=$Version" "/DAppSource=$source" "/O$root\release" $script
if ($LASTEXITCODE -ne 0) { throw "ISCC 失败（exit $LASTEXITCODE）" }

$installer = Join-Path $root "release\Curtain-Setup-$Version.exe"
if (Test-Path $installer) {
    "安装器：$installer（$([math]::Round((Get-Item $installer).Length / 1MB, 1)) MB）"
}
