<#
Packages Gantry Terminal for Windows as an MSIX for the Microsoft Store (V13-MSIX), beside the setup and the zip
(package-windows.ps1), which are unchanged. Windows only; needs the Windows 10/11 SDK (makeappx.exe, makepri.exe and,
for -TestCert, signtool.exe).

  dotnet publish BastionShell.csproj -c Release -p:Platform=x64 -r win-x64 -p:BastionStore=true -o <publish>
  apps\windows\package-windows.ps1 -Msix -PublishDir <publish> [-PluginPacks <dir>]                  (sideload test identity)
  apps\windows\package-windows.ps1 -Msix -PublishDir <publish> -IdentityName <…> -Publisher 'CN=…' -PublisherDisplayName <…>

package-windows.ps1 stages the files (plugin helper, plugin packs, cli\) and calls this script with -Stage. Output in -OutDir:
  Gantry-<version>-windows-x64.msix        unsigned (Store): the Store signs it; or test-signed with -TestCert
  Gantry-<version>-windows-x64.msixupload  what Partner Center takes (the .msix in a zip); not made with -TestCert
  Gantry-msix-test.cer                     -TestCert only: the public test certificate the sideload machine must trust

The three identity values come from Partner Center > Product management > Product identity and are passed by the owner;
nothing account-specific is committed. Without them the package gets a test identity (Gantry.Test / CN=Gantry Test) that
the Store will refuse: use it for sideload tests only.

-TestCert signs the .msix with a new self-signed certificate (subject = -Publisher) made for this run: its private key
lives only in the current user's certificate store for the run and is removed at the end; the .pfx password is random and
never written down. Trust Gantry-msix-test.cer in LocalMachine\TrustedPeople on the test machine (admin), then
Add-AppxPackage the .msix. Never use -TestCert for a Store upload.
#>
param(
  [Parameter(Mandatory)][string]$Stage,
  [Parameter(Mandatory)][string]$Version,
  [Parameter(Mandatory)][string]$OutDir,
  [string]$IdentityName = 'Gantry.Test',
  [string]$Publisher = 'CN=Gantry Test',
  [string]$PublisherDisplayName = 'Gantry contributors',
  [switch]$TestCert)
$ErrorActionPreference = 'Stop'
$here = Join-Path $PSScriptRoot 'msix'

if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') { throw "version must be x.y.z: $Version" }
if ($IdentityName -notmatch '^[A-Za-z0-9.\-]{3,50}$') { throw "identity name must be 3-50 letters, digits, '.' or '-': $IdentityName" }
if ($Publisher -notmatch '^CN=') { throw "publisher must be a distinguished name starting CN= (Partner Center shows it): $Publisher" }
if (-not $PublisherDisplayName.Trim()) { throw 'publisher display name is empty' }
$isTestIdentity = $IdentityName -eq 'Gantry.Test'
if (-not $TestCert -and $isTestIdentity) { Write-Warning 'no Partner Center identity: this package is for sideload tests only (pass -IdentityName, -Publisher, -PublisherDisplayName)' }

# Only a Store build (-p:BastionStore=true: no in-app updater) goes into the package.
if (-not (Test-Path (Join-Path $Stage 'STORE-BUILD.txt'))) { throw "$Stage is not a Store build: publish with -p:BastionStore=true" }
if (-not (Test-Path (Join-Path $Stage 'Gantry.exe'))) { throw "no Gantry.exe in $Stage" }

function Find-SdkTool([string]$name) {
  $found = (Get-Command $name -ErrorAction SilentlyContinue).Source
  if ($found) { return $found }
  $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
  $found = Get-ChildItem $kits -Directory -ErrorAction SilentlyContinue | Where-Object Name -like '10.*' | Sort-Object { [version]$_.Name } -Descending |
    ForEach-Object { Join-Path $_.FullName "x64\$name" } | Where-Object { Test-Path $_ } | Select-Object -First 1
  if (-not $found) { throw "$name not found: install the Windows 10/11 SDK" }
  return $found
}
$makeappx = Find-SdkTool 'makeappx.exe'
$makepri = Find-SdkTool 'makepri.exe'

# The package layout: the staged files, the logos and the filled-in manifest. Nothing of the in-app updater ships.
$layout = Join-Path ([IO.Path]::GetTempPath()) ("gantry-msix-" + [guid]::NewGuid().ToString('N'))
$cert = $null
try {
  Copy-Item $Stage $layout -Recurse
  Remove-Item (Join-Path $layout 'update-apply.cmd') -ErrorAction SilentlyContinue
  Copy-Item (Join-Path $here 'Images') (Join-Path $layout 'Images') -Recurse
  if (-not (Test-Path (Join-Path $layout 'cli\bastion.exe'))) { throw 'cli\bastion.exe is missing from the stage' }
  $esc = { param($s) [Security.SecurityElement]::Escape($s) }
  (Get-Content (Join-Path $here 'AppxManifest.template.xml') -Raw).
    Replace('@IDENTITY_NAME@', (& $esc $IdentityName)).Replace('@PUBLISHER@', (& $esc $Publisher)).
    Replace('@PUBLISHER_DISPLAY_NAME@', (& $esc $PublisherDisplayName)).Replace('@VERSION@', "$Version.0") |
    Set-Content -Encoding utf8 (Join-Path $layout 'AppxManifest.xml')

  # resources.pri: the scaled logos plus the app's compiled XAML resources (Gantry.pri), which a packaged app reads from
  # resources.pri. An existing resources.pri from the publish is the app's own: index that one instead.
  $appPri = @('resources.pri', 'Gantry.pri') | Where-Object { Test-Path (Join-Path $layout $_) } | Select-Object -First 1
  if (-not $appPri) { throw "no Gantry.pri or resources.pri in $Stage (not a WinUI publish?)" }
  $priConfig = Join-Path ([IO.Path]::GetTempPath()) ("gantry-priconfig-" + [guid]::NewGuid().ToString('N') + '.xml')
  (Get-Content (Join-Path $here 'priconfig.xml') -Raw).Replace('@APP_PRI@', $appPri) | Set-Content -Encoding utf8 $priConfig
  $pri = Join-Path ([IO.Path]::GetTempPath()) ("gantry-resources-" + [guid]::NewGuid().ToString('N') + '.pri')
  & $makepri new /pr $layout /cf $priConfig /mn (Join-Path $layout 'AppxManifest.xml') /of $pri /o | Out-Host
  if ($LASTEXITCODE -ne 0) { throw "makepri failed ($LASTEXITCODE)" }
  Remove-Item $priConfig
  Move-Item $pri (Join-Path $layout 'resources.pri') -Force

  New-Item -ItemType Directory -Force $OutDir | Out-Null
  $out = (Resolve-Path $OutDir).Path
  $msix = Join-Path $out "Gantry-$Version-windows-x64.msix"
  Remove-Item $msix -ErrorAction SilentlyContinue
  & $makeappx pack /d $layout /p $msix /o | Out-Host
  if ($LASTEXITCODE -ne 0) { throw "makeappx failed ($LASTEXITCODE)" }

  if ($TestCert) {
    $signtool = Find-SdkTool 'signtool.exe'
    $cert = New-SelfSignedCertificate -Type Custom -Subject $Publisher -KeyUsage DigitalSignature -FriendlyName 'Gantry MSIX sideload test' `
      -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddDays(30) `
      -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    $pfx = Join-Path ([IO.Path]::GetTempPath()) ("gantry-msix-" + [guid]::NewGuid().ToString('N') + '.pfx')
    $bytes = [byte[]]::new(24); [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $password = ConvertTo-SecureString ([Convert]::ToBase64String($bytes)) -AsPlainText -Force
    try {
      Export-PfxCertificate -Cert $cert -FilePath $pfx -Password $password | Out-Null
      $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($password))
      & $signtool sign /fd SHA256 /f $pfx /p $plain $msix | Out-Null
      if ($LASTEXITCODE -ne 0) { throw "signtool failed ($LASTEXITCODE)" }
    } finally { Remove-Item $pfx -ErrorAction SilentlyContinue; $plain = $null }
    Export-Certificate -Cert $cert -FilePath (Join-Path $out 'Gantry-msix-test.cer') | Out-Null
    $files = @($msix, (Join-Path $out 'Gantry-msix-test.cer'))
  } else {
    # The Store upload: the unsigned .msix in a zip named .msixupload (Partner Center signs it).
    $upload = Join-Path $out "Gantry-$Version-windows-x64.msixupload"
    Remove-Item $upload -ErrorAction SilentlyContinue
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::Open($upload, [IO.Compression.ZipArchiveMode]::Create)
    try { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $msix, (Split-Path $msix -Leaf), [IO.Compression.CompressionLevel]::Optimal) }
    finally { $zip.Dispose() }
    $files = @($msix, $upload)
  }
  foreach ($f in $files) { "{0}  {1:N1} MB  sha256 {2}" -f (Split-Path $f -Leaf), ((Get-Item $f).Length / 1MB), (Get-FileHash $f -Algorithm SHA256).Hash }
} finally {
  if ($cert) { Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -ErrorAction SilentlyContinue }
  Remove-Item $layout -Recurse -Force -ErrorAction SilentlyContinue
}
