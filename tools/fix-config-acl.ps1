# 让任意用户可读写配置键（上游的服务本来会设置这个 DACL；本项目不做常驻服务，所以由这一步代劳）
$ErrorActionPreference = 'Stop'
$path = 'HKLM:\SOFTWARE\$7cconfig'

if (-not (Test-Path $path)) { New-Item -Path $path -Force | Out-Null }

$acl = Get-Acl $path
$rule = New-Object System.Security.AccessControl.RegistryAccessRule('Users', 'FullControl', 'ContainerInherit', 'None', 'Allow')
$acl.SetAccessRule($rule)
Set-Acl -Path $path -AclObject $acl

$check = Get-Acl $path
'ACL 已更新：'
$check.Access | Where-Object { $_.IdentityReference -like '*Users*' } | ForEach-Object { '  ' + $_.IdentityReference + ' : ' + $_.RegistryRights }