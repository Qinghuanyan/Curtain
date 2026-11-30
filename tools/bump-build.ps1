# 递增载荷构建号并刷新构建时间，同时重新生成 CurtainConsole\BuildInfo.g.cs。
# 每次重建 ctcore 前调用：构建号变了，已注入的旧副本会被注入器识别为"旧版"并自动重注。
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$header = Join-Path $root 'ctapi\ctbuild.h'
$text = Get-Content -LiteralPath $header -Raw -Encoding UTF8

$match = [regex]::Match($text, '#define\s+CT_BUILD_NUMBER\s+(\d+)')
if (-not $match.Success) { throw "ctbuild.h 缺少 CT_BUILD_NUMBER" }

$current = [int]$match.Groups[1].Value
$next = $current + 1
if ($next -gt 65000) { $next = 1000 }

$stamp = Get-Date -Format 'yyyy-MM-dd HH:mm'

$text = [regex]::Replace($text, '#define\s+CT_BUILD_NUMBER\s+\d+', "#define CT_BUILD_NUMBER $next")
$text = [regex]::Replace($text, '#define\s+CT_BUILD_TIME\s+"[^"]*"', "#define CT_BUILD_TIME `"$stamp`"")
Set-Content -LiteralPath $header -Value $text -Encoding UTF8 -NoNewline

& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'gen-build-info.ps1') | Out-Null
Write-Host "build $current -> $next ($stamp)"
