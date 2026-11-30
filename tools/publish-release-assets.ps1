param(
    [string]$Tag = 'v1.9.1'
)

$ErrorActionPreference = 'Stop'

$repo = 'Qinghuanyan/Curtain'
$tag = $Tag

$cred = "protocol=https`nhost=github.com`n`n" | git credential fill
$token = ($cred | Where-Object { $_ -like 'password=*' }) -replace '^password=', ''
if (-not $token) { throw 'GitHub 凭据不可用' }

$headers = @{
    Authorization          = "Bearer $token"
    Accept                 = 'application/vnd.github+json'
    'User-Agent'           = 'curtain-release'
    'X-GitHub-Api-Version' = '2022-11-28'
}

function Invoke-WithRetry([scriptblock]$Action, [string]$What) {
    for ($i = 1; $i -le 4; $i++) {
        try { return & $Action } catch {
            "retry $i/$4 ${What}: $($_.Exception.Message)" | Write-Host
            Start-Sleep -Seconds (2 * $i)
        }
    }
    throw "$What 失败"
}

$release = Invoke-WithRetry { Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/tags/$tag" -Headers $headers -TimeoutSec 60 } '获取 release'
"release id=$($release.id) url=$($release.html_url) assets=$($release.assets.Count)"

$uploadBase = "https://uploads.github.com/repos/$repo/releases/$($release.id)/assets"
$existing = @{}
foreach ($a in $release.assets) { $existing[$a.name] = $a }

foreach ($file in @('release\Curtain-Portable.zip', 'release\Curtain-Setup.zip', 'release\SHA256SUMS.txt')) {
    $path = (Resolve-Path $file).Path
    $name = [IO.Path]::GetFileName($path)

    if ($existing.ContainsKey($name)) {
        "skip (exists): $name $($existing[$name].size) B"
        continue
    }

    $bytes = [IO.File]::ReadAllBytes($path)
    $uri = "$uploadBase" + '?name=' + [uri]::EscapeDataString($name)
    $asset = Invoke-WithRetry { Invoke-RestMethod -Method Post -Uri $uri -Headers $headers -Body $bytes -ContentType 'application/octet-stream' -TimeoutSec 1800 } "上传 $name"
    "asset: {0} {1:N0} B" -f $asset.name, $asset.size
}

$final = Invoke-WithRetry { Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/tags/$tag" -Headers $headers -TimeoutSec 60 } '复查 release'
"--- 最终附件："
foreach ($a in $final.assets) { "  {0,-24} {1,12:N0} B  {2}" -f $a.name, $a.size, $a.browser_download_url }
