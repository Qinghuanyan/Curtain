$ErrorActionPreference = 'Stop'

$repo = 'Qinghuanyan/Curtain'
$tag = 'v1.9.0'

$cred = "protocol=https`nhost=github.com`n`n" | git credential fill
$token = ($cred | Where-Object { $_ -like 'password=*' }) -replace '^password=', ''
if (-not $token) { throw 'GitHub 凭据不可用' }

$headers = @{
    Authorization          = "Bearer $token"
    Accept                 = 'application/vnd.github+json'
    'User-Agent'           = 'curtain-release'
    'X-GitHub-Api-Version' = '2022-11-28'
}

$notes = @'
Windows 用户态（ring 3）窗口与对象呈现管理工具：进程/对象枚举级隐藏、窗口采集排除、任务栏移除。按需注入、无常驻服务。

## 下载哪个
- `Curtain-Portable.zip` —— 解压双击 `CurtainConsole.exe`，会自己请求管理员权限。推荐先用这个。
- `Curtain-Setup.zip` —— 解压运行 `Setup.cmd`，安装到 `%ProgramFiles%\Curtain`。
- `SHA256SUMS.txt` —— 两个包的校验和。

## 用法（三步）
1. 打开控制台 → 进程页。
2. 每行三个开关：隐藏进程 / 任务栏 / 防截屏；点一下立即生效（注入在后台完成，行上会显示"处理中…"）。
3. 全局热键 `Ctrl+Alt+H`：全部隐藏 / 全部恢复（可在设置页关闭）。

## 本版要点
- 功能掩码按需装 hook 子集：只勾隐藏的进程只装进程隐藏那一组，不再给每个应用挂窗口 hook。
- 窗口 hook 的进程名改为缓存解析：100 次 `EnumWindows` 从 36–38ms 降到 3ms。
- 删除每 3 秒一次的诊断写盘；注入改后台流水线，点击回包 ~7ms；界面刷新 40–65ms → 12ms。
- PID 粒度隐藏、注入三态（成功 / 无权注入 / 受保护）与失败回滚、按应用聚合、日志落盘与导出。
- 390 宽无横向裁切；19 项回归脚本全通过。

## 校验
```
certutil -hashfile Curtain-Portable.zip SHA256
```
与 `SHA256SUMS.txt` 对照。

## 边界
ring 3 工具：内核回调、ETW、系统日志 7045、句柄表、`GetWindowDisplayAffinity`、`PrintWindow`、采集卡与手机拍屏都能看到真实状态。受保护进程（PPL）无法注入，界面会显示"无权注入 / 受保护"。仅用于自有环境与授权测试。

来源与许可证见仓库内 `PROVENANCE.md` / `LICENSE.md`。
'@

$body = @{
    tag_name         = $tag
    target_commitish = 'main'
    name             = 'Curtain 1.9.0（构建 1905）'
    body             = $notes
    draft            = $false
    prerelease       = $false
} | ConvertTo-Json -Depth 4

$release = Invoke-RestMethod -Method Post -Uri "https://api.github.com/repos/$repo/releases" -Headers $headers -Body $body -ContentType 'application/json'
"release: $($release.html_url)"

$uploadBase = ($release.upload_url -replace '\{.*\}', '')

foreach ($file in @('release\Curtain-Portable.zip', 'release\Curtain-Setup.zip', 'release\SHA256SUMS.txt')) {
    $path = (Resolve-Path $file).Path
    $name = [IO.Path]::GetFileName($path)
    $uri = "$uploadBase?name=$([uri]::EscapeDataString($name))"
    $bytes = [IO.File]::ReadAllBytes($path)
    $asset = Invoke-RestMethod -Method Post -Uri $uri -Headers $headers -Body $bytes -ContentType 'application/octet-stream' -TimeoutSec 900
    "asset: {0} {1:N0} B" -f $asset.name, $asset.size
}

"done"
