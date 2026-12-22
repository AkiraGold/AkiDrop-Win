# Puts together the folder install.ps1 runs from. On Windows, in the repo:
#   setup\build.ps1 [-Parts dist\parts] [-Out dist\AkiDrop]
# Needs the .NET SDK, the Windows SDK (makeappx) and the WDK (or NEKODROP_WDK_ROOT, see
# engine\driver\regproxy\build.ps1). Parts holds what is built or downloaded elsewhere:
#   nekodrop-airdrop.exe, nekodrop-service.exe   engine\rust: cargo build --release --target x86_64-pc-windows-gnu
#   nekodrop-radio.exe                           engine\scripts\build-radio.ps1
#   awdld.exe                                    engine\scripts\build-awdl.ps1
#   wintun.dll, LICENSE.wintun.txt               wintun.net (bin\amd64)
#   firmware\iwlwifi-ty-a0-gf-a0-68.ucode, firmware\iwlwifi-ty-a0-gf-a0.pnvm,
#   firmware\LICENSE.iwlwifi-firmware            linux-firmware
param([string]$Parts = "$PSScriptRoot\..\dist\parts", [string]$Out = "$PSScriptRoot\..\dist\AkiDrop")
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$Parts = [IO.Path]::GetFullPath($Parts)
$Out = [IO.Path]::GetFullPath($Out)
# It is emptied first: never anything but an AkiDrop folder.
if ((Split-Path $Out -Leaf) -ne 'AkiDrop') { throw "The output folder must be called AkiDrop: $Out" }
if (Test-Path $Out) { Remove-Item $Out -Recurse -Force }
$engine = "$Out\engine"
New-Item -ItemType Directory "$engine\radio\firmware", "$engine\awdl", "$engine\driver", "$Out\package", "$Out\licenses" | Out-Null

'Setup scripts and parts'
Copy-Item "$PSScriptRoot\install.ps1", "$PSScriptRoot\uninstall.ps1" $Out
Copy-Item "$Parts\nekodrop-airdrop.exe", "$Parts\nekodrop-service.exe" $engine
Copy-Item "$Parts\nekodrop-radio.exe" "$engine\radio"
Copy-Item "$Parts\firmware\*" "$engine\radio\firmware"
Copy-Item "$Parts\awdld.exe", "$Parts\wintun.dll" "$engine\awdl"
$licenses = @{
  "$repo\engine\LICENSE" = 'nekodrop-GPL-2.0.txt'; "$repo\engine\LICENSE.awdl-GPL-3.0" = 'awdld-GPL-3.0.txt'
  "$repo\engine\LICENSE.winawdl-MIT" = 'winawdl-MIT.txt'; "$repo\engine\CREDITS.md" = 'CREDITS.md'
  "$Parts\firmware\LICENSE.iwlwifi-firmware" = 'iwlwifi-firmware.txt'; "$Parts\LICENSE.wintun.txt" = 'wintun.txt'
}
foreach ($l in $licenses.GetEnumerator()) { Copy-Item $l.Key "$Out\licenses\$($l.Value)" }

'Driver'
& "$repo\engine\driver\regproxy\build.ps1" | Out-Null
Copy-Item "$repo\engine\driver\regproxy\build\package\*" "$engine\driver"

'Package (the app''s identity)'
$sparse = Join-Path ([IO.Path]::GetTempPath()) "akidrop-sparse-$PID"
New-Item -ItemType Directory "$sparse\Assets" | Out-Null
try {
  Copy-Item "$PSScriptRoot\sparse\AppxManifest.xml" $sparse
  Copy-Item "$repo\app\Assets\Logo44.png", "$repo\app\Assets\Logo150.png" "$sparse\Assets"
  $makeappx = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makeappx.exe" -ErrorAction SilentlyContinue |
              Sort-Object FullName | Select-Object -Last 1 -ExpandProperty FullName
  if (-not $makeappx) { throw 'makeappx.exe not found: install the Windows SDK' }
  $log = & $makeappx pack /o /nv /d $sparse /p "$Out\package\AkiDrop.msix" 2>&1
  if ($LASTEXITCODE -ne 0) { throw "makeappx failed: $($log | Select-String 'error' | Out-String)" }
} finally { Remove-Item $sparse -Recurse -Force }

'App'
dotnet publish "$repo\app\AkiDropWin.csproj" -c Release -p:Platform=x64 -o $Out -v q -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
"Ready: $Out, $((Get-ChildItem $Out -Recurse -File).Count) files. Run install.ps1 in it as administrator."
