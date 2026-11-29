# 打印 Curtain 在本机的安装状态（只读，不需要管理员）
$ErrorActionPreference = 'SilentlyContinue'

'--- HKLM\SOFTWARE 中的载荷值 ---'
$k = Get-Item 'HKLM:\SOFTWARE'
$names = $k.GetValueNames() | Where-Object { $_ -like '*7c*' }
if ($names) {
    foreach ($n in $names) {
        $v = $k.GetValue($n)
        $len = if ($v -is [byte[]]) { $v.Length } else { 0 }
        '{0} = {1} bytes' -f $n, $len
    }
} else { 'none' }

'--- 配置键 ---'
if (Test-Path 'HKLM:\SOFTWARE\$7cconfig') { 'exists' } else { 'missing' }
if (Test-Path 'HKLM:\SOFTWARE\$7cconfig') {
    Get-ChildItem 'HKLM:\SOFTWARE\$7cconfig' | ForEach-Object { '  subkey: ' + $_.PSChildName }
    (Get-Item 'HKLM:\SOFTWARE\$7cconfig').GetValueNames() | ForEach-Object { '  value: ' + $_ }
}

'--- 服务 ---'
$svc = Get-Service -Name '$7csvc'
if ($svc) { '{0}: {1}' -f $svc.Name, $svc.Status } else { '$7csvc: not installed' }

'--- 服务注册表 ---'
$reg = Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\$7csvc'
if ($reg) {
    'Type  = ' + $reg.Type
    'Start = ' + $reg.Start
    'ImagePath 长度 = ' + ($reg.ImagePath | Measure-Object -Character).Characters
}

'--- 注入痕迹：$7c 前缀进程 ---'
$injected = Get-Process | Where-Object { $_.ProcessName -like '*7c*' }
if ($injected) { $injected | Select-Object Id, ProcessName | Format-Table -AutoSize | Out-String } else { 'none' }