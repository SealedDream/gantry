# Core cache for PR test builds (V13-CORE-CACHE). Dot-sourced by build-core.ps1.
# A cache entry holds the native core outputs of one exact set of inputs:
#   <root>\<key>\files\...       the outputs, at their paths relative to the repo
#   <root>\<key>\manifest.json   key inputs, each file's size and SHA-256
# Entries are written to <root>\.tmp-<guid> and renamed into place, so a reader never sees a half-copied entry.
# On reuse every file is hashed again; any mismatch or missing file means a normal build.

$script:CoreCacheFormat = 2
$script:CoreCacheTrees = @('core', 'core-cabi', 'core-ffi', 'rdp-ffi', 'plugin-host')
$script:CoreCacheScripts = @('apps/windows/build-core.ps1', 'apps/windows/core-cache.ps1')

function Get-CoreCacheKey {
    # Returns @{ Key; Inputs } or $null with a reason in $Reason when the inputs cannot be pinned (dirty tree, no git).
    param([Parameter(Mandatory)][string]$Repo, [Parameter(Mandatory)][hashtable]$Flags, [ref]$Reason, [string]$Vendor)
    $git = Get-Command git -ErrorAction SilentlyContinue
    if (-not $git) { $Reason.Value = 'git not found'; return $null }
    $paths = $script:CoreCacheTrees + $script:CoreCacheScripts + @('rust-toolchain', 'rust-toolchain.toml')
    $dirty = & git -C $Repo status --porcelain --untracked-files=all -- @paths 2>$null
    if ($LASTEXITCODE -ne 0) { $Reason.Value = 'git status failed'; return $null }
    if ($dirty) { $Reason.Value = 'core inputs have uncommitted changes'; return $null }
    $inputs = [ordered]@{ format = $script:CoreCacheFormat }
    foreach ($p in $paths) {
        $tree = & git -C $Repo rev-parse --verify --quiet "HEAD:$p" 2>$null
        $inputs["tree:$p"] = if ($LASTEXITCODE -eq 0) { "$tree".Trim() } else { 'absent' }
    }
    foreach ($tool in 'rustc', 'cargo') {
        $v = & $tool -vV 2>$null
        if ($LASTEXITCODE -ne 0 -or -not $v) { $Reason.Value = "$tool -vV failed"; return $null }
        $inputs[$tool] = ($v -join "`n").Trim()
    }
    # Cargo config outside git (user and repo .cargo\config*) and, for vendored builds, the vendored crates' checksums.
    $cargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } elseif ($env:USERPROFILE) { Join-Path $env:USERPROFILE '.cargo' } else { Join-Path $HOME '.cargo' }
    # Keyed by a label, not the full path, so builders with different user or checkout paths share entries.
    foreach ($place in @(@('cargo-home', $cargoHome), @('repo/.cargo', (Join-Path $Repo '.cargo')))) {
        foreach ($cfg in @(Get-ChildItem -LiteralPath $place[1] -Filter 'config*' -File -ErrorAction SilentlyContinue | Sort-Object Name)) {
            $inputs["cargo-config:$($place[0])/$($cfg.Name)"] = Get-CoreCacheFileHash $cfg.FullName
        }
    }
    if ($Vendor) {
        if (-not (Test-Path -LiteralPath $Vendor -PathType Container)) { $Reason.Value = "vendor dir $Vendor not found"; return $null }
        $sums = @(Get-ChildItem -LiteralPath $Vendor -Directory | Sort-Object Name | ForEach-Object {
            $c = Join-Path $_.FullName '.cargo-checksum.json'
            if (Test-Path -LiteralPath $c) { "$($_.Name)=$(Get-CoreCacheFileHash $c)" } else { "$($_.Name)=none" } })
        $inputs['vendor'] = Get-CoreCacheTextHash ($sums -join "`n")
    }
    foreach ($name in ($Flags.Keys | Sort-Object)) { $inputs["flag:$name"] = "$($Flags[$name])" }
    # Environment that changes code generation.
    foreach ($e in 'RUSTFLAGS', 'CARGO_ENCODED_RUSTFLAGS', 'CARGO_BUILD_TARGET', 'CARGO_PROFILE_RELEASE_LTO', 'CARGO_PROFILE_RELEASE_CODEGEN_UNITS', 'CARGO_PROFILE_RELEASE_DEBUG', 'CARGO_PROFILE_RELEASE_OPT_LEVEL') {
        $inputs["env:$e"] = [Environment]::GetEnvironmentVariable($e)
    }
    $text = ($inputs.Keys | ForEach-Object { "$_=$($inputs[$_])" }) -join "`n"
    return @{ Key = (Get-CoreCacheTextHash $text); Inputs = $inputs }
}

function Get-CoreCacheTextHash([string]$Text) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return -join ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text)) | ForEach-Object { $_.ToString('x2') }) } finally { $sha.Dispose() }
}

function Get-CoreCacheFileHash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

function Restore-CoreCache {
    # Copies a verified entry's files into $Repo. Returns $true only when every file was present and matched its hash.
    # -Inputs (the key's inputs) adds the reason to a miss: which inputs differ from the nearest cached entry.
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$Key, [Parameter(Mandatory)][string]$Repo, [Parameter(Mandatory)][string[]]$Expected, $Inputs)
    $entry = Join-Path $Root $Key
    $manifestPath = Join-Path $entry 'manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        $why = if ($Inputs) { Get-CoreCacheMissReason -Root $Root -Inputs $Inputs } else { 'no entry for this key' }
        Write-Host "core cache: MISS $Key ($why)"; return $false
    }
    try { $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json } catch { Write-Host "core cache: unreadable manifest, building"; return $false }
    if ($manifest.key -ne $Key -or $manifest.format -ne $script:CoreCacheFormat) { Write-Host 'core cache: manifest does not match the key, building'; return $false }
    $listed = @($manifest.files | ForEach-Object { $_.path })
    foreach ($e in $Expected) { if ($listed -notcontains $e) { Write-Host "core cache: entry lacks $e, building"; return $false } }
    # Verify into a private staging folder first, then copy the verified bytes; the share is never trusted after the check.
    $stage = Join-Path ([IO.Path]::GetTempPath()) ("core-cache-" + [guid]::NewGuid())
    try {
      try {
        foreach ($f in $manifest.files) {
            if ($f.path -match '(^|[\\/])\.\.([\\/]|$)' -or [IO.Path]::IsPathRooted($f.path)) { Write-Host "core cache: bad path $($f.path), building"; return $false }
            $src = Join-Path (Join-Path $entry 'files') $f.path
            if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { Write-Host "core cache: $($f.path) missing, building"; return $false }
            $tmp = Join-Path $stage $f.path
            New-Item -ItemType Directory -Force (Split-Path $tmp -Parent) | Out-Null
            Copy-Item -LiteralPath $src $tmp -Force
            if ((Get-CoreCacheFileHash $tmp) -ne $f.sha256) { Write-Host "core cache: hash mismatch on $($f.path), building"; return $false }
        }
      } catch { Write-Host "core cache: reading the entry failed ($($_.Exception.Message)), building"; return $false }
        # A failure part way through (locked file, full disk) means a normal build, never a failed one: the build
        # overwrites every output, so partly restored files are replaced.
        try {
        foreach ($f in $manifest.files) {
            $dst = Join-Path $Repo $f.path
            New-Item -ItemType Directory -Force (Split-Path $dst -Parent) | Out-Null
            Copy-Item -LiteralPath (Join-Path $stage $f.path) $dst -Force
            (Get-Item -LiteralPath $dst).LastWriteTime = Get-Date
        }
        } catch { Write-Host "core cache: restore failed ($($_.Exception.Message)), building"; return $false }
        Write-Host "core cache: HIT $Key ($($manifest.files.Count) files verified, built $($manifest.created) on $($manifest.host))"
        return $true
    } finally {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$script:CoreCacheNearestScan = 50   # newest entries compared when explaining a miss

function Get-CoreCacheMissReason {
    # Names the inputs that differ between $Inputs and the nearest entry (fewest differing inputs) among the newest
    # entries, e.g. "nearest 1d3aaafabd (WIN11-BUILD 2026-12-03T15:55:13Z) differs in: tree:core, tree:core-ffi".
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)]$Inputs)
    try {
        $mine = @{}; foreach ($n in $Inputs.Keys) { $mine[$n] = "$($Inputs[$n])" }
        $best = $null; $bestDiff = $null
        $dirs = @(Get-ChildItem -LiteralPath $Root -Directory -ErrorAction Stop | Where-Object { $_.Name -notlike '.tmp-*' } |
            Sort-Object LastWriteTime -Descending | Select-Object -First $script:CoreCacheNearestScan)
        foreach ($d in $dirs) {
            $m = Join-Path $d.FullName 'manifest.json'
            if (-not (Test-Path -LiteralPath $m -PathType Leaf)) { continue }
            $j = Get-Content -LiteralPath $m -Raw | ConvertFrom-Json
            $theirs = @{}; foreach ($pr in $j.inputs.PSObject.Properties) { $theirs[$pr.Name] = "$($pr.Value)" }
            $diff = @(@($mine.Keys) + @($theirs.Keys) | Sort-Object -Unique | Where-Object { $mine[$_] -ne $theirs[$_] })
            if ($null -eq $bestDiff -or $diff.Count -lt $bestDiff.Count) { $best = $j; $bestDiff = $diff }
        }
        if (-not $best) { return 'cache is empty' }
        return "nearest $("$($best.key)".Substring(0, 10)) ($($best.host) $($best.created)) differs in: $($bestDiff -join ', ')"
    } catch { return "no reason: $($_.Exception.Message)" }
}

function Save-CoreCache {
    # Writes an entry atomically. Never fails the build: a save problem is reported and ignored.
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$Key, [Parameter(Mandatory)]$Inputs, [Parameter(Mandatory)][string]$Repo, [Parameter(Mandatory)][string[]]$Files)
    $entry = Join-Path $Root $Key
    if (Test-Path -LiteralPath (Join-Path $entry 'manifest.json')) { Write-Host 'core cache: entry already present'; return }
    $tmp = Join-Path $Root (".tmp-" + [guid]::NewGuid())
    try {
        New-Item -ItemType Directory -Force (Join-Path $tmp 'files') | Out-Null
        $list = @()
        foreach ($p in $Files) {
            $src = Join-Path $Repo $p
            $dst = Join-Path (Join-Path $tmp 'files') $p
            New-Item -ItemType Directory -Force (Split-Path $dst -Parent) | Out-Null
            Copy-Item -LiteralPath $src $dst -Force
            $hash = Get-CoreCacheFileHash $src
            if ((Get-CoreCacheFileHash $dst) -ne $hash) { throw "copy of $p did not verify" }
            $list += [ordered]@{ path = $p; size = (Get-Item -LiteralPath $src).Length; sha256 = $hash }
        }
        $manifest = [ordered]@{ format = $script:CoreCacheFormat; key = $Key; created = (Get-Date).ToUniversalTime().ToString('s') + 'Z'; host = $env:COMPUTERNAME; inputs = $Inputs; files = $list }
        # The manifest is written last: an entry without it is never used.
        $manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $tmp 'manifest.json') -Encoding utf8
        try { Rename-Item -LiteralPath $tmp -NewName $Key -ErrorAction Stop; $tmp = $null; Write-Host "core cache: saved $Key" }
        catch { Write-Host "core cache: another build saved $Key first" }
    } catch {
        Write-Warning "core cache: not saved ($($_.Exception.Message))"
    } finally {
        if ($tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
    }
}
