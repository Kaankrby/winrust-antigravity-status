'use strict';

const fs = require('node:fs');
const path = require('node:path');

const HEAD = '# antigravity-status: written by the winrust-antigravity-status plugin (optional: prefix, idle_minutes)\n';
const STALE_S = 75;
const DEFAULT_PREFIX = 'Antigravity';
const DEFAULT_IDLE_MINUTES = 5;
const BUSY_MAX_SILENCE_S = 1800;
const MAX_PILL_CHARS = 40;
const MAX_TOOL_CHARS = 16;
const QUIET = new Set(['idle', 'stopped', 'error']);
const IGNORED_TOOLS = new Set(['update_focus', 'update_steps']);

const BUILTIN_TOOL_LABELS = Object.freeze({
  run_command: 'Shell',
  read_file: 'Read',
  view_file: 'Read',
  write_file: 'Write',
  edit_file: 'Edit',
  replace_file_content: 'Edit',
  multi_replace_file_content: 'Edit',
  search_web: 'WebSearch',
  grep_search: 'Grep',
  find_by_name: 'Find',
  list_dir: 'ListDir',
  ask_question: 'waiting',
  invoke_subagent: 'Subagent',
  send_message: 'Message',
  run_workflow: 'Workflow',
  manage_task: 'Tasks',
  manage_subagents: 'Subagents',
  swarm: 'Swarm',
  exit_plan_mode: 'Plan',
  search_marketplace: 'Plugins',
});

const WAIT_BUF = new Int32Array(new SharedArrayBuffer(4));

function sleepMs(ms) {
  Atomics.wait(WAIT_BUF, 0, 0, ms);
}

function sanitizeText(str) {
  return String(str)
    .replace(/[\x00-\x1f\x7f]+/g, ' ')
    .replace(/\s+/g, ' ')
    .trim();
}

function formatToolName(toolCall) {
  const rawName = toolCall && typeof toolCall.name === 'string' ? toolCall.name.trim() : '';
  if (!rawName) return 'tool';
  if (IGNORED_TOOLS.has(rawName)) return null;

  if (Object.prototype.hasOwnProperty.call(BUILTIN_TOOL_LABELS, rawName)) {
    return BUILTIN_TOOL_LABELS[rawName];
  }

  if (rawName === 'call_mcp_tool') {
    const argTool = toolCall.args && typeof toolCall.args.ToolName === 'string'
      ? sanitizeText(toolCall.args.ToolName)
      : '';
    if (argTool) return argTool.slice(0, MAX_TOOL_CHARS);
  }

  if (rawName.startsWith('mcp_')) {
    const rest = rawName.slice(4);
    let label;
    if (rest.includes('__')) {
      label = sanitizeText(rest.split('__').pop());
    } else {
      label = sanitizeText(rest);
      if (label.length > MAX_TOOL_CHARS && label.includes('_')) {
        const parts = label.split('_').filter(Boolean);
        const tail2 = parts.slice(-2).join('_');
        label = tail2.length <= MAX_TOOL_CHARS ? tail2 : (parts[parts.length - 1] || label);
      }
    }
    return (label || 'mcp').slice(0, MAX_TOOL_CHARS);
  }

  const tail = rawName.includes('__') ? rawName.split('__').pop() : rawName;
  return (sanitizeText(tail) || 'tool').slice(0, MAX_TOOL_CHARS);
}

function summarizeActiveTools(activeTools) {
  const values = activeTools ? Object.values(activeTools).filter(Boolean) : [];
  if (values.length === 0) return 'thinking';
  if (values.includes('waiting')) return 'waiting';
  return values[values.length - 1];
}

function sessionKey(conversationId) {
  const cleaned = typeof conversationId === 'string'
    ? conversationId.replace(/[^a-zA-Z0-9_-]/g, '')
    : '';
  return (cleaned || 'default').slice(0, 8);
}

function applyHookEvent(store, eventName, payload, nowSec) {
  if (!store || typeof store !== 'object') {
    store = { sessions: {} };
  }
  if (!store.sessions || typeof store.sessions !== 'object') {
    store.sessions = {};
  }

  const safePayload = payload && typeof payload === 'object' ? payload : {};
  const key = sessionKey(safePayload.conversationId);
  const existing = store.sessions[key];
  const entry = existing && typeof existing === 'object'
    ? {
        state: typeof existing.state === 'string' ? existing.state : 'thinking',
        activeTools: existing.activeTools && typeof existing.activeTools === 'object'
          ? { ...existing.activeTools }
          : {},
        updatedAt: Number.isFinite(existing.updatedAt) ? existing.updatedAt : nowSec,
        lastEventAt: Number.isFinite(existing.lastEventAt) ? existing.lastEventAt : nowSec,
      }
    : {
        state: 'thinking',
        activeTools: {},
        updatedAt: nowSec,
        lastEventAt: nowSec,
      };

  const tc = safePayload.toolCall;
  const tid = String(
    (tc && tc.id !== undefined && tc.id !== null && tc.id !== '')
      ? tc.id
      : (safePayload.stepIdx !== undefined && safePayload.stepIdx !== null
          ? safePayload.stepIdx
          : (tc && tc.name ? tc.name : 'tool'))
  );

  if (eventName === 'PreInvocation') {
    entry.activeTools = {};
    entry.state = 'thinking';
  } else if (eventName === 'PreToolUse') {
    const label = formatToolName(tc);
    if (label !== null) {
      delete entry.activeTools[tid];
      entry.activeTools[tid] = label;
      entry.state = summarizeActiveTools(entry.activeTools);
    }
  } else if (eventName === 'PostToolUse') {
    const label = formatToolName(tc);
    if (label !== null) {
      delete entry.activeTools[tid];
      entry.state = summarizeActiveTools(entry.activeTools);
    }
  } else if (eventName === 'Stop') {
    entry.activeTools = {};
    const reason = safePayload.terminationReason;
    if (reason === 'ERROR') {
      entry.state = 'error';
    } else if (reason === 'USER_CANCELED') {
      entry.state = 'stopped';
    } else if (safePayload.fullyIdle === false) {
      entry.state = 'background';
    } else {
      entry.state = 'idle';
    }
  }

  entry.updatedAt = nowSec;
  entry.lastEventAt = nowSec;
  store.sessions[key] = entry;
  return store;
}

function pruneSessions(store, nowSec, opts = {}) {
  if (!store || typeof store !== 'object' || !store.sessions || typeof store.sessions !== 'object') {
    return { sessions: {} };
  }
  const idleMinutes = Number.isFinite(opts.idleMinutes) && opts.idleMinutes > 0
    ? opts.idleMinutes
    : DEFAULT_IDLE_MINUTES;
  const busyMaxSilenceSec = Number.isFinite(opts.busyMaxSilenceSec) && opts.busyMaxSilenceSec > 0
    ? opts.busyMaxSilenceSec
    : BUSY_MAX_SILENCE_S;
  const idleMaxSec = idleMinutes * 60;

  for (const key of Object.keys(store.sessions)) {
    const entry = store.sessions[key];
    if (!entry || typeof entry !== 'object') {
      delete store.sessions[key];
      continue;
    }
    const lastEventAt = Number(entry.lastEventAt || entry.updatedAt || 0);
    const age = nowSec - lastEventAt;
    const isQuiet = QUIET.has(entry.state);
    if (isQuiet ? age >= idleMaxSec : age >= busyMaxSilenceSec) {
      delete store.sessions[key];
    }
  }
  return store;
}

function localTime(unixSeconds) {
  const d = new Date(unixSeconds * 1000);
  const pad = (n) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
}

function parseIni(text) {
  const map = new Map();
  if (typeof text !== 'string') return map;
  for (const rawLine of text.split(/\r?\n/)) {
    const line = rawLine.replace(/^\uFEFF/, '').trim();
    if (!line || line.startsWith('#') || line.startsWith(';')) continue;
    const eq = line.indexOf('=');
    if (eq > 0) {
      const k = line.slice(0, eq).trim();
      const v = line.slice(eq + 1).trim();
      map.set(k, v);
    }
  }
  return map;
}

function readUserOptions(iniMap) {
  const hasPrefix = iniMap.has('prefix');
  const rawPrefix = hasPrefix ? sanitizeText(iniMap.get('prefix')) : '';
  const prefix = rawPrefix ? rawPrefix.slice(0, MAX_TOOL_CHARS) : DEFAULT_PREFIX;

  const hasIdleMinutes = iniMap.has('idle_minutes');
  const rawIdleMinutes = hasIdleMinutes ? sanitizeText(iniMap.get('idle_minutes')) : '';
  let idleMinutes = DEFAULT_IDLE_MINUTES;
  if (rawIdleMinutes) {
    const parsed = Number(rawIdleMinutes);
    if (Number.isFinite(parsed) && parsed > 0) {
      idleMinutes = Math.min(120, Math.max(0.5, parsed));
    }
  }

  return {
    prefix,
    idleMinutes,
    hasPrefix,
    rawPrefix,
    hasIdleMinutes,
    rawIdleMinutes,
  };
}

function buildSummary(states, prefix = DEFAULT_PREFIX) {
  if (!Array.isArray(states) || states.length === 0) return '';
  const cleanPrefix = sanitizeText(prefix || DEFAULT_PREFIX).slice(0, MAX_TOOL_CHARS) || DEFAULT_PREFIX;
  let text;
  if (states.length === 1) {
    text = `${cleanPrefix} · ${states[0]}`;
  } else {
    const busy = states.filter((s) => !QUIET.has(s));
    let what;
    if (busy.length === 0) {
      what = 'idle';
    } else if (busy.length === 1) {
      what = busy[0];
    } else if (busy.every((s) => s === 'waiting')) {
      what = `${busy.length} waiting`;
    } else {
      what = `${busy.length} working`;
    }
    text = `${cleanPrefix} ×${states.length} · ${what}`;
  }
  return text.length > MAX_PILL_CHARS ? text.slice(0, MAX_PILL_CHARS) : text;
}

function renderIni(existingIniText, store, nowSec, staleSec = STALE_S) {
  const iniMap = parseIni(existingIniText);
  const opts = readUserOptions(iniMap);
  const sessions = (store && store.sessions && typeof store.sessions === 'object')
    ? store.sessions
    : {};
  const keys = Object.keys(sessions).sort();

  let newest = 0;
  const states = [];
  const sessionLines = [];
  for (const key of keys) {
    const entry = sessions[key];
    const state = entry && typeof entry.state === 'string' ? sanitizeText(entry.state) : 'idle';
    const updatedAt = entry && Number.isFinite(entry.updatedAt) ? Math.floor(entry.updatedAt) : nowSec;
    if (updatedAt > newest) newest = updatedAt;
    states.push(state);
    sessionLines.push(`s.${key} = ${state}|${updatedAt}`);
  }

  const lines = [HEAD.trimEnd()];
  if (opts.hasPrefix) lines.push(`prefix = ${opts.rawPrefix}`);
  if (opts.hasIdleMinutes) lines.push(`idle_minutes = ${opts.rawIdleMinutes}`);
  lines.push(`status = ${buildSummary(states, opts.prefix)}`);
  lines.push(`until = ${keys.length === 0 ? '' : localTime(newest + staleSec)}`);
  for (const sl of sessionLines) lines.push(sl);

  return lines.join('\n') + '\n';
}

function withFileLock(lockPath, fn) {
  fs.mkdirSync(path.dirname(lockPath), { recursive: true });
  let fd = null;
  for (let attempt = 0; attempt < 15; attempt++) {
    try {
      fd = fs.openSync(lockPath, 'wx');
      break;
    } catch (err) {
      if (err && err.code === 'EEXIST') {
        try {
          const stat = fs.statSync(lockPath);
          if (Date.now() - stat.mtimeMs > 3000) {
            fs.unlinkSync(lockPath);
            continue;
          }
        } catch (_) {}
        sleepMs(10);
        continue;
      }
      throw err;
    }
  }
  try {
    return fn();
  } finally {
    if (fd !== null) {
      try { fs.closeSync(fd); } catch (_) {}
      try { fs.unlinkSync(lockPath); } catch (_) {}
    }
  }
}

function writeFileSafe(filePath, content) {
  fs.mkdirSync(path.dirname(filePath), { recursive: true });
  const tmpPath = `${filePath}.${process.pid}.${Date.now()}.tmp`;
  try {
    fs.writeFileSync(tmpPath, content, { encoding: 'utf8' });
    for (let attempt = 0; attempt < 4; attempt++) {
      try {
        fs.renameSync(tmpPath, filePath);
        return;
      } catch (err) {
        const retryable = err && (err.code === 'EPERM' || err.code === 'EBUSY' || err.code === 'EACCES');
        if (retryable && attempt < 3) {
          sleepMs(15);
          continue;
        }
        break;
      }
    }
  } catch (_) {}

  try {
    fs.writeFileSync(filePath, content, { encoding: 'utf8' });
  } finally {
    try {
      if (fs.existsSync(tmpPath)) fs.unlinkSync(tmpPath);
    } catch (_) {}
  }
}

module.exports = {
  STALE_S,
  DEFAULT_PREFIX,
  DEFAULT_IDLE_MINUTES,
  BUSY_MAX_SILENCE_S,
  MAX_PILL_CHARS,
  QUIET,
  IGNORED_TOOLS,
  formatToolName,
  summarizeActiveTools,
  sessionKey,
  applyHookEvent,
  pruneSessions,
  localTime,
  parseIni,
  readUserOptions,
  buildSummary,
  renderIni,
  withFileLock,
  writeFileSafe,
};
