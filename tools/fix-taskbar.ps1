param([Parameter(Mandatory = $true)][string]$ProcessName)

Add-Type -Namespace FT -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr p); public delegate bool EnumWindowsProc(IntPtr h, IntPtr p); [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h); [DllImport("user32.dll", SetLastError=true)] public static extern int GetWindowLongW(IntPtr h, int i); [DllImport("user32.dll", SetLastError=true)] public static extern int SetWindowLongW(IntPtr h, int i, int v); [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);'

$targets = @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue)
if ($targets.Count -eq 0) { Write-Output "process not found: $ProcessName"; exit 1 }

$ids = @($targets | ForEach-Object { $_.Id })
$script:fixed = 0

[FT.U]::EnumWindows({
    param($h, $l)
    if ([FT.U]::IsWindowVisible($h)) {
        $q = 0
        [void][FT.U]::GetWindowThreadProcessId($h, [ref]$q)
        if ($ids -contains $q) {
            $ex = [FT.U]::GetWindowLongW($h, -20)
            if (($ex -band 0x80) -ne 0) {
                $new = ($ex -band (-bnot 0x80)) -bor 0x40000
                [void][FT.U]::SetWindowLongW($h, -20, $new)
                [void][FT.U]::SetWindowPos($h, [IntPtr]::Zero, 0, 0, 0, 0, 0x27)
                $script:fixed++
            }
        }
    }
    $true
}, [IntPtr]::Zero) | Out-Null

Write-Output "restored $($script:fixed) window(s) for $ProcessName"