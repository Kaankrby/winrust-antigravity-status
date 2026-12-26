'use strict';

const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const {
  pruneSessions,
  parseIni,
  readUserOptions,
  renderIni,
  withFileLock,
  writeFileSafe,
} = require('./state.cjs');

const INTERVAL_MS = 25_000;
const ALIVE_RE = /"(antigravity|language_server|agy)\.exe"/i;

function parseArgs(argv) {
  let stateDir =
    process.env.WINRUST_AGY_STATE_DIR ||
    process.env.PLUGIN_DATA ||
    path.join(process.env.LOCALAPPDATA || os.tmpdir(), 'winrust-antigravity-status');
  let iniPath = process.env.APPDATA
    ? path.join(process.env.APPDATA, 'WinRust', 'mods', 'settings', 'antigravity-status.ini')
    : '';

  for (let i = 0; i < argv.length; i++) {
    if (argv[i] === '--state-dir' && argv[i + 1]) {
      stateDir = argv[++i];
    } else if (argv[i] === '--ini' && argv[i + 1]) {
      iniPath = argv[++i];
    }
  }

  return { stateDir, iniPath };
}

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

function isAntigravityRunning() {
  try {
    const out = execFileSync('tasklist', ['/NH', '/FO', 'CSV'], {
      encoding: 'utf8',
      windowsHide: true,
      timeout: 3000,
    });
    return ALIVE_RE.test(out);
  } catch (_) {
    return true;
  }
}

function main() {
  const { stateDir, iniPath } = parseArgs(process.argv.slice(2));
  if (!iniPath) process.exit(0);

  const pidPath = path.join(stateDir, 'heartbeat.pid');
  const statePath = path.join(stateDir, 'state.json');
  const lockPath = path.join(stateDir, 'state.lock');

  try {
    fs.mkdirSync(stateDir, { recursive: true });
    const existingPid = Number(readTextSafe(pidPath).trim());
    if (existingPid !== process.pid && isPidAlive(existingPid)) {
      process.exit(0);
    }
    writeFileSafe(pidPath, `${process.pid}\n`);
  } catch (_) {
    process.exit(0);
  }

  const cleanupPid = () => {
    try {
      const current = Number(readTextSafe(pidPath).trim());
      if (current === process.pid) {
        fs.unlinkSync(pidPath);
      }
    } catch (_) {}
  };

  process.on('exit', cleanupPid);
  process.on('SIGINT', () => { cleanupPid(); process.exit(0); });
  process.on('SIGTERM', () => { cleanupPid(); process.exit(0); });

  const tick = () => {
    let shouldExit = false;
    try {
      const alive = isAntigravityRunning();
      const nowSec = Math.floor(Date.now() / 1000);

      shouldExit = withFileLock(lockPath, () => {
        const store = readJsonSafe(statePath, { sessions: {} });
        if (!store.sessions || typeof store.sessions !== 'object') {
          store.sessions = {};
        }
        const existingIni = readTextSafe(iniPath);
        const opts = readUserOptions(parseIni(existingIni));

        if (!alive) {
          store.sessions = {};
          writeFileSafe(statePath, JSON.stringify(store));
          writeFileSafe(iniPath, renderIni(existingIni, store, nowSec, undefined, { antigravityRunning: false }));
          return true;
        }

        pruneSessions(store, nowSec, opts);
        const keys = Object.keys(store.sessions);
        if (keys.length === 0) {
          if (opts.keepIdle) {
            writeFileSafe(statePath, JSON.stringify(store));
            writeFileSafe(iniPath, renderIni(existingIni, store, nowSec, undefined, { antigravityRunning: true }));
            return false;
          }
          writeFileSafe(statePath, JSON.stringify(store));
          writeFileSafe(iniPath, renderIni(existingIni, store, nowSec, undefined, { antigravityRunning: false }));
          return true;
        }

        for (const key of keys) {
          store.sessions[key].updatedAt = nowSec;
        }
        writeFileSafe(statePath, JSON.stringify(store));
        writeFileSafe(iniPath, renderIni(existingIni, store, nowSec, undefined, { antigravityRunning: true }));
        return false;
      });
    } catch (_) {
      shouldExit = false;
    }

    if (shouldExit) {
      cleanupPid();
      process.exit(0);
    }
  };

  tick();
  setInterval(tick, INTERVAL_MS);
}

main();
