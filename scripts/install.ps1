<#
Installs Gantry for Windows from the latest GitHub release (or -Version), per user, without admin rights:

  irm https://github.com/SealedDream/gantry/releases/latest/download/install.ps1 | iex

With options:

  & ([scriptblock]::Create((irm https://github.com/SealedDream/gantry/releases/latest/download/install.ps1))) -Version 0.2.0 -AllUsers

Downloads the setup and SHA256SUMS from the release, checks the setup's SHA-256 (any mismatch or missing line stops
here, nothing runs), then runs the setup silently
(with /LOG; its TMP/TEMP is a folder under %LOCALAPPDATA%\Gantry\setup-tmp). When the setup cannot run there (a restricted PC:
it exits 1 or Windows refuses to start it) the per-user install falls back to the release zip, checked the same way, in the
setup's folder with its Start menu entry. -AllUsers installs to Program Files and asks for admin rights.
Works on Windows PowerShell 5.1 and PowerShell 7. The setup is unsigned, so this is the same file the release page
offers, checked against the release's SHA256SUMS. -ApiUrl is for tests (a local server standing in for GitHub).
#>
param(
    [string]$Version = $env:BASTION_VERSION,
    [switch]$AllUsers,
    [string]$ApiUrl = ''
)

function Install-Gantry {
    param([string]$Version, [switch]$AllUsers, [string]$ApiUrl)
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest on 5.1 is many times slower with the progress bar
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'Gantry needs 64-bit Windows.' }
    if ($PSVersionTable.PSVersion.Major -lt 6) {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    }
    $repo = 'SealedDream/gantry'
    if (-not $ApiUrl) {
        $ApiUrl = if ($Version) { "https://api.github.com/repos/$repo/releases/tags/v$($Version.TrimStart('v'))" }
                  else { "https://api.github.com/repos/$repo/releases/latest" }
    }
    $headers = @{ 'User-Agent' = 'gantry-install'; 'Accept' = 'application/vnd.github+json' }
    try { $release = Invoke-RestMethod -Uri $ApiUrl -Headers $headers -UseBasicParsing }
    catch { throw "Cannot read the release ($ApiUrl): $($_.Exception.Message)" }

    $setup = @($release.assets | Where-Object { $_.name -match '^Gantry-[0-9]+\.[0-9]+\.[0-9]+-windows-x64-setup\.exe$' })
    $zipAsset = @($release.assets | Where-Object { $_.name -eq 'Gantry-windows-x64.zip' })
    $sums = @($release.assets | Where-Object { $_.name -eq 'SHA256SUMS' })
    if ($setup.Count -ne 1) { throw "Release $($release.tag_name) has no single Windows setup asset." }
    if ($sums.Count -ne 1) { throw "Release $($release.tag_name) has no SHA256SUMS; not installing an unchecked file." }
    $setup = $setup[0]; $sums = $sums[0]
    Write-Host "Gantry $($release.tag_name): $($setup.name)"

    # Not %TEMP%: on the owner's restricted laptop setup exited 1 there (Inno could not start its extracted helper), while
    # the zip install worked. Setup's own TMP/TEMP point here too; the folder is removed afterwards.
    $work = Join-Path $env:LOCALAPPDATA 'Gantry\setup-tmp'
    $dir = Join-Path $work ([guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory (Join-Path $dir 'tmp') -Force | Out-Null
    $oldTmp = $env:TMP; $oldTemp = $env:TEMP
    try {
        $exe = Join-Path $dir $setup.name
        $sumFile = Join-Path $dir 'SHA256SUMS'
        Invoke-WebRequest -Uri $sums.browser_download_url -OutFile $sumFile -Headers $headers -UseBasicParsing
        $got = Get-CheckedFile $setup $exe $sumFile $headers

        $setupArgs = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', $(if ($AllUsers) { '/ALLUSERS' } else { '/CURRENTUSER' }))
        $log = Join-Path $dir 'setup.log'
        $setupArgs += "/LOG=`"$log`""
        Write-Host $(if ($AllUsers) { 'Installing for all users (admin prompt)...' } else { 'Installing for this user...' })
        $env:TMP = $env:TEMP = Join-Path $dir 'tmp'
        $failure = $null
        $exitCode = $null   # set only when the setup started and ended
        try {
            $p = if ($AllUsers) { Start-Process $exe -ArgumentList $setupArgs -Verb RunAs -Wait -PassThru }
                 else { Start-Process $exe -ArgumentList $setupArgs -Wait -PassThru }
            $exitCode = $p.ExitCode
            if ($exitCode -ne 0) { $failure = "Setup failed (exit code $exitCode)." }
        } catch {
            # Setup did not start. On 5.1 Start-Process throws an InvalidOperationException, with or without an inner
            # Win32Exception (a policy refusal can come either way), so any start failure counts as refused: no zip.
            Write-Host (Get-StartFailure $_.Exception $exe)
            $why = if ($_.Exception.Message -match 'cancel') { 'the Windows security prompt was cancelled' } else { $_.Exception.Message }
            $failure = "Windows did not let this script start the setup ($why)."
        } finally { $env:TMP = $oldTmp; $env:TEMP = $oldTemp }
        if (-not $failure) { Write-Host 'Gantry is installed. Start it from the Start menu.'; return }

        Write-Host $failure
        if (Test-Path $log) { Write-Host 'Last lines of the setup log:'; Get-Content $log -Tail 15 | ForEach-Object { Write-Host "  $_" } }
        # The zip only when setup started and exited 1 (Inno: it could not initialise, e.g. its helper failed in a restricted
        # temp folder), per user. Never when Windows refused to start it (ASR, App Control, AppLocker, SRP): that would go
        # around the control. Then, and for all users, the checked setup is kept in Downloads, where running it lets
        # Windows ask (SmartScreen) or explain the block.
        if ($AllUsers -or $exitCode -ne 1 -or $zipAsset.Count -ne 1) {
            $kept = Save-CheckedSetup $exe
            throw "$failure The checked setup (SHA-256 $got) is saved as $kept; run it from File Explorer."
        }
        Write-Host 'Installing from the release zip instead...'
        Install-FromZip $zipAsset[0] $dir $sumFile $headers
    } finally {
        Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item $work -ErrorAction SilentlyContinue   # only when empty
    }
}

# Downloads a release asset to $Path and checks it against SHA256SUMS; any mismatch or missing line stops here.
function Get-CheckedFile($Asset, [string]$Path, [string]$SumFile, $Headers) {
    Invoke-WebRequest -Uri $Asset.browser_download_url -OutFile $Path -Headers $Headers -UseBasicParsing
    # Lines are "<sha256>  <name>" (sha256sum format; a leading * marks binary mode).
    $want = @(Get-Content $SumFile | ForEach-Object {
        if ($_ -match '^\s*([0-9A-Fa-f]{64})\s+\*?(.+?)\s*$' -and $Matches[2] -eq $Asset.name) { $Matches[1].ToLowerInvariant() }
    })
    if ($want.Count -ne 1) { throw "SHA256SUMS has no single line for $($Asset.name); not installing." }
    $got = (Get-FileHash $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($got -ne $want[0]) { throw "SHA-256 mismatch for $($Asset.name) (expected $($want[0]), got $got); not installing." }
    Write-Host "SHA-256 OK: $($Asset.name)"
    return $got
}

# The folder a per-user setup install recorded (keep the key in step with Bastion.iss AppId), else the setup's default.
function Get-UserInstallDir {
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6BE06FEF-6E7A-4A54-B5EF-F8A42FFE6D73}_is1'
    $dir = (Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue).'Inno Setup: App Path'
    if ($dir) { return $dir }
    return (Join-Path $env:LOCALAPPDATA 'Programs\Gantry')
}

# V13-INSTALLER fallback when setup cannot run: the checked release zip (the portable build Check for Updates also uses)
# into the setup's per-user folder, plus the setup's Start menu entry. No uninstaller: delete the folder and the entry.
function Install-FromZip($Asset, [string]$Dir, [string]$SumFile, $Headers) {
    $zip = Join-Path $Dir $Asset.name
    [void](Get-CheckedFile $Asset $zip $SumFile $Headers)
    $target = Get-UserInstallDir
    if (Get-Process Gantry -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($target, 'OrdinalIgnoreCase') }) {
        throw "Gantry is running from $target; close it and run this again."
    }
    $staging = Join-Path $Dir 'files'
    Expand-Archive -LiteralPath $zip -DestinationPath $staging -Force
    if (-not (Test-Path (Join-Path $staging 'Gantry.exe'))) { throw "$($Asset.name) does not contain Gantry.exe; not installing." }
    New-Item -ItemType Directory $target -Force | Out-Null
    Copy-Item (Join-Path $staging '*') $target -Recurse -Force
    $group = Join-Path ([Environment]::GetFolderPath('Programs')) 'Gantry Terminal'
    New-Item -ItemType Directory $group -Force | Out-Null
    $lnk = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $group 'Gantry Terminal.lnk'))
    $lnk.TargetPath = Join-Path $target 'Gantry.exe'
    $lnk.WorkingDirectory = $target
    $lnk.Description = 'Remote connections: SSH, RDP, VNC, web'
    $lnk.Save()
    Write-Host "Gantry is installed in $target (from the zip; no Settings > Apps entry). Start it from the Start menu."
}

# V13-INSTALLER: one line per fact about a refused start, printed locally only (nothing is sent anywhere).
function Get-StartFailure([Exception]$Err, [string]$Exe) {
    $lines = @()
    for ($e = $Err; $e; $e = $e.InnerException) {
        $code = if ($e -is [System.ComponentModel.Win32Exception]) { " win32=$($e.NativeErrorCode)" } else { '' }
        $lines += "diag: $($e.GetType().FullName) hresult=0x$($e.HResult.ToString('X8'))$code : $($e.Message)"
    }
    $lines += "diag: setup=$Exe temp=$([IO.Path]::GetTempPath()) ps=$($PSVersionTable.PSVersion) lang=$($ExecutionContext.SessionState.LanguageMode)"
    $lines += "diag: zone=$((Get-Content -LiteralPath $Exe -Stream Zone.Identifier -ErrorAction SilentlyContinue) -join ' ') signature=$((Get-AuthenticodeSignature -LiteralPath $Exe).Status)"
    try {
        $mp = Get-MpPreference -ErrorAction Stop
        $ids = @($mp.AttackSurfaceReductionRules_Ids | Where-Object { $_ }); $acts = @($mp.AttackSurfaceReductionRules_Actions)
        $asr = for ($i = 0; $i -lt $ids.Count; $i++) { "$($ids[$i])=$(if ($i -lt $acts.Count) { $acts[$i] })" }
        if (-not $asr) { $asr = 'none' }
        $lines += "diag: defender CFA=$($mp.EnableControlledFolderAccess) ASR=$($asr -join ',')"
    } catch { $lines += "diag: defender settings not readable: $($_.Exception.Message)" }
    $since = (Get-Date).AddMinutes(-5)
    foreach ($q in @(@{ LogName = 'Microsoft-Windows-Windows Defender/Operational'; Id = 1121, 1123, 1126 },
                     @{ LogName = 'Microsoft-Windows-CodeIntegrity/Operational'; Id = 3033, 3077 },
                     @{ LogName = 'Microsoft-Windows-AppLocker/EXE and DLL'; Id = 8004 })) {
        try {
            Get-WinEvent -FilterHashtable ($q + @{ StartTime = $since }) -MaxEvents 3 -ErrorAction Stop |
                ForEach-Object { $lines += "diag: event $($_.LogName) $($_.Id): $(($_.Message -split "`n")[0].Trim())" }
        } catch { }
    }
    return ($lines -join [Environment]::NewLine)
}

# The user's Downloads folder (where a browser would have put the setup), else the profile folder.
function Save-CheckedSetup([string]$Exe) {
    $downloads = try { (New-Object -ComObject Shell.Application).NameSpace('shell:Downloads').Self.Path } catch { $null }
    if (-not $downloads -or -not (Test-Path -PathType Container $downloads)) { $downloads = $env:USERPROFILE }
    $target = Join-Path $downloads (Split-Path $Exe -Leaf)
    Copy-Item -LiteralPath $Exe -Destination $target -Force
    # Mark it as downloaded from the internet, as a browser would, so Windows checks it (SmartScreen) when it is run.
    Set-Content -LiteralPath $target -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3" -ErrorAction SilentlyContinue
    return $target
}

Install-Gantry -Version $Version -AllUsers:$AllUsers -ApiUrl $ApiUrl
