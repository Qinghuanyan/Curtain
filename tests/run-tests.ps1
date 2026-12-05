# Curtain 回归脚本（安全版）
# 原则：只做单进程注入 + 自注入基准，禁止 --hide-all / --inject-all / --selftest 这类全机动作。
# 用法：
#   pwsh -NoProfile -File tests\run-tests.ps1              # 全量（含界面截图）
#   pwsh -NoProfile -File tests\run-tests.ps1 -SkipUi      # 跳过截图
# 结束时会 --detach-all 并清空本次写入的规则，把机器还原干净。

param(
    [switch]$SkipUi
)

$ErrorActionPreference = 'Continue'

# 中断也要收干净：任何异常退出前把测试用的记事本 / ping 杀掉，别在机器上越堆越多。
trap {
    Get-Process notepad -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Get-Process ping -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Write-Host "测试中断：$($_.Exception.Message)" -ForegroundColor Red
    break
}

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'CurtainConsole\bin\Release\net8.0-windows\CurtainConsole.exe'
$payloadDir = Join-Path $root 'CurtainConsole\bin\Release\net8.0-windows\payload'
$coreX64 = Join-Path $root '$Build\ctcore-x64.dll'
$cfg = 'HKLM:\SOFTWARE\$7cconfig'
$cliLog = Join-Path $env:TEMP 'curtain-cli.log'
$execOut = Join-Path $env:TEMP 'curtain-exec.json'

$script:failures = 0
$script:results = @()

function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)

    $verdict = if ($Ok) { 'PASS' } else { 'FAIL' }
    if (-not $Ok) { $script:failures++ }
    $script:results += [pscustomobject]@{ Test = $Name; Verdict = $verdict; Detail = $Detail }
    '{0,-34} {1}  {2}' -f $Name, $verdict, $Detail
}

function Invoke-Curtain {
    param([string[]]$Arguments)

    Remove-Item $cliLog -ErrorAction SilentlyContinue
    Start-Process -FilePath $exe -ArgumentList $Arguments -Wait -WindowStyle Hidden | Out-Null
    return (Get-Content $cliLog -Raw -ErrorAction SilentlyContinue)
}

function Invoke-Bridge {
    param([string]$Json)
    Set-Content -Path $execOut -Value $Json -Encoding UTF8 -NoNewline
    Start-Process -FilePath $exe -ArgumentList "--exec-file=$execOut" -Wait -WindowStyle Hidden | Out-Null
    return (Get-Content (Join-Path $env:TEMP 'curtain-exec.json') -Raw | ConvertFrom-Json)
}

function Get-Header([int]$ProcessId) {
    $line = Invoke-Curtain @("--header=$ProcessId")
    if ($line -match 'header=0x6374 build=(\d+) mask=0x([0-9A-Fa-f]+)') {
        return [pscustomobject]@{ Present = $true; Build = [int]$Matches[1]; Mask = [Convert]::ToInt32($Matches[2], 16) }
    }
    return [pscustomobject]@{ Present = $false; Build = 0; Mask = 0 }
}

function Start-TestNotepad {
    $proc = Start-Process notepad -PassThru
    Start-Sleep -Milliseconds 1200

    # Windows 11 记事本会先起一个引导进程，真正的窗口可能在另一个 pid 上。
    $windowed = Get-Process notepad -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
    if ($windowed) { return $windowed }
    return $proc
}

function Stop-TestNotepads {
    Get-Process notepad -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

function Get-Affinity([int]$ProcessId) {
    $script:affinity = @()
    [CtTest.U]::EnumWindows({
            param($h, $l)
            if ([CtTest.U]::IsWindowVisible($h)) {
                $p = 0
                [void][CtTest.U]::GetWindowThreadProcessId($h, [ref]$p)
                if ($p -eq $ProcessId) {
                    $a = 0
                    [void][CtTest.U]::GetWindowDisplayAffinity($h, [ref]$a)
                    $script:affinity += [int]$a
                }
            }
            $true
        }, [IntPtr]::Zero) | Out-Null

    if ($script:affinity.Count -eq 0) { return 'no-window' }
    return (($script:affinity | Select-Object -Unique) -join '/')
}

function Get-FirstWindow([int]$processId) {
    $script:found = [IntPtr]::Zero
    [CtTest.U]::EnumWindows({
            param($h, $l)
            if ($script:found -ne [IntPtr]::Zero) { return $true }
            if ([CtTest.U]::IsWindowVisible($h)) {
                $p = 0
                [void][CtTest.U]::GetWindowThreadProcessId($h, [ref]$p)
                if ($p -eq $processId) { $script:found = $h }
            }
            $true
        }, [IntPtr]::Zero) | Out-Null
    return $script:found
}

function Get-HwndAffinity([IntPtr]$hwnd) {
    $a = 0
    if ($hwnd -eq [IntPtr]::Zero) { return -1 }
    if ([CtTest.U]::GetWindowDisplayAffinity($hwnd, [ref]$a)) { return [int]$a }
    return -1
}

function Set-Rule([string]$Name, [string]$Value) {
    $path = Join-Path $cfg $Name
    Remove-Item $path -Recurse -Force -ErrorAction SilentlyContinue
    if ($Value) {
        New-Item -Path $path -Force | Out-Null
        New-ItemProperty -Path $path -Name '1' -Value $Value -PropertyType String -Force | Out-Null
    }
}

function Write-PidRule([int]$ProcessId) {
    $path = Join-Path $cfg 'pid'
    if (-not (Test-Path $path)) { New-Item -Path $path -Force | Out-Null }
    New-ItemProperty -Path $path -Name ([string]$ProcessId) -Value $ProcessId -PropertyType DWord -Force | Out-Null
}

function Clear-PidRules {
    Remove-Item (Join-Path $cfg 'pid') -Recurse -Force -ErrorAction SilentlyContinue
}


# 测试会改写/清空配置键，开始前先把现有规则整体导出，结束时原样恢复（别把用户的规则测没了）。
$cfgSnapshot = Join-Path $env:TEMP 'curtain-config-snapshot.reg'
if (Test-Path 'HKLM:\SOFTWARE\$7cconfig') {
    & reg export 'HKLM\SOFTWARE\$7cconfig' $cfgSnapshot /y | Out-Null
}
if (-not (Test-Path $exe)) { throw "缺少控制台产物：$exe（先跑 tools\build-core.bat 与 dotnet build）" }

Add-Type -Namespace CtTest -Name U -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr p);
public delegate bool EnumWindowsProc(IntPtr h, IntPtr p);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
[DllImport("user32.dll")] public static extern bool GetWindowDisplayAffinity(IntPtr h, out uint a);
[DllImport("user32.dll")] public static extern IntPtr GetWindowLongPtrW(IntPtr h, int index);
'@

Remove-Item 'HKLM:\SOFTWARE\\window_rules' -Recurse -Force -ErrorAction SilentlyContinue

'=== T1 版本一致性 ==='
$headerText = Get-Content (Join-Path $root 'ctapi\ctbuild.h') -Raw
$headerBuild = [int]([regex]::Match($headerText, '#define\s+CT_BUILD_NUMBER\s+(\d+)')).Groups[1].Value
$buildInfoText = Get-Content (Join-Path $root 'CurtainConsole\BuildInfo.g.cs') -Raw
$consoleBuild = [int]([regex]::Match($buildInfoText, 'Number = (\d+)')).Groups[1].Value
Check 'ctbuild.h 与控制台构建号一致' ($headerBuild -eq $consoleBuild) "header=$headerBuild console=$consoleBuild"

'=== T2 UI 状态 JSON ==='
$stateJson = Invoke-Curtain @('--state')
$state = (Get-Content (Join-Path $env:TEMP 'curtain-state.json') -Raw | ConvertFrom-Json).result
Check '状态 JSON 可解析' ($null -ne $state) 'ok'
Check '载荷构建号来自 DLL' ($state.version.payloadBuild -eq $headerBuild) "payload=$($state.version.payloadBuild) header=$headerBuild"
# 版本串曾经一直停在 1.9.0，且 BuildInfo.g.cs 无 BOM 时中文会变乱码（· 构建 → 路 鏋勫缓）。
Check '版本串是 semver' ($state.version.version -match '^\d+\.\d+\.\d+$') "version=$($state.version.version)"
Check '版本行中文未乱码' (($state.version.display -notmatch '路|鏋') -and ($state.version.display -match '· 构建 ')) "display=$($state.version.display)"
Check '进程按应用聚合' ($state.apps.Count -gt 0 -and ($state.apps | Where-Object { $_.instances.Count -ge 1 }).Count -eq $state.apps.Count) "apps=$($state.apps.Count)"

'=== T3 改名门禁 ==='
$gate = & pwsh -NoProfile -File (Join-Path $root 'tools\rename-gate.ps1') 2>&1 | Out-String
Check '改名门禁 PASS' ($gate -match 'GATE:\s*PASS') (($gate -split "`n" | Select-Object -Last 1).Trim())

'=== T4 hook 子集性能（自注入基准） ==='
$benchNone = Invoke-Curtain @('--bench', '--mask=none', '--dir=C:\Windows\System32')
$benchHide = Invoke-Curtain @('--bench', '--mask=1', '--dir=C:\Windows\System32')
$benchObj = Invoke-Curtain @('--bench', '--mask=8', '--dir=C:\Windows\System32')

function Get-BenchValue([string]$Line, [string]$Key) {
    $m = [regex]::Match($Line, "$Key=(\d+)ms")
    if ($m.Success) { return [int]$m.Groups[1].Value }
    return -1
}

$noneAfter = Get-BenchValue $benchNone 'after'
$hideAfter = Get-BenchValue $benchHide 'after'
$objAfter = Get-BenchValue $benchObj 'after'
$hideTotal = ("$benchHide").Trim()
Check '只装隐藏 hook 时耗时接近基线' ($hideAfter -gt 0 -and $hideAfter -le [math]::Ceiling($noneAfter * 1.25)) $hideTotal
Check '文件类 hook 才有额外开销' ($objAfter -gt $hideAfter) "objects=${objAfter}ms hide=${hideAfter}ms"

'=== T5 PID 粒度隐藏 ==='
# 用两个没有窗口的控制台进程做判据：记事本在 Win11 会把新实例并成标签页，同一个 pid 测不出"只隐藏其一"。
Get-Process ping -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
$pingA = Start-Process ping -ArgumentList '-n', '120', '127.0.0.1' -PassThru -WindowStyle Hidden
$pingB = Start-Process ping -ArgumentList '-n', '120', '127.0.0.1' -PassThru -WindowStyle Hidden
Start-Sleep -Milliseconds 700
$pidA = $pingA.Id
$pidB = $pingB.Id

Write-PidRule $pidA
$probe = Invoke-Curtain @('--probe=ping')
$seen = if ($probe -match 'after=\[([^\]]*)\]') { $Matches[1] -split ',' } else { @() }
Check '只隐藏勾选的那个 PID' (($seen -notcontains "$pidA") -and ($seen -contains "$pidB")) $probe.Trim()

Clear-PidRules
$probe2 = Invoke-Curtain @('--probe=ping')
$seen2 = if ($probe2 -match 'after=\[([^\]]*)\]') { $Matches[1] -split ',' } else { @() }
Check '取消规则后恢复可见' ($seen2 -contains "$pidA") $probe2.Trim()
Get-Process ping -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

'=== T6 版本/掩码校验 ==='
Stop-TestNotepads
Start-Sleep -Milliseconds 300
$note = Start-TestNotepad
$pidA = $note.Id

$null = Invoke-Curtain @("--inject-pid=$pidA", '--mask=1')
$h1 = Get-Header $pidA
Check '注入记录掩码 0x1' ($h1.Present -and $h1.Mask -eq 1) "mask=$($h1.Mask) build=$($h1.Build)"
$null = Invoke-Curtain @("--inject-pid=$pidA", '--mask=3')
$h2 = Get-Header $pidA
Check '掩码变化时自动重注' ($h2.Present -and $h2.Mask -eq 3) "mask=$($h2.Mask)"

'=== T7 注入回滚 ==='
# winlogon 是受保护进程：一定能打开失败（无权注入），用来触发"任一失败就回滚"。
$winlogon = (Get-Process winlogon -ErrorAction SilentlyContinue | Select-Object -First 1).Id
$before = Get-Header $pidA
$rollback = Invoke-Bridge ('{"id":7,"cmd":"injectPids","args":{"pids":[' + $pidA + ',' + $winlogon + ']}}')
$after = Get-Header $pidA
$rolledBack = ($rollback.result.summary -match '回滚') -and ($after.Present -eq $false)
Check '一个失败则回滚已成功的部分' $rolledBack "summary=$($rollback.result.summary) before=$($before.Present) after=$($after.Present)"

'=== T8 窗口防截屏 ==='
Set-Rule 'nocapture' $null
$null = Invoke-Curtain @("--inject-pid=$pidA", '--mask=6')
Set-Rule 'capture' 'notepad.exe'
Start-Sleep -Seconds 6
$affOn = Get-Affinity $pidA
Set-Rule 'capture' $null
Set-Rule 'nocapture' 'notepad.exe'
Start-Sleep -Seconds 6
$affOff = Get-Affinity $pidA
Set-Rule 'nocapture' $null
Check 'capture 覆盖 → 亲和性 17' ($affOn -match '17') "affinity=$affOn"
Check 'nocapture 覆盖 → 亲和性 0' ($affOff -match '0') "affinity=$affOff"

'=== T11 注入进程不再写诊断日志 ==='
# ctconfig.c 里每 3 秒一次的文件写已经删掉：注入着的进程不应再让这个文件增长。
$configLog = Join-Path $env:TEMP 'curtain-config.log'
$sizeBefore = if (Test-Path $configLog) { (Get-Item $configLog).Length } else { -1 }
Start-Sleep -Seconds 5
$sizeAfter = if (Test-Path $configLog) { (Get-Item $configLog).Length } else { -1 }
Check '注入进程不再写诊断日志' ($sizeBefore -eq $sizeAfter) "before=$sizeBefore after=$sizeAfter"

'=== T12 按应用（进程名）规则 ==='
# 行级开关应当写 process_names（重启后仍生效），而不是只写 pid。
Stop-TestNotepads
Start-Sleep -Milliseconds 300
$note = Start-TestNotepad
$pidN = $note.Id

$appOn = Invoke-Bridge ('{"id":12,"cmd":"setHideApp","args":{"name":"notepad.exe","pids":[' + $pidN + '],"desired":true}}')
Start-Sleep -Seconds 2
$nameRules = @()
$nameKey = 'HKLM:\SOFTWARE\$7cconfig\process_names'
if (Test-Path $nameKey) {
    $nameRules = (Get-Item $nameKey).GetValueNames() | ForEach-Object { (Get-ItemProperty $nameKey).$_ }
}
$h3 = Get-Header $pidN
$probeApp = Invoke-Curtain @('--probe=notepad')
$appHidden = ($probeApp -match 'after=\[\]')
Check '按应用规则隐藏且目标不被注入' (($nameRules -contains 'notepad.exe') -and (-not $h3.Present) -and $appHidden) "rules=$($nameRules -join ',') header=$($h3.Present) probe=$($probeApp.Trim())"

$appOff = Invoke-Bridge ('{"id":13,"cmd":"setHideApp","args":{"name":"notepad.exe","pids":[' + $pidN + '],"desired":false}}')
Start-Sleep -Seconds 2
$nameRules2 = @()
if (Test-Path $nameKey) {
    $nameRules2 = (Get-Item $nameKey).GetValueNames() | ForEach-Object { (Get-ItemProperty $nameKey).$_ }
}
$h4 = Get-Header $pidN
Check '取消应用规则后恢复' ((@($nameRules2) -notcontains 'notepad.exe') -and ($h4.Present -eq $false)) "rules=$($nameRules2 -join ',') header=$($h4.Present)"

'=== T14 全局暂停与恢复 ==='
$null = Invoke-Bridge ('{"id":16,"cmd":"setHideApp","args":{"name":"notepad.exe","pids":[' + $pidN + '],"desired":true}}')
Start-Sleep -Seconds 3
$probeHidden = Invoke-Curtain @('--probe=notepad')
$hiddenNow = ($probeHidden -match 'after=\[\]')
Check '暂停前确实被隐藏' $hiddenNow $probeHidden.Trim()

$null = Invoke-Bridge '{"id":17,"cmd":"setPaused","args":{"enabled":true}}'
Start-Sleep -Seconds 5
$probePaused = Invoke-Curtain @('--probe=notepad')
$visibleWhenPaused = ($probePaused -match "after=\[([^\]]*)\]") -and (($Matches[1] -split ',') -contains "$pidN")
Check '暂停后规则保留但不再生效' $visibleWhenPaused $probePaused.Trim()

$null = Invoke-Bridge '{"id":18,"cmd":"setPaused","args":{"enabled":false}}'
Start-Sleep -Seconds 5
$probeResumed = Invoke-Curtain @('--probe=notepad')
$hiddenAgain = ($probeResumed -match 'after=\[\]')
Check '恢复后规则重新生效' $hiddenAgain $probeResumed.Trim()

'=== T15 场景保存 / 应用 ==='
Remove-Item (Join-Path $env:ProgramData 'Curtain\\profiles.json') -Force -ErrorAction SilentlyContinue
$saved = Invoke-Bridge '{"id":19,"cmd":"saveProfile","args":{"name":"regress"}}'
$null = Invoke-Bridge '{"id":20,"cmd":"restoreAll"}'
Start-Sleep -Seconds 2
$applied = Invoke-Bridge '{"id":21,"cmd":"applyProfile","args":{"name":"regress"}}'
Start-Sleep -Seconds 3
$nameKey2 = 'HKLM:\SOFTWARE\$7cconfig\process_names'
$nameAfterApply = @()
if (Test-Path $nameKey2) {
    $nameAfterApply = (Get-Item $nameKey2).GetValueNames() | ForEach-Object { (Get-ItemProperty $nameKey2).$_ }
}
Check '场景保存与应用后规则回到原样' (($saved.result.ok) -and ($applied.result.ok) -and ($nameAfterApply -contains 'notepad.exe')) "apply=$($applied.result.summary) rules=$($nameAfterApply -join ',')"

$deleted = Invoke-Bridge '{"id":22,"cmd":"deleteProfile","args":{"name":"regress"}}'
Check '场景可以删除' ([string]$deleted.result.summary -match '已删除') "delete=$($deleted.result.summary)"

function Get-ToolWindow([int]$processId) {
    $script:exStyles = @()
    [CtTest.U]::EnumWindows({
            param($h, $l)
            if ([CtTest.U]::IsWindowVisible($h)) {
                $p = 0
                [void][CtTest.U]::GetWindowThreadProcessId($h, [ref]$p)
                if ($p -eq $processId) {
                    $style = [CtTest.U]::GetWindowLongPtrW($h, -20)
                    $script:exStyles += [bool]($style.ToInt64() -band 0x80)
                }
            }
            $true
        }, [IntPtr]::Zero) | Out-Null
    return ($script:exStyles -contains $true)
}

'=== T16 完全还原（规则 + 注入 + 窗口状态） ==='
# 让目标同时有任务栏移除与采集排除，再一键完全还原：样式与亲和性都必须回到原值。
Stop-TestNotepads
Start-Sleep -Milliseconds 300
$note = Start-TestNotepad
$pidF = $note.Id
$null = Invoke-Bridge ('{"id":30,"cmd":"setTaskbar","args":{"name":"notepad.exe","pids":[' + $pidF + '],"desired":true}}')
$null = Invoke-Bridge ('{"id":31,"cmd":"setCapture","args":{"name":"notepad.exe","pids":[' + $pidF + '],"desired":true}}')
Start-Sleep -Seconds 6
$toolBefore = Get-ToolWindow $pidF
$affBefore = Get-Affinity $pidF
Check '还原前：任务栏移除与采集排除都生效' ($toolBefore -and ($affBefore -match '17')) "toolwindow=$toolBefore affinity=$affBefore"

$restored = Invoke-Bridge '{"id":32,"cmd":"fullRestore"}'
Start-Sleep -Seconds 3
$toolAfter = Get-ToolWindow $pidF
$affAfter = Get-Affinity $pidF
$rulesAfter = @('pid', 'process_names', 'capture', 'nocapture', 'taskbar') | Where-Object { Test-Path (Join-Path 'HKLM:\SOFTWARE\$7cconfig' $_) }
Check '完全还原后窗口样式与亲和性复原' ((-not $toolAfter) -and ($affAfter -match '0') -and ($rulesAfter.Count -eq 0)) "toolwindow=$toolAfter affinity=$affAfter left=$($rulesAfter -join ',')"

Stop-TestNotepads

'=== T21 窗口级规则（只处理指定窗口） ==='
Stop-TestNotepads
Start-Sleep -Milliseconds 400
# Win11 记事本会把新实例并成标签页，拿不到第二个进程；用 charmap 当“另一个窗口”。
Start-Process notepad | Out-Null
Start-Process charmap | Out-Null
Start-Sleep -Seconds 2
$noteWin = @(Get-Process notepad -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 })
$charmapWin = @(Get-Process charmap -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 })
if ($noteWin.Count -ge 1 -and $charmapWin.Count -ge 1) {
    $pidW1 = $noteWin[0].Id
    $pidW2 = $charmapWin[0].Id
    $hwnd1 = Get-FirstWindow $pidW1
    $hwnd2 = Get-FirstWindow $pidW2

    $null = Invoke-Bridge ('{"id":60,"cmd":"addWindowRule","args":{"hwnd":' + $hwnd1.ToInt64() + ',"mode":"capture"}}')
    Start-Sleep -Seconds 6
    $affW1 = Get-HwndAffinity $hwnd1
    $affW2 = Get-HwndAffinity $hwnd2
    Check '窗口规则只作用于目标窗口' (($affW1 -eq 17) -and ($affW2 -eq 0)) "target=$affW1 other=$affW2"

    $null = Invoke-Bridge ('{"id":61,"cmd":"removeWindowRuleForHwnd","args":{"hwnd":' + $hwnd1.ToInt64() + '}}')
    Start-Sleep -Seconds 6
    $affW1b = Get-HwndAffinity $hwnd1
    Check '移除窗口规则后恢复' ($affW1b -eq 0) "affinity=$affW1b"
} else {
    Check '窗口规则只作用于目标窗口' $false "只找到 $($notes.Count) 个带窗口的记事本"
    Check '移除窗口规则后恢复' $false 'skipped'
}
Stop-TestNotepads

'=== T13 失效 pid 清理与紧急复原 ==='
# 造一条指向不存在进程的规则，prunePids 应当把它删掉。
$pidKey = 'HKLM:\SOFTWARE\$7cconfig\pid'
New-Item -Path $pidKey -Force | Out-Null
New-ItemProperty -Path $pidKey -Name '999999' -Value 999999 -PropertyType DWord -Force | Out-Null
$pruned = Invoke-Bridge '{"id":14,"cmd":"prunePids"}'
Check '失效 pid 规则被清理' ([int]$pruned.result.removed -ge 1) "removed=$($pruned.result.removed)"

$emergency = Invoke-Bridge '{"id":15,"cmd":"emergencyRestore"}'
Start-Sleep -Milliseconds 900
$scanAfter = & pwsh -NoProfile -File (Join-Path $root 'tools\scan-injected.ps1') 2>&1 | Out-String
$rulesLeft = @('pid', 'process_names', 'capture', 'nocapture', 'taskbar') | Where-Object { Test-Path (Join-Path 'HKLM:\SOFTWARE\$7cconfig' $_) }
Check '紧急复原清规则并脱离全部' (($rulesLeft.Count -eq 0) -and ($scanAfter -match '(?m)^none\s*$')) "left=$($rulesLeft -join ',') detached=$($emergency.result.detached)"

'=== T17 对象规则增删 ==='
$null = Invoke-Bridge '{"id":40,"cmd":"fullRestore"}'
$null = Invoke-Bridge '{"id":41,"cmd":"addRule","args":{"kind":"paths","value":"C:\\tmp\\t17.txt"}}'
$null = Invoke-Curtain @('--state')
$stateObj = (Get-Content (Join-Path $env:TEMP 'curtain-state.json') -Raw | ConvertFrom-Json).result
$pathsAdded = @(($stateObj.objects | Where-Object kind -eq 'paths').items | ForEach-Object { $_.name })
Check '对象规则能加进状态' ($pathsAdded -contains 'C:\tmp\t17.txt') "paths=$($pathsAdded -join ',')"

$null = Invoke-Bridge '{"id":42,"cmd":"delRule","args":{"kind":"paths","value":"C:\\tmp\\t17.txt"}}'
$null = Invoke-Curtain @('--state')
$stateObj2 = (Get-Content (Join-Path $env:TEMP 'curtain-state.json') -Raw | ConvertFrom-Json).result
$pathsLeft = @(($stateObj2.objects | Where-Object kind -eq 'paths').items | ForEach-Object { $_.name })
Check '对象规则可删除' ($pathsLeft -notcontains 'C:\tmp\t17.txt') "paths=$($pathsLeft -join ',')"

'=== T18 场景含对象规则与 schema ==='
$null = Invoke-Bridge '{"id":43,"cmd":"addRule","args":{"kind":"paths","value":"C:\\tmp\\t18.txt"}}'
$null = Invoke-Bridge '{"id":44,"cmd":"saveProfile","args":{"name":"objs"}}'
$profileFile = Join-Path $env:ProgramData 'Curtain\profiles.json'
$profileJson = Get-Content $profileFile -Raw | ConvertFrom-Json
Check '场景文件带 schema 与对象规则' (($profileJson.schema -eq 1) -and (@($profileJson.profiles.objs.paths) -contains 'C:\tmp\t18.txt')) "schema=$($profileJson.schema) paths=$((@($profileJson.profiles.objs.paths)) -join ',')"

$null = Invoke-Bridge '{"id":45,"cmd":"restoreAll"}'
$null = Invoke-Bridge '{"id":46,"cmd":"applyProfile","args":{"name":"objs"}}'
$null = Invoke-Curtain @('--state')
$stateObj3 = (Get-Content (Join-Path $env:TEMP 'curtain-state.json') -Raw | ConvertFrom-Json).result
$pathsRestored = @(($stateObj3.objects | Where-Object kind -eq 'paths').items | ForEach-Object { $_.name })
Check '应用场景后对象规则恢复' ($pathsRestored -contains 'C:\tmp\t18.txt') "paths=$($pathsRestored -join ',')"
$null = Invoke-Bridge '{"id":47,"cmd":"deleteProfile","args":{"name":"objs"}}'

'=== T19 状态新增字段 ==='
$null = Invoke-Curtain @('--state')
$stateNew = (Get-Content (Join-Path $env:TEMP 'curtain-state.json') -Raw | ConvertFrom-Json).result
Check '状态含 ruleSummary / update / elevated' (
    ($null -ne $stateNew.ruleSummary) -and ($null -ne $stateNew.update) -and ($null -ne $stateNew.elevated)
) "summary=$($stateNew.ruleSummary | ConvertTo-Json -Compress) elevated=$($stateNew.elevated)"

'=== T20 日志轮转 ==='
$logFile = Join-Path $env:TEMP ('curtain\' + (Get-Date -Format 'yyyyMMdd') + '.log')
New-Item -ItemType Directory -Force -Path (Split-Path $logFile) | Out-Null
$stream = [IO.File]::Create($logFile)
$stream.SetLength(6MB)
$stream.Close()
$null = Invoke-Bridge '{"id":48,"cmd":"addRule","args":{"kind":"paths","value":"C:\\tmp\\t20.txt"}}'
Check '超过 5MB 自动切分' (Test-Path ($logFile + '.1')) "rotated=$(Test-Path ($logFile + '.1'))"
Remove-Item ($logFile + '.1') -Force -ErrorAction SilentlyContinue

'=== T9 清理与全机复位 ==='
Stop-TestNotepads
Clear-PidRules
Set-Rule 'process_names' $null
Set-Rule 'capture' $null
Set-Rule 'nocapture' $null
Set-Rule 'taskbar' $null
foreach ($kind in @('paths', 'registry_paths', 'service_names', 'user_names', 'tcp_local', 'tcp_remote', 'udp', 'startup', 'window_rules')) {
    Remove-Item (Join-Path 'HKLM:\SOFTWARE\$7cconfig' $kind) -Recurse -Force -ErrorAction SilentlyContinue
}

$detach = Invoke-Curtain @('--detach-all')
Start-Sleep -Milliseconds 800
$scan = & pwsh -NoProfile -File (Join-Path $root 'tools\scan-injected.ps1') 2>&1 | Out-String
Check '脱钩后全机 0 个 ct 头' ($scan -match '(?m)^none\s*$') $detach.Trim()

# 恢复测试前的规则快照（用户原本的隐藏/采集规则不能被测试清掉）。
if (Test-Path $cfgSnapshot) {
    & reg import $cfgSnapshot | Out-Null
}

if (-not $SkipUi) {
    '=== T10 界面三档截图 ==='
    & pwsh -NoProfile -File (Join-Path $root 'tools\ui-shots.ps1') | Out-Null

    foreach ($width in 1440, 1024, 390) {
        $png = Join-Path $root "shots\shot-$width.png"
        $actual = -1
        if (Test-Path $png) {
            $bytes = [IO.File]::ReadAllBytes($png)
            $actual = [int]$bytes[16] * 16777216 + [int]$bytes[17] * 65536 + [int]$bytes[18] * 256 + [int]$bytes[19]
        }
        # 截图带 40px 外框（iframe 包装），所以期望宽度是 width + 40
        Check "截图宽度 $width" ($actual -eq ($width + 40)) "png=$actual"
    }
}

''
'=== 汇总 ==='
$script:results | Format-Table -AutoSize
"失败 $($script:failures) 项 / 共 $($script:results.Count) 项"
if ($script:failures -gt 0) { exit 1 }
