# 改名门禁：源码与二进制两路检查旧标识。
# 令牌按片段拼装，避免本脚本自身触发命中。
#
# 范围：产品代码（.c/.h/.cs/工程文件/脚本）与产物二进制。
# 文档（.md）不在门禁范围内：PROVENANCE/Project/Progress/CHANGELOG 需要如实记录上游来源与
# 历史对话，把这些字眼也判红只会逼着文档说假话。
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
if (-not $root) { $root = (Get-Location).Path }

$tokens = @(
	('r' + '77'),
	('R' + '77'),
	('$' + '77'),
	('win' + 'hider'),
	('Win' + 'hider'),
	('byte' + 'code77'),
	('Bit' + 'mutex'),
	('big' + 'wiz')
)

$textExtensions = @('.c', '.h', '.cs', '.csproj', '.vcxproj', '.vcxitems', '.filters',
	'.slnx', '.sln', '.rc', '.asm', '.inc', '.resx', '.manifest', '.ps1',
	'.cmd', '.json', '.txt', '.yml', '.yaml', '.iss')

$skipDirs = @('.git', 'SlnBin', 'bin', 'obj', '$Build')

$hits = New-Object System.Collections.Generic.List[string]

# ---- 1. 源码 ----
Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object {
	$relative = $_.FullName.Substring($root.Length).TrimStart('\', '/')
	$parts = $relative -split '[\\/]'
	($parts | Where-Object { $skipDirs -contains $_ }).Count -eq 0 -and
	($textExtensions -contains $_.Extension.ToLower()) -and
	$_.FullName -ne $PSCommandPath -and
	$_.Name -ne 'PROVENANCE.md'
} | ForEach-Object {
	$line = 0
	foreach ($text in (Get-Content -LiteralPath $_.FullName -Encoding UTF8)) {
		$line++
		foreach ($token in $tokens) {
			if ($text.IndexOf($token, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
				$hits.Add(('{0}:{1}: {2}' -f $_.FullName.Substring($root.Length), $line, $text.Trim()))
				break
			}
		}
	}
}

# ---- 2. 二进制 ----
$binaries = @()
foreach ($dir in @('$Build', 'Stager\Resources')) {
	$path = Join-Path $root $dir
	if (Test-Path -LiteralPath $path) {
		$binaries += Get-ChildItem -LiteralPath $path -File -Include *.dll, *.exe -Recurse -ErrorAction SilentlyContinue
	}
}

foreach ($file in $binaries) {
	$bytes = [System.IO.File]::ReadAllBytes($file.FullName)
	foreach ($token in $tokens) {
		foreach ($encoding in @([System.Text.Encoding]::ASCII, [System.Text.Encoding]::Unicode)) {
			$needle = $encoding.GetBytes($token)
			$found = $false
			for ($i = 0; $i -le $bytes.Length - $needle.Length; $i++) {
				$match = $true
				for ($j = 0; $j -lt $needle.Length; $j++) {
					if ($bytes[$i + $j] -ne $needle[$j]) { $match = $false; break }
				}
				if ($match) { $found = $true; break }
			}
			if ($found) { $hits.Add(('{0}: 二进制命中 {1}' -f $file.Name, $token)); break }
		}
	}
}

if ($hits.Count -gt 0) {
	Write-Host "GATE: FAIL ($($hits.Count) 处命中)" -ForegroundColor Red
	$hits | ForEach-Object { Write-Host "  $_" }
	exit 1
}

Write-Host "GATE: PASS (源码 0 命中，二进制 $(@($binaries).Count) 个已检查)" -ForegroundColor Green
exit 0
