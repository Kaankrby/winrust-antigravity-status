$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$WinRustMods = Join-Path $env:APPDATA 'WinRust\mods'
$WinRustSettings = Join-Path $WinRustMods 'settings'
$PluginDir = Join-Path $env:USERPROFILE '.gemini\config\plugins\winrust-antigravity-status'
$PluginScripts = Join-Path $PluginDir 'scripts'

New-Item -ItemType Directory -Force -Path $WinRustMods, $WinRustSettings, $PluginDir, $PluginScripts | Out-Null

# 1. Install WinRust mod (preserve UTF-8 without BOM + LF)
$ModSrc = Join-Path $RepoRoot 'mods\antigravity-status.rhai'
$ModDst = Join-Path $WinRustMods 'antigravity-status.rhai'
Copy-Item -Path $ModSrc -Destination $ModDst -Force

# Create initial settings file only if it does not already exist
$IniDst = Join-Path $WinRustSettings 'antigravity-status.ini'
if (-not (Test-Path $IniDst)) {
    $InitialIni = "# antigravity-status: written by the winrust-antigravity-status plugin (optional: prefix, idle_minutes)`nstatus = `nuntil = `n"
    [System.IO.File]::WriteAllText($IniDst, $InitialIni, [System.Text.UTF8Encoding]::new($false))
}

# 2. Install Antigravity native plugin
foreach ($File in @('plugin.json', 'hooks.json', 'README.md')) {
    Copy-Item -Path (Join-Path $RepoRoot $File) -Destination (Join-Path $PluginDir $File) -Force
}
foreach ($Script in @('state.cjs', 'status-hook.cjs', 'heartbeat.cjs')) {
    Copy-Item -Path (Join-Path $RepoRoot "scripts\$Script") -Destination (Join-Path $PluginScripts $Script) -Force
}

Write-Host "Installed WinRust mod -> $ModDst"
Write-Host "Installed Antigravity plugin -> $PluginDir"

# 3. Validate mod syntax with rs-launcher if installed
$Launcher = 'C:\Program Files\rs-search\rs-launcher.exe'
if (Test-Path $Launcher) {
    $TmpOut = [System.IO.Path]::GetTempFileName()
    $TmpErr = [System.IO.Path]::GetTempFileName()
    try {
        $Proc = Start-Process -FilePath $Launcher `
            -ArgumentList @('--check', "`"$ModDst`"") `
            -Wait -PassThru -NoNewWindow `
            -RedirectStandardOutput $TmpOut `
            -RedirectStandardError $TmpErr
        $CheckOut = (Get-Content $TmpOut -Raw -ErrorAction SilentlyContinue)
        $CheckErr = (Get-Content $TmpErr -Raw -ErrorAction SilentlyContinue)
        if ($CheckOut) { Write-Host $CheckOut.TrimEnd() }
        if ($CheckErr) { Write-Host $CheckErr.TrimEnd() }
        if ($Proc.ExitCode -ne 0) {
            throw "rs-launcher --check failed with exit code $($Proc.ExitCode)"
        }
    } finally {
        Remove-Item -Path $TmpOut, $TmpErr -Force -ErrorAction SilentlyContinue
    }
}
