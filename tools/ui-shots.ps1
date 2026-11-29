# 用 Edge headless 把单文件 UI 渲染成 1440 / 1024 / 390 三档截图。
# 用 iframe 固定内宽：headless 的 --window-size 在本机受缩放影响，直接截不准视口宽度。
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$page = Join-Path $root 'CurtainConsole\bin\Release\net8.0-windows\wwwroot\index.html'
$edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
$shots = Join-Path $root 'shots'

if (-not (Test-Path $page)) { throw "找不到 UI：$page（先构建控制台）" }
if (-not (Test-Path $edge)) { throw "找不到 Edge：$edge" }
New-Item -ItemType Directory -Force -Path $shots | Out-Null

$uri = 'file:///' + ($page -replace '\\', '/')

foreach ($width in 1440, 1024, 390) {
    $height = if ($width -eq 390) { 844 } else { 900 }
    $wrapper = Join-Path $env:TEMP "ct-wrap-$width.html"
    $html = @"
<!DOCTYPE html><html><head><meta charset="utf-8"><style>
html,body{margin:0;background:#2a2d33}
iframe{display:block;width:${width}px;height:${height}px;border:0}
</style></head><body>
<iframe src="$uri"></iframe>
</body></html>
"@
    Set-Content -Path $wrapper -Value $html -Encoding UTF8

    $out = Join-Path $shots ("shot-$width.png")
    & $edge --headless=new --disable-gpu --hide-scrollbars --force-device-scale-factor=1 `
        --window-size="$($width + 40),$($height + 40)" --virtual-time-budget=5000 `
        --screenshot="$out" ('file:///' + ($wrapper -replace '\\', '/')) 2>$null | Out-Null

    if (-not (Test-Path $out)) { throw "截图失败：$width" }
    "shot-$width.png -> $((Get-Item $out).Length) bytes"
}
