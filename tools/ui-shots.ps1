# 控制台 UI 三档截图（1440 / 1024 / 390）。
# 契约：shots\shot-<宽>.png，图宽 = 内容宽 + 40（T10 依赖这个数字）。
# 前端拆成 index.html + app.css + app.js 且带 CSP 'self'，file:// 是不透明源会被 CSP 拦，
# 所以改成 http：由 tools/ui-audit.mjs 起本地服务 + iframe 固定内宽，再用 Edge headless 截图。
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$shots = Join-Path $root 'shots'
if (-not (Get-Command node -ErrorAction SilentlyContinue)) { throw "需要 node（tools/ui-audit.mjs）" }

# 先删旧图：截图工具一旦坏掉，T10 不许拿旧文件冒充通过。
New-Item -ItemType Directory -Force -Path $shots | Out-Null
Remove-Item (Join-Path $shots 'shot-*.png') -Force -ErrorAction SilentlyContinue

Push-Location $root
try {
    node tools\ui-audit.mjs --frames
} finally {
    Pop-Location
}

Get-ChildItem $shots -Filter 'shot-*.png' | ForEach-Object { "$($_.Name) -> $($_.Length) bytes" }
