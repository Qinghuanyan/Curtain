# 把本地这份代码刷新成最新可运行版本（不发布、不推远端）。
# 用法：
#   pwsh -NoProfile -File tools\update-local.ps1            # 用当前构建号重编 + 重打包
#   pwsh -NoProfile -File tools\update-local.ps1 -Bump      # 先递增构建号，再重编 + 重打包
param(
    [switch]$Bump
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
$build = Join-Path $root '$Build'
$payload = Join-Path $root 'CurtainConsole\bin\Release\net8.0-windows\payload'

if (-not (Test-Path $dotnet)) { throw "找不到 dotnet：$dotnet" }

if ($Bump) {
    Push-Location $root
    try {
        cmd.exe /c 'tools\build-core.bat'
        if ($LASTEXITCODE -ne 0) { throw 'tools\build-core.bat 失败' }
    }
    finally {
        Pop-Location
    }
}

& $dotnet build (Join-Path $root 'CurtainConsole\CurtainConsole.csproj') -c Release -nologo -v:q
if ($LASTEXITCODE -ne 0) { throw '控制台构建失败' }

New-Item -ItemType Directory -Path $payload -Force | Out-Null
Copy-Item (Join-Path $build 'ctcore-x64.dll') $payload -Force
Copy-Item (Join-Path $build 'ctcore-x86.dll') $payload -Force

Push-Location $root
try {
    pwsh -NoProfile -File 'tools\package.ps1'
}
finally {
    Pop-Location
}

$exe = Join-Path $root 'release\Curtain-Portable\CurtainConsole.exe'
$state = Join-Path $env:TEMP 'curtain-state.json'
Start-Process -FilePath $exe -ArgumentList '--state' -Wait -WindowStyle Hidden | Out-Null
$info = (Get-Content $state -Raw | ConvertFrom-Json).result.version

"本地已更新：控制台构建 $($info.build) / 载荷构建 $($info.payloadBuild) / $($info.time)"
"便携版目录：$root\release\Curtain-Portable"