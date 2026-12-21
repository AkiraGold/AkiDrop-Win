# Installs AkiDrop from the folder this script sits in (see setup\README.md).
# Run as administrator. Changes, in order:
#   1. copies the files to %ProgramFiles%\AkiDrop (admins write, users read)
#   2. makes a code-signing certificate on this PC, trusts it, signs the
#      driver with it and deletes its private key, so nothing else can ever be
#      signed with what this PC trusts; adds the driver to the driver store,
#      which takes over nothing (Intel's own driver ranks higher)
#   3. firewall: AirDrop's ports, from link-local addresses only
#   4. AkiDropService (LocalSystem), started. It takes the Wi-Fi card only
#      while the AkiDrop app asks for it, and gives it back when the app quits.
#   5. a Start menu entry and an entry in Settings > Apps
#   6. signs the AkiDrop package (no files of its own), which puts AkiDrop in
#      Windows' Share window and lets notification buttons work. The app registers
#      it for each user at its first start: Windows refuses to from other sessions.
# Running it again replaces the install, with a new certificate.
param([string]$Target = "$env:ProgramFiles\AkiDrop")
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
  [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { throw 'Run this as administrator.' }

$Source = $PSScriptRoot
# The copy below mirrors (deletes what the package lacks): never into anything but an AkiDrop folder.
if ((Split-Path ([IO.Path]::GetFullPath($Target)) -Leaf) -ne 'AkiDrop') { throw "The install folder must be called AkiDrop: $Target" }
$Service = 'AkiDropService'
# Signs the driver and the package. Must equal Publisher in setup\sparse\AppxManifest.xml.
$CertSubject = 'CN=AkiDrop (signed on this PC)'
$OldSubjects = $CertSubject, 'CN=AkiDrop driver (signed on this PC)'
$TrustStores = 'Root', 'TrustedPublisher'
$FirewallGroup = 'AkiDrop'
$Inf = 'akidrop_regproxy.inf'
$UninstallKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\AkiDrop'

foreach ($need in 'AkiDropWin.exe', 'AkiDropWin.pri', 'MainPage.xbf', 'engine\nekodrop-service.exe', 'engine\nekodrop-airdrop.exe',
                  "engine\driver\$Inf", 'engine\driver\akidrop_regproxy.dll', 'engine\driver\akidrop_regproxy.cat',
                  'engine\radio\nekodrop-radio.exe', 'engine\awdl\awdld.exe', 'engine\awdl\wintun.dll', 'package\AkiDrop.msix') {
  if (-not (Test-Path -LiteralPath (Join-Path $Source $need))) { throw "missing from the package: $need" }
}
if (-not (Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -like 'PCI\VEN_8086&DEV_2725*' })) {
  throw 'No Intel AX210 Wi-Fi card found. AkiDrop runs only on that card.'
}

# The service's data folder: SYSTEM and administrators only.
$Data = Join-Path $env:ProgramData 'AkiDrop'
New-Item -ItemType Directory -Force $Data | Out-Null
if ((Get-Item -LiteralPath $Data -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing reparse point: $Data" }
& icacls.exe $Data /setowner '*S-1-5-32-544' | Out-Null
& icacls.exe $Data /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
Start-Transcript (Join-Path $Data 'install.log') -Force | Out-Null
try {

'Stopping an earlier AkiDrop'
Get-Process AkiDropWin -ErrorAction SilentlyContinue | Stop-Process -Force
if (Get-Service $Service -ErrorAction SilentlyContinue) {
  Stop-Service $Service -Force -ErrorAction SilentlyContinue
  $deadline = (Get-Date).AddSeconds(30)
  while ((Get-Service $Service).Status -ne 'Stopped' -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
}
$root = [IO.Path]::GetFullPath($Target).TrimEnd('\') + '\'
Get-Process -ErrorAction SilentlyContinue |
  Where-Object { try { $_.Path -and $_.Path.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) } catch { $false } } |
  Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

"Copying to $Target"
New-Item -ItemType Directory -Force $Target | Out-Null
if ((Get-Item -LiteralPath $Target -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing reparse point: $Target" }
# The service runs these files as SYSTEM: only SYSTEM and administrators may change them.
& icacls.exe $Target /setowner '*S-1-5-32-544' | Out-Null
& icacls.exe $Target /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' '*S-1-15-2-1:(OI)(CI)RX' | Out-Null
& robocopy.exe $Source $Target /MIR /R:3 /W:2 /NFL /NDL /NJH /NJS /NP /XF install.ps1 | Out-Null
if ($LASTEXITCODE -ge 8) { throw "copying failed (robocopy $LASTEXITCODE)" }
$global:LASTEXITCODE = 0
$driver = Join-Path $Target 'engine\driver'

'Signing the driver and the package with a certificate made on this PC'
# The package signed by the certificate about to be replaced can't stay registered.
Get-AppxPackage -Name AkiDrop -ErrorAction SilentlyContinue | Remove-AppxPackage -ErrorAction SilentlyContinue
foreach ($store in $TrustStores) {
  Get-ChildItem "Cert:\LocalMachine\$store" | Where-Object { $_.Subject -in $OldSubjects } | Remove-Item
}
$cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $CertSubject `
          -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy NonExportable `
          -HashAlgorithm SHA256 -NotAfter (Get-Date).AddYears(10)
try {
  $public = Join-Path $driver 'akidrop-signing.cer'
  Export-Certificate -Cert $cert -FilePath $public | Out-Null
  foreach ($store in $TrustStores) { Import-Certificate -FilePath $public -CertStoreLocation "Cert:\LocalMachine\$store" | Out-Null }
  # signtool from the Windows SDK if there is one: Set-AuthenticodeSignature
  # fails on catalogs on recent Windows 11 builds (nekodrop #73).
  $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
              Sort-Object FullName | Select-Object -Last 1 -ExpandProperty FullName
  foreach ($file in 'akidrop_regproxy.dll', 'akidrop_regproxy.cat') {
    $full = Join-Path $driver $file
    if ($signtool) {
      $out = & $signtool sign /q /fd SHA256 /s My /sha1 $cert.Thumbprint $full 2>&1
      if ($LASTEXITCODE -ne 0) { throw "signtool could not sign ${file}: $out" }
    } else {
      $r = Set-AuthenticodeSignature -FilePath $full -Certificate $cert -HashAlgorithm SHA256
      if ($r.Status -ne 'Valid') { throw "$file could not be signed: $($r.Status) $($r.StatusMessage)" }
    }
    $v = Get-AuthenticodeSignature -FilePath $full
    if ($v.SignerCertificate.Thumbprint -ne $cert.Thumbprint) { throw "$file is not signed by the new certificate" }
    "  $file signed"
  }
  $msix = Join-Path $Target 'package\AkiDrop.msix'
  if ($signtool) {
    $out = & $signtool sign /q /fd SHA256 /s My /sha1 $cert.Thumbprint $msix 2>&1
    if ($LASTEXITCODE -ne 0) { "  the package could not be signed, so no Share window entry: $out"; $msix = $null }
    else { '  AkiDrop.msix signed' }
  } else { '  no signtool (Windows SDK), so no Share window entry'; $msix = $null }
} finally {
  # Without the private key, the certificate this PC trusts can sign nothing more.
  Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -DeleteKey
}

'Adding the driver to the driver store (it takes over nothing)'
$storeXml = [xml](& pnputil.exe /enum-drivers /format xml 2>$null | Out-String)
$old = @($storeXml.PnpUtil.Driver | Where-Object { $_.OriginalName -eq $Inf -and $_.ProviderName -eq 'AkiDrop' } | ForEach-Object { $_.DriverName })
foreach ($o in $old) { & pnputil.exe /delete-driver $o | Out-Null }   # not /force: a bound one stays
& pnputil.exe /add-driver (Join-Path $driver $Inf) | Out-Null
if ($LASTEXITCODE -ne 0) { throw "pnputil could not add the driver ($LASTEXITCODE)" }

'Firewall: AirDrop from link-local addresses only'
Get-NetFirewallRule -Group $FirewallGroup -ErrorAction SilentlyContinue | Remove-NetFirewallRule
$common = @{ Group = $FirewallGroup; Direction = 'Inbound'; Action = 'Allow'; Profile = 'Any'; RemoteAddress = 'fe80::/64' }
New-NetFirewallRule @common -DisplayName 'AkiDrop receiver' -Protocol TCP -LocalPort '8771-8779', '18771-18779', '28771-28779' | Out-Null
New-NetFirewallRule @common -DisplayName 'AkiDrop discovery' -Protocol UDP -LocalPort 5353 | Out-Null

"Service $Service"
$exe = Join-Path $Target 'engine\nekodrop-service.exe'
if (-not (Get-Service $Service -ErrorAction SilentlyContinue)) {
  New-Service -Name $Service -BinaryPathName "`"$exe`"" -DisplayName 'AkiDrop' -StartupType Automatic `
    -Description 'AirDrop on the Intel AX210: takes the Wi-Fi card only while the AkiDrop app asks for it.' | Out-Null
} else {
  $p = Start-Process "$env:SystemRoot\System32\sc.exe" -ArgumentList ('config {0} binPath= "\"{1}\""' -f $Service, $exe) -WindowStyle Hidden -Wait -PassThru
  if ($p.ExitCode -ne 0) { throw "sc.exe config failed ($($p.ExitCode))" }
}
& sc.exe failure $Service reset= 86400 actions= restart/5000/restart/30000/""/0 | Out-Null
Start-Service $Service

'Start menu and Settings > Apps'
$app = Join-Path $Target 'AkiDropWin.exe'
$lnk = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\AkiDrop.lnk'
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk); $s.TargetPath = $app; $s.WorkingDirectory = $Target; $s.Save()
New-Item -Path $UninstallKey -Force | Out-Null
$version = (Get-Item $app).VersionInfo.ProductVersion -replace ' .*$', ''
$uninstall = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$Target\uninstall.ps1`""
@{ DisplayName = 'AkiDrop'; DisplayVersion = $version; Publisher = 'AkiDrop'; DisplayIcon = $app
   InstallLocation = $Target; UninstallString = $uninstall; NoModify = 1; NoRepair = 1 }.GetEnumerator() |
  ForEach-Object {
    $type = if ($_.Value -is [int]) { 'DWord' } else { 'String' }
    New-ItemProperty -Path $UninstallKey -Name $_.Key -Value $_.Value -PropertyType $type -Force | Out-Null
  }

'AkiDrop is installed. Start it from the Start menu.'
} finally { Stop-Transcript | Out-Null }
