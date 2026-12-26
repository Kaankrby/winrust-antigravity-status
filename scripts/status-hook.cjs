'use strict';

const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawn } = require('node:child_process');
const {
  applyHookEvent,
  pruneSessions,
  parseIni,
  readUserOptions,
  renderIni,
  withFileLock,
  writeFileSafe,
} = require('./state.cjs');

function isPidAlive(pid) {
  if (!Number.isInteger(pid) || pid <= 0) return false;
  try {
    process.kill(pid, 0);
    return true;
  } catch (err) {
    return Boolean(err && err.code === 'EPERM');
  }
}

function readJsonSafe(filePath, fallback) {
  try {
    const raw = fs.readFileSync(filePath, 'utf8');
    const parsed = JSON.parse(raw);
    return parsed && typeof parsed === 'object' ? parsed : fallback;
  } catch (_) {
    return fallback;
  }
}

function readTextSafe(filePath) {
  try {
    return fs.readFileSync(filePath, 'utf8');
  } catch (_) {
    return '';
  }
}

function ensureHeartbeat(stateDir, iniPath) {
  if (process.env.WINRUST_AGY_NO_HEARTBEAT === '1') return;
  const pidPath = path.join(stateDir, 'heartbeat.pid');
  try {
    const existingPid = Number(readTextSafe(pidPath).trim());
    if (isPidAlive(existingPid)) return;
  } catch (_) {}

  const scriptPath = path.join(__dirname, 'heartbeat.cjs');
  if (!fs.existsSync(scriptPath)) return;

  const child = spawn(
    process.execPath,
    [scriptPath, '--state-dir', stateDir, '--ini', iniPath],
    {
      detached: true,
      stdio: 'ignore',
      windowsHide: true,
    }
  );
  child.unref();
}

function ensureTrayHelper(stateDir, iniPath) {
  if (process.env.WINRUST_AGY_NO_HEARTBEAT === '1' || process.env.WINRUST_AGY_NO_TRAY === '1') return;
  const trayExe = path.join(__dirname, '..', 'bin', 'antigravity-status-tray.exe');
  if (!fs.existsSync(trayExe)) return;

  const pidPath = path.join(stateDir, 'tray.pid');
  try {
    const existingPid = Number(readTextSafe(pidPath).trim());
    if (isPidAlive(existingPid)) return;
  } catch (_) {}

  const child = spawn(
    trayExe,
    ['--state-dir', stateDir, '--ini', iniPath, '--auto-exit'],
    {
      detached: true,
      stdio: 'ignore',
      windowsHide: true,
    }
  );
  child.unref();
}

function main() {
  let eventName = process.argv[2] || '';
  try {
    let raw = '';
    try {
      raw = fs.readFileSync(0, 'utf8');
    } catch (_) {}

    let payload = {};
    if (raw && raw.trim()) {
      try {
        const parsed = JSON.parse(raw);
        if (parsed && typeof parsed === 'object') payload = parsed;
      } catch (_) {}
    }

    if (typeof payload.hookEventName === 'string' && payload.hookEventName.trim()) {
      eventName = payload.hookEventName.trim();
    }

    const appData = process.env.APPDATA;
    if (appData) {
      const modsDir = path.join(appData, 'WinRust', 'mods');
      const iniPath = path.join(modsDir, 'settings', 'antigravity-status.ini');
      const rhaiPath = path.join(modsDir, 'antigravity-status.rhai');

      if (fs.existsSync(iniPath) || fs.existsSync(rhaiPath)) {
        const stateDir =
          process.env.WINRUST_AGY_STATE_DIR ||
          process.env.PLUGIN_DATA ||
          path.join(process.env.LOCALAPPDATA || os.tmpdir(), 'winrust-antigravity-status');
        const statePath = path.join(stateDir, 'state.json');
        const lockPath = path.join(stateDir, 'state.lock');
        const nowSec = Math.floor(Date.now() / 1000);

        withFileLock(lockPath, () => {
          const store = readJsonSafe(statePath, { sessions: {} });
          const existingIni = readTextSafe(iniPath);
          const opts = readUserOptions(parseIni(existingIni));
          applyHookEvent(store, eventName, payload, nowSec);
          pruneSessions(store, nowSec, opts);
          writeFileSafe(statePath, JSON.stringify(store));
          writeFileSafe(iniPath, renderIni(existingIni, store, nowSec, undefined, { antigravityRunning: true }));
        });

        ensureHeartbeat(stateDir, iniPath);
        ensureTrayHelper(stateDir, iniPath);
      }
    }
  } catch (_) {
    // Status updates must never interrupt or fail Antigravity.
  }

  if (eventName === 'Stop') {
    process.stdout.write('{"decision":"stop"}\n');
  } else {
    process.stdout.write('{}\n');
  }
}

main();
