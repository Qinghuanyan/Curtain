$ErrorActionPreference = 'Continue'
$cfg = 'HKLM:\SOFTWARE\$7cconfig'
$exe = 'D:\Github\Curtain\CurtainConsole\bin\Release\net8.0-windows\CurtainConsole.exe'

Add-Type -Namespace NP -Name U -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr p);
public delegate bool EnumWindowsProc(IntPtr h, IntPtr p);
[DllImport("user32.dll")] public static extern bool GetWindowDisplayAffinity(IntPtr h, out uint a);
[DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
'@

function Set-Rule([string]$sub, [string]$value) {
    $path = Join-Path $cfg $sub
    Remove-Item $path -Recurse -Force -ErrorAction SilentlyContinue
    if ($value) {
        New-Item -Path $path -Force | Out-Null
        New-ItemProperty -Path $path -Name '1' -Value $value -PropertyType String -Force | Out-Null
    }
}

function Affinity([int]$processId) {
    $script:acc = @()
    [NP.U]::EnumWindows({
        param($h, $l)
        if ([NP.U]::IsWindowVisible($h)) {
            $q = 0
            [void][NP.U]::GetWindowThreadProcessId($h, [ref]$q)
            if ($q -eq $processId) {
                $a = 0
                [void][NP.U]::GetWindowDisplayAffinity($h, [ref]$a)
                $script:acc += [int]$a
            }
        }
        $true
    }, [IntPtr]::Zero) | Out-Null
    if ($script:acc.Count -eq 0) { return 'no-window' }
    return ($script:acc | Select-Object -Unique) -join '/'
}

function Case([string]$label, [int]$mode, [string]$hide, [string]$capture) {
    New-ItemProperty -Path $cfg -Name 'hidecapture' -Value $mode -PropertyType DWord -Force | Out-Null
    Set-Rule 'process_names' $hide
    Set-Rule 'capture' $capture
    Set-Rule 'nocapture' $null

    $n = Start-Process notepad.exe -PassThru
    Start-Sleep -Seconds 3
    $null = Start-Process $exe -ArgumentList "--inject-pid=$($n.Id)" -Wait -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 2
    '{0,-26} mode={1} hide={2,-3} capture={3,-3} affinity={4}' -f $label, $mode,
        $(if($hide){'ON'}else{'off'}), $(if($capture){'ON'}else{'off'}), (Affinity $n.Id)
    Stop-Process -Id $n.Id -Force -ErrorAction SilentlyContinue
}

Case 'N1 模式2' 2 $null $null
Case 'N2 模式1 + capture' 1 $null 'notepad.exe'
Case 'N3 模式1 + 隐藏' 1 'notepad.exe' $null
Case 'N4 模式1 都不开' 1 $null $null

Set-Rule 'process_names' $null
Set-Rule 'capture' $null
'cleanup done'