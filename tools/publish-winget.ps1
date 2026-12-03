# 生成 winget 清单（需要先有安装器 exe）。
# 用法：pwsh -NoProfile -File tools\publish-winget.ps1 [-Version 1.9.8]
param(
    [string]$Version
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot

if (-not $Version) {
    $header = Get-Content (Join-Path $root 'ctapi\ctbuild.h') -Raw
    $match = [regex]::Match($header, '#define\s+CT_VERSION_STRING\s+"([^"]+)"')
    $Version = if ($match.Success) { $match.Groups[1].Value } else { '0.0.0' }
}

$installer = Join-Path $root "release\Curtain-Setup-$Version.exe"
if (-not (Test-Path $installer)) {
    Write-Host "缺少安装器：$installer"
    Write-Host "先跑 tools\build-installer.ps1（需要 Inno Setup 6），再生成 winget 清单。"
    return
}

$hash = (Get-FileHash $installer -Algorithm SHA256).Hash
$url = "https://github.com/Qinghuanyan/Curtain/releases/download/v$Version/Curtain-Setup-$Version.exe"

$outDir = Join-Path $root "tools\winget\manifests\q\Qinghuanyan\Curtain\$Version"
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.1.6.0.schema.json
PackageIdentifier: Qinghuanyan.Curtain
PackageVersion: $Version
DefaultLocale: zh-CN
ManifestType: version
ManifestVersion: 1.6.0
"@ | Set-Content (Join-Path $outDir 'Qinghuanyan.Curtain.yaml') -Encoding UTF8

@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.1.6.0.schema.json
PackageIdentifier: Qinghuanyan.Curtain
PackageVersion: $Version
InstallerType: inno
Scope: machine
InstallModes:
  - interactive
  - silent
  - silentWithProgress
UpgradeBehavior: install
Installers:
  - Architecture: x64
    InstallerUrl: $url
    InstallerSha256: $hash
    InstallerSwitches:
      Silent: /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
      SilentWithProgress: /SILENT /SUPPRESSMSGBOXES /NORESTART
ManifestType: installer
ManifestVersion: 1.6.0
"@ | Set-Content (Join-Path $outDir 'Qinghuanyan.Curtain.installer.yaml') -Encoding UTF8

@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.1.6.0.schema.json
PackageIdentifier: Qinghuanyan.Curtain
PackageVersion: $Version
PackageLocale: zh-CN
Publisher: Qinghuanyan
PackageName: Curtain
License: MIT
ShortDescription: 窗口与进程呈现管理（隐藏进程 / 任务栏移除 / 采集排除）
PackageUrl: https://github.com/Qinghuanyan/Curtain
ManifestType: defaultLocale
ManifestVersion: 1.6.0
"@ | Set-Content (Join-Path $outDir 'Qinghuanyan.Curtain.locale.zh-CN.yaml') -Encoding UTF8

"winget 清单：$outDir"
"安装器 SHA256：$hash"
