# 扫描：还有哪些进程带着 ct 头（0x6374）；并清空规则
$ErrorActionPreference = 'Continue'

Add-Type -Namespace SC -Name M -MemberDefinition @'
[DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(int a, bool i, int p);
[DllImport("kernel32.dll")] public static extern bool ReadProcessMemory(IntPtr h, IntPtr b, byte[] buf, int s, out IntPtr r);
[DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
[DllImport("kernel32.dll")] public static extern bool IsWow64Process(IntPtr h, out bool w);
'@

$hits = @()
foreach ($p in Get-Process) {
    try {
        $base = $p.MainModule.BaseAddress
        if ($base -eq [IntPtr]::Zero) { continue }
    } catch { continue }

    $h = [SC.M]::OpenProcess(0x10, $false, $p.Id)
    if ($h -eq [IntPtr]::Zero) { continue }

    try {
        $buf = New-Object byte[] 2
        $read = [IntPtr]::Zero
        if ([SC.M]::ReadProcessMemory($h, [IntPtr]($base.ToInt64() + 40), $buf, 2, [ref]$read)) {
            if ([BitConverter]::ToUInt16($buf, 0) -eq 0x6374) { $hits += ('{0} (pid {1})' -f $p.ProcessName, $p.Id) }
        }
    } finally { [void][SC.M]::CloseHandle($h) }
}

'--- 仍带 ct 头的进程 ---'
if ($hits) { $hits } else { 'none' }
'--- 配置键 ---'
$key = 'HKLM:\SOFTWARE\$7cconfig'
if (Test-Path $key) {
    'values: ' + ((Get-Item $key).GetValueNames() -join ', ')
    'subkeys: ' + ((Get-ChildItem $key -ErrorAction SilentlyContinue).PSChildName -join ', ')
} else { 'missing' }