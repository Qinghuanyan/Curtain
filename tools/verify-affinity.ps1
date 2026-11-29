$ErrorActionPreference = 'Continue'
$cfg = 'HKLM:\SOFTWARE\$7cconfig'
$exe = 'D:\Github\Curtain\CurtainConsole\bin\Release\net8.0-windows\CurtainConsole.exe'

Add-Type -Namespace T2 -Name U -MemberDefinition @'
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

function Get-Affinity([int]$processId) {
    $script:acc = @()
    [T2.U]::EnumWindows({
        param($h, $l)
        if ([T2.U]::IsWindowVisible($h)) {
            $procId = 0
            [void][T2.U]::GetWindowThreadProcessId($h, [ref]$procId)
            if ($procId -eq $processId) {
                $a = 0
                [void][T2.U]::GetWindowDisplayAffinity($h, [ref]$a)
                $script:acc += [int]$a
            }
        }
        $true
    }, [IntPtr]::Zero) | Out-Null
    if ($script:acc.Count -eq 0) { return 'no-window' }
    return ($script:acc | Select-Object -Unique) -join '/'
}

function Test-Case([string]$label, [int]$mode, [string]$hide, [string]$capture, [string]$nocapture) {
    New-ItemProperty -Path $cfg -Name 'hidecapture' -Value $mode -PropertyType DWord -Force | Out-Null
    Set-Rule 'process_names' $hide
    Set-Rule 'capture' $capture
    Set-Rule 'nocapture' $nocapture
    $p = Start-Process $exe -PassThru
    Start-Sleep -Seconds 6
    $null = Start-Process $exe -ArgumentList "--inject-pid=$($p.Id)" -Wait -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 2
    $aff = Get-Affinity $p.Id
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    '{0,-28} mode={1} hide={2,-3} capture={3,-4} nocapture={4,-4} affinity={5}' -f $label, $mode,
        $(if($hide){'ON'}else{'off'}), $(if($capture){'ON'}else{'off'}), $(if($nocapture){'ON'}else{'off'}), $aff
}

'--- 反证：nocapture 能否压过模式 2 ---'
Test-Case 'E 模式2 基线' 2 $null $null $null
Test-Case 'D 模式2 + nocapture' 2 $null $null 'CurtainConsole.exe'
Test-Case 'B 模式1 + capture' 1 $null 'CurtainConsole.exe' $null

Set-Rule 'process_names' $null
Set-Rule 'capture' $null
Set-Rule 'nocapture' $null
'cleanup done'