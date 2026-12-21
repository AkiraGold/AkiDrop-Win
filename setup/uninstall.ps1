# Removes AkiDrop and gives the Wi-Fi card back to Intel's driver. Run as
# administrator (Settings > Apps > AkiDrop > Uninstall runs it). Removes the
# service, the driver, the certificate, the firewall rules, the Start menu and
# Apps entries, the program folder and the service's data. Your settings and
# AirDrop keys in %LOCALAPPDATA%\AkiDrop and received files stay.
$ErrorActionPreference = 'Continue'
$ProgressPreference = 'SilentlyContinue'

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
  [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
  # Started from Settings > Apps without elevation: ask for it.
  Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
  exit
}

$Target = $PSScriptRoot
if ((Split-Path $Target -Leaf) -ne 'AkiDrop') { throw "Run the uninstall.ps1 inside the AkiDrop folder, not $Target" }
$Service = 'AkiDropService'
$OldSubjects = 'CN=AkiDrop (signed on this PC)', 'CN=AkiDrop driver (signed on this PC)'
$Inf = 'akidrop_regproxy.inf'

'Stopping AkiDrop'
Get-Process AkiDropWin -ErrorAction SilentlyContinue | Stop-Process -Force
if (Get-Service $Service -ErrorAction SilentlyContinue) {
  Stop-Service $Service -Force
  $deadline = (Get-Date).AddSeconds(30)
  while ((Get-Service $Service).Status -ne 'Stopped' -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
}
$root = $Target.TrimEnd('\') + '\'
Get-Process -ErrorAction SilentlyContinue |
  Where-Object { try { $_.Path -and $_.Path.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) } catch { $false } } |
  Stop-Process -Force

'Giving the Wi-Fi card back to Windows'
$svcExe = Join-Path $Target 'engine\nekodrop-service.exe'
if (Test-Path $svcExe) { & $svcExe --give-back 2>&1 | Out-Null }
& sc.exe delete $Service | Out-Null
# Remove our driver packages; /uninstall also unbinds one still in use, then
# Windows binds the card's best driver again, which is Intel's.
$storeXml = [xml](& pnputil.exe /enum-drivers /format xml 2>$null | Out-String)
$ours = @($storeXml.PnpUtil.Driver | Where-Object { $_.OriginalName -eq $Inf -and $_.ProviderName -eq 'AkiDrop' } | ForEach-Object { $_.DriverName })
foreach ($o in $ours) { & pnputil.exe /delete-driver $o /uninstall /force | Out-Null; "  removed $o" }
& pnputil.exe /scan-devices | Out-Null
$card = Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -like 'PCI\VEN_8086&DEV_2725*' }
if ($card) { "  Wi-Fi card: $($card.FriendlyName), $($card.Status)" }

'Removing the certificate, firewall rules and entries'
Get-AppxPackage -AllUsers -Name AkiDrop -ErrorAction SilentlyContinue | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue
foreach ($store in 'Root', 'TrustedPublisher') {
  Get-ChildItem "Cert:\LocalMachine\$store" | Where-Object { $_.Subject -in $OldSubjects } | Remove-Item
}
Get-NetFirewallRule -Group 'AkiDrop' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
Remove-Item (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\AkiDrop.lnk') -ErrorAction SilentlyContinue
Remove-Item 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\AkiDrop' -Recurse -ErrorAction SilentlyContinue
# The app's per-user entries, for the user running this.
Remove-Item 'HKCU:\Software\Classes\*\shell\AkiDrop' -Recurse -ErrorAction SilentlyContinue
Remove-Item 'HKCU:\Software\Classes\Directory\shell\AkiDrop' -Recurse -ErrorAction SilentlyContinue
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'AkiDropWin' -ErrorAction SilentlyContinue

'Removing the files'
Set-Location $env:TEMP
Remove-Item -LiteralPath (Join-Path $env:ProgramData 'AkiDrop') -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $Target -Recurse -Force
if (Test-Path -LiteralPath $Target) { "Some files in $Target were in use; delete the folder after a restart." }
'AkiDrop is removed.'
