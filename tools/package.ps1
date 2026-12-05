# 打包：便携版 + 安装包（都不依赖常驻服务；注入由控制台按需完成）
# 用法：tools/package.ps1 [-Dist <目录名>]   默认 release；控制台正从 release 运行时用另一个名字出包。
param([string]$Dist = 'release')
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root $Dist
$coreX64 = Join-Path $root '$Build\ctcore-x64.dll'
$coreX86 = Join-Path $root '$Build\ctcore-x86.dll'

$headerText = Get-Content (Join-Path $root 'ctapi\ctbuild.h') -Raw
$version = [regex]::Match($headerText, '#define\s+CT_VERSION_STRING\s+"([^"]+)"').Groups[1].Value

# 控制台不在这里检查：下面的 dotnet publish 会现场编译，bin 目录可能因 Platform 变量落在别的路径。
foreach ($p in @($coreX64, $coreX86)) {
    if (-not (Test-Path $p)) { throw "缺少构建产物：$p（先跑 tools/build.ps1）" }
}
$payloadInfo = (Get-ChildItem $coreX64, $coreX86 | ForEach-Object { $_.Name + '@' + $_.LastWriteTime.ToString('MM-dd HH:mm') }) -join ', '
Write-Host ('payload: ' + $payloadInfo)

# 清空输出目录：先把每个子项改名（改名失败=有文件被占用，直接报错，绝不删一半），
# 再统一删除改名后的副本。只动子项不动目录本身——目录自身可能被资源管理器当工作目录占着。
if (Test-Path $dist) {
    $stamp = Get-Date -Format 'yyyyMMddHHmmss'
    $kids = @(Get-ChildItem -LiteralPath $dist -Force)
    foreach ($k in $kids) {
        try {
            Rename-Item -LiteralPath $k.FullName -NewName ($k.Name + '.stale-' + $stamp) -ErrorAction Stop
        }
        catch {
            throw "无法清空 $dist：$($k.Name) 被占用（CurtainConsole 可能正从该目录运行）。请先从托盘「退出」控制台，再重跑打包。"
        }
    }
    foreach ($k in $kids) {
        Remove-Item -LiteralPath (Join-Path $dist ($k.Name + '.stale-' + $stamp)) -Recurse -Force -ErrorAction SilentlyContinue
    }
}
New-Item -ItemType Directory -Path $dist -Force | Out-Null

$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
$publishDir = Join-Path $dist '_app'
# 本机增量判断会被“保留 mtime 的写入”骗过（2026-12-05 曾把 08:44 的旧二进制打进包）。
# 打包前把前端与 C# 源的时间戳刷到当前，强制重新编译——只动时间戳，不动内容。
Get-ChildItem (Join-Path $root 'CurtainConsole') -Recurse -Include *.cs,*.xaml,*.html,*.css,*.js -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
    ForEach-Object { try { $_.LastWriteTime = Get-Date } catch { } }

Write-Host '发布 self-contained 版本（目标机无需 .NET 运行时）...'
& $dotnet publish (Join-Path $root 'CurtainConsole\CurtainConsole.csproj') -c Release -r win-x64 --self-contained true -o $publishDir -nologo | Out-Null
if (-not (Test-Path (Join-Path $publishDir 'CurtainConsole.exe'))) { throw 'self-contained 发布失败' }

$readme = @'
Curtain（幕）— 窗口与进程呈现管理
================================

它做三件事，互不影响：
  1) 隐藏进程：让选中的进程从任务管理器、Alt-Tab、其它程序的查询结果里消失。
  2) 任务栏：把窗口从任务栏与 Alt-Tab 移除（窗口仍可用，可逆）。
  3) 窗口防截屏：让选中的窗口不出现在屏幕共享与录屏里（本机仍可见可操作）。

一、便携版（推荐先用这个）
--------------------------
1. 解压到任意目录（不要在压缩包里直接运行）。
2. 双击 CurtainConsole.exe。它自己会请求管理员权限，然后修好配置键权限并打开控制台。
   —— 不会自动注入任何进程：不选就不碰。
3. 进程页：一行一个应用（同名多进程合并，展开可单独处理某个实例），每行三个开关：
   - 隐藏进程：写 pid，只藏这一个实例；勾选时连带注入 observer（explorer / 任务管理器）。
   - 任务栏：翻转 WS_EX_TOOLWINDOW，关闭后自动还原。
   - 防截屏：写 capture / nocapture 覆盖，SetWindowDisplayAffinity(17)。
   改完 3 秒内生效；每个目标只装它需要的那几组 hook。
4. 全局热键 Ctrl+Alt+H：全部隐藏 / 全部恢复（可关）。只作用于带窗口的应用，
   并跳过外壳与系统宿主进程（explorer / 开始菜单 / 输入法 / 终端宿主等）。
5. 行上的「隐藏进程」按应用生效（写 process_names，重启后仍在）；展开后对单个实例操作才按 PID。
6. 「拾取窗口」：控制台先藏 2.5 秒，把鼠标移到目标窗口上就定位到那一行。
7. 关掉窗口默认缩到托盘；托盘右键有全部隐藏 / 全部恢复 / 紧急复原 / 退出。
8. 觉得机器变卡或误操作：设置页「完全还原」清规则、卸载全部注入，并把任务栏样式与采集排除一起还原，不用重启。
9. 「暂停」保留规则但不生效；「场景」把整组规则存成快照，一键切换。

二、安装包
----------
运行 Setup.cmd → 安装到 %ProgramFiles%\Curtain，并在桌面创建快捷方式。
卸载：运行安装目录里的 Uninstall.cmd，然后重启（内存注入重启即消失）。

三、恢复
--------
- 「脱离注入」：把 DLL 从所有进程卸掉，规则保留。
- 「清空规则」：需要连点两次确认；清空全部显式规则，已注入的 DLL 不受影响。
- 彻底复原：清空规则 → 脱离注入 → 重启。
- 日志：%TEMP%\curtain\YYYYMMDD.log，设置页可一键导出到桌面。

四、边界（务必知道）
--------------------
这是 ring 3 工具，以下一律看得到真实状态：
内核回调、ETW、系统日志 7045、NtGetNextProcess、句柄表、GetWindowDisplayAffinity、
PrintWindow 绕过、采集卡与手机拍屏。
受保护进程（PPL）与部分反注入程序无法注入，界面会显示「无权注入 / 受保护」。

五、系统要求
------------
Windows 10 2004+ / Windows 11。本包为 self-contained，目标机无需安装 .NET 运行时。
管理员权限用于注入其它用户/提权进程。

仅用于自有环境与授权测试。
'@

function New-Portable([string]$target) {
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    Copy-Item "$publishDir\*" $target -Recurse -Force

    $payload = Join-Path $target 'payload'
    New-Item -ItemType Directory -Path $payload -Force | Out-Null
    Copy-Item $coreX64 $payload -Force
    Copy-Item $coreX86 $payload -Force

    Set-Content -Path (Join-Path $target 'README.txt') -Value $readme -Encoding UTF8

}

$portable = Join-Path $dist 'Curtain-Portable'
New-Portable $portable

# 安装包：把便携内容装到 Program Files
$setupDir = Join-Path $dist 'Curtain-Setup'
New-Item -ItemType Directory -Path $setupDir -Force | Out-Null
Copy-Item (Join-Path $portable '*') $setupDir -Recurse -Force

$setup = @'
@echo off
setlocal
rem 需要管理员：要写 Program Files 与卸载注册项。
net session >nul 2>&1
if %errorlevel% neq 0 (
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)

set "SRC=%~dp0"
set "DST=%ProgramFiles%\Curtain"
echo Installing to %DST%
if not exist "%DST%" mkdir "%DST%"
xcopy /E /I /Y /Q "%SRC%*" "%DST%" >nul

powershell -NoProfile -Command "$s=(New-Object -ComObject WScript.Shell); $l=$s.CreateShortcut([Environment]::GetFolderPath('Desktop')+'\Curtain.lnk'); $l.TargetPath='%DST%\CurtainConsole.exe'; $l.WorkingDirectory='%DST%'; $l.Save()"

rem 注册到"应用和功能"，卸载入口统一指向 Uninstall.cmd。
reg add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Curtain" /v DisplayName /t REG_SZ /d "Curtain" /f >nul
reg add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Curtain" /v DisplayVersion /t REG_SZ /d "%VERSION%" /f >nul
reg add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Curtain" /v Publisher /t REG_SZ /d "Qinghuanyan" /f >nul
reg add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Curtain" /v InstallLocation /t REG_SZ /d "%DST%" /f >nul
reg add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Curtain" /v DisplayIcon /t REG_SZ /d "%DST%\CurtainConsole.exe" /f >nul
reg add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Curtain" /v UninstallString /t REG_SZ /d "\"%DST%\Uninstall.cmd\"" /f >nul
reg add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Curtain" /v NoModify /t REG_DWORD /d 1 /f >nul
reg add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Curtain" /v NoRepair /t REG_DWORD /d 1 /f >nul

echo Done. Installed to %DST%，并已注册到"应用和功能"。
pause
'@
Set-Content -Path (Join-Path $setupDir 'Setup.cmd') -Value ($setup -replace '%VERSION%', $version) -Encoding Default

$uninstall = @'
@echo off
setlocal
rem 需要管理员：要删 HKLM 配置键与 Program Files 目录。
net session >nul 2>&1
if %errorlevel% neq 0 (
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)

rem 1) 结束正在运行的控制台（否则安装目录删不掉）。
taskkill /IM CurtainConsole.exe /F >nul 2>&1
timeout /t 1 /nobreak >nul

rem 2) 先完全还原：清规则、卸注入，并把任务栏样式与采集排除复位。
if exist "%~dp0CurtainConsole.exe" "%~dp0CurtainConsole.exe" --full-restore >nul 2>&1

rem 3) 删除配置键、场景、日志、快捷方式、安装目录。
reg delete "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Curtain" /f >nul 2>&1
reg delete "HKLM\SOFTWARE\$7cconfig" /f >nul 2>&1
rd /s /q "%ProgramData%\Curtain" >nul 2>&1
rd /s /q "%TEMP%\curtain" >nul 2>&1
del "%USERPROFILE%\Desktop\Curtain.lnk" >nul 2>&1
rd /s /q "%ProgramFiles%\Curtain" >nul 2>&1

echo Uninstalled. Curtain 的规则、场景、日志与注入均已清理。
pause
'@
Set-Content -Path (Join-Path $setupDir 'Uninstall.cmd') -Value $uninstall -Encoding Default

# 打 zip
$zips = @()
foreach ($item in @('Curtain-Portable', 'Curtain-Setup')) {
    $src = Join-Path $dist $item
    $zip = Join-Path $dist "$item.zip"
    Compress-Archive -Path (Join-Path $src '*') -DestinationPath $zip -Force
    $zips += $zip
}

# 校验和
$lines = foreach ($z in $zips) {
    $h = (Get-FileHash $z -Algorithm SHA256).Hash
    '{0}  {1}' -f $h, (Split-Path $z -Leaf)
}
Set-Content -Path (Join-Path $dist 'SHA256SUMS.txt') -Value $lines -Encoding ASCII

$lines
Get-ChildItem $dist | Select-Object Name, Length | Format-Table -AutoSize
