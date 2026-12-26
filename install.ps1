$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$WinRustMods = Join-Path $env:APPDATA 'WinRust\mods'
$WinRustSettings = Join-Path $WinRustMods 'settings'
$PluginDir = Join-Path $env:USERPROFILE '.gemini\config\plugins\winrust-antigravity-status'
$PluginScripts = Join-Path $PluginDir 'scripts'
$PluginTray = Join-Path $PluginDir 'tray'
$PluginBin = Join-Path $PluginDir 'bin'

New-Item -ItemType Directory -Force -Path $WinRustMods, $WinRustSettings, $PluginDir, $PluginScripts, $PluginTray, $PluginBin | Out-Null

# 0. Stop running tray helper before replacing/recompiling its exe
$OldProcs = Get-Process -Name 'antigravity-status-tray' -ErrorAction SilentlyContinue
if ($OldProcs) {
    $OldProcs | Stop-Process -Force -ErrorAction SilentlyContinue
    $OldProcs | Wait-Process -Timeout 5 -ErrorAction SilentlyContinue
}
Start-Sleep -Milliseconds 300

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

# 3. Copy and compile native Windows tray/popup helper (strict C# 5.0 via built-in csc.exe)
$TraySrcLocal = Join-Path $RepoRoot 'tray\AntigravityStatusTray.cs'
$TraySrcDst = Join-Path $PluginTray 'AntigravityStatusTray.cs'
$TrayExe = Join-Path $PluginBin 'antigravity-status-tray.exe'
Copy-Item -Path $TraySrcLocal -Destination $TraySrcDst -Force

$Csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $Csc)) {
    throw "Built-in C# compiler not found at $Csc"
}

$TrayExeTmp = "$TrayExe.new"
if (Test-Path $TrayExeTmp) { Remove-Item $TrayExeTmp -Force -ErrorAction SilentlyContinue }
$CscOut = & $Csc /target:winexe /optimize+ /nologo /utf8output /codepage:65001 `
    "/out:$TrayExeTmp" `
    /r:System.Windows.Forms.dll `
    /r:System.Drawing.dll `
    /r:System.Web.Extensions.dll `
    $TraySrcDst 2>&1
$CscCode = $LASTEXITCODE
if ($CscOut) { Write-Host ($CscOut -join "`n") }
if ($CscCode -ne 0) {
    throw "csc.exe failed with exit code $CscCode"
}
$OldProcs2 = Get-Process -Name 'antigravity-status-tray' -ErrorAction SilentlyContinue
if ($OldProcs2) {
    $OldProcs2 | Stop-Process -Force -ErrorAction SilentlyContinue
    $OldProcs2 | Wait-Process -Timeout 5 -ErrorAction SilentlyContinue
}
Move-Item -Path $TrayExeTmp -Destination $TrayExe -Force

Write-Host "Installed WinRust mod -> $ModDst"
Write-Host "Installed Antigravity plugin -> $PluginDir"
Write-Host "Compiled tray helper -> $TrayExe"

# 4. Validate mod syntax with rs-launcher if installed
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

# 5. Launch tray helper detached so the icon appears immediately
$PluginDataDir = Join-Path $env:USERPROFILE '.gemini\antigravity\plugin_data\winrust-antigravity-status'
$TrayArgs = @('--ini', "`"$IniDst`"", '--auto-exit')
if (Test-Path $PluginDataDir) {
    $TrayArgs = @('--state-dir', "`"$PluginDataDir`"") + $TrayArgs
}
Start-Process -FilePath $TrayExe -ArgumentList $TrayArgs -WindowStyle Hidden
Write-Host "Started tray helper."
