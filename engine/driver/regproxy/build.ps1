# Compiles akidrop_regproxy.dll, validates its INF, stamps the version and makes
# the (unsigned) catalog. Signing happens on the target PC, in setup\install.ps1.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\..\..\scripts\toolchain.ps1"

# 2.31: the newest UMDF Windows 10 2004-22H2 has (2.33 is Windows 11 only, issue #3).
$umdfVersion = '2.31'
$tools = Initialize-Toolchain -UmdfVersion $umdfVersion
$umdfMajor, $umdfMinor = $umdfVersion.Split('.')
$out = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force $out | Out-Null

Push-Location $out
try {
  # C4324 fires inside the kit's own wdfrequest.h.
  & $tools.Cl /nologo /W4 /WX /wd4324 /O2 /GS /guard:cf /Zi /MT `
      /DUNICODE /D_UNICODE /D_AMD64_ /D_WIN64 `
      "/DUMDF_VERSION_MAJOR=$umdfMajor" "/DUMDF_VERSION_MINOR=$umdfMinor" `
      "/Fd$out\akidrop_regproxy.pdb" "$PSScriptRoot\regproxy.c" `
      /link /DLL "/OUT:$out\akidrop_regproxy.dll" /SUBSYSTEM:WINDOWS /GUARD:CF /DEBUG /INCREMENTAL:NO /OPT:REF /OPT:ICF `
      '/PDBALTPATH:%_PDB%' `
      WdfDriverStubUm.lib ntdll.lib mincore.lib
  if ($LASTEXITCODE -ne 0) { throw "regproxy.c failed to compile ($LASTEXITCODE)" }
} finally { Pop-Location }

Copy-Item "$PSScriptRoot\akidrop_regproxy.inf" $out -Force
# Basic validation (/v), not the Windows Driver rules (/w): those require the
# reflector through Include/Needs WUDFRD.inf, which leaves the device without a
# function driver on Windows 10 (#18). The package is signed on the user's PC,
# never submitted for WHQL.
& $tools.InfVerif /v "$out\akidrop_regproxy.inf"
if ($LASTEXITCODE -ne 0) { throw "INF validation failed ($LASTEXITCODE)" }

$now = Get-Date
$version = "0.1.$(($now - [datetime]'2026-01-01').Days).$($now.Hour * 60 + $now.Minute)"
& $tools.StampInf -f "$out\akidrop_regproxy.inf" -d * -v $version | Out-Null
if ($LASTEXITCODE -ne 0) { throw "stampinf failed ($LASTEXITCODE)" }
$package = Join-Path $out 'package'
if (Test-Path $package) { Remove-Item $package -Recurse -Force }
New-Item -ItemType Directory $package | Out-Null
Copy-Item "$out\akidrop_regproxy.inf", "$out\akidrop_regproxy.dll" $package
& $tools.Inf2Cat "/driver:$package" /os:10_X64 /uselocaltime | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Inf2Cat failed ($LASTEXITCODE)" }

Get-ChildItem $package | Select-Object Name, Length
