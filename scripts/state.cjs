'use strict';

const fs = require('node:fs');
const path = require('node:path');

const HEAD = '# antigravity-status: written by the winrust-antigravity-status plugin (optional: prefix, idle_minutes, keep_idle)\n';
const STALE_S = 75;
const DEFAULT_PREFIX = 'Antigravity';
const DEFAULT_IDLE_MINUTES = 5;
const DEFAULT_KEEP_IDLE = true;
const BUSY_MAX_SILENCE_S = 1800;
const MAX_PILL_CHARS = 40;
const MAX_TOOL_CHARS = 16;
const MAX_WORKSPACE_CHARS = 36;
const MAX_CWD_CHARS = 260;
const MAX_DETAIL_CHARS = 48;
const MAX_PROMPT_CHARS = 80;
const MAX_MODEL_CHARS = 32;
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

function basenameOf(rawPath) {
  if (typeof rawPath !== 'string') return '';
  const trimmed = sanitizeText(rawPath).replace(/[\\/]+$/, '');
  if (!trimmed) return '';
  const parts = trimmed.split(/[\\/]/).filter(Boolean);
  return parts.length > 0 ? parts[parts.length - 1] : '';
}

function extractWorkspace(payload) {
  const safe = payload && typeof payload === 'object' ? payload : {};
  let raw = '';
  if (Array.isArray(safe.workspacePaths) && typeof safe.workspacePaths[0] === 'string' && safe.workspacePaths[0].trim()) {
    raw = safe.workspacePaths[0];
  } else if (typeof safe.cwd === 'string' && safe.cwd.trim()) {
    raw = safe.cwd;
  }
  const cwd = raw ? sanitizeText(raw).slice(0, MAX_CWD_CHARS) : '';
  const workspace = cwd ? basenameOf(cwd).slice(0, MAX_WORKSPACE_CHARS) : '';
  return { workspace, cwd };
}

function extractToolDetail(toolCall) {
  if (!toolCall || typeof toolCall !== 'object') return '';
  const rawName = typeof toolCall.name === 'string' ? toolCall.name.trim() : '';
  const args = toolCall.args && typeof toolCall.args === 'object' ? toolCall.args : {};
  let detail = '';

  if (rawName === 'run_command') {
    if (typeof args.toolSummary === 'string' && args.toolSummary.trim()) {
      detail = args.toolSummary;
    } else if (typeof args.CommandLine === 'string' && args.CommandLine.trim()) {
      detail = args.CommandLine;
    }
  } else if (
    rawName === 'read_file' ||
    rawName === 'view_file' ||
    rawName === 'write_file' ||
    rawName === 'edit_file' ||
    rawName === 'replace_file_content' ||
    rawName === 'multi_replace_file_content'
  ) {
    detail = basenameOf(args.Path || args.TargetFile || args.AbsolutePath || '');
  } else if (rawName === 'search_web') {
    detail = typeof args.query === 'string' ? args.query : '';
  } else if (rawName === 'grep_search' || rawName === 'find_by_name') {
    detail = typeof args.Query === 'string' ? args.Query : (typeof args.Pattern === 'string' ? args.Pattern : '');
  } else if (rawName === 'invoke_subagent') {
    detail = typeof args.Role === 'string' ? args.Role : '';
  } else if (rawName === 'ask_question') {
    const q = Array.isArray(args.questions) && args.questions[0] && typeof args.questions[0].question === 'string'
      ? args.questions[0].question
      : '';
    detail = q;
  } else if (rawName === 'call_mcp_tool') {
    detail = typeof args.ServerName === 'string' ? args.ServerName : '';
  }

  return detail ? sanitizeText(detail).slice(0, MAX_DETAIL_CHARS) : '';
}

function summarizeActiveTools(activeTools) {
  const values = activeTools ? Object.values(activeTools).filter(Boolean) : [];
  if (values.length === 0) return 'thinking';
  if (values.includes('waiting')) return 'waiting';
  return values[values.length - 1];
}

function summarizeActiveToolDetail(activeTools, toolDetails) {
  if (!activeTools || !toolDetails) return '';
  const entries = Object.entries(activeTools).filter((pair) => Boolean(pair[1]));
  if (entries.length === 0) return '';
  for (let i = entries.length - 1; i >= 0; i--) {
    if (entries[i][1] === 'waiting') {
      const waitDetail = toolDetails[entries[i][0]];
      return typeof waitDetail === 'string' ? waitDetail : '';
    }
  }
  const lastKey = entries[entries.length - 1][0];
  return typeof toolDetails[lastKey] === 'string' ? toolDetails[lastKey] : '';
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
  const isNew = !(existing && typeof existing === 'object');
  const prevState = !isNew && typeof existing.state === 'string' ? existing.state : 'thinking';

  const entry = !isNew
    ? {
        id: typeof existing.id === 'string' && existing.id ? existing.id : key,
        state: prevState,
        activeTools: existing.activeTools && typeof existing.activeTools === 'object'
          ? { ...existing.activeTools }
          : {},
        toolDetails: existing.toolDetails && typeof existing.toolDetails === 'object'
          ? { ...existing.toolDetails }
          : {},
        toolDetail: typeof existing.toolDetail === 'string' ? existing.toolDetail : '',
        workspace: typeof existing.workspace === 'string' ? existing.workspace : '',
        cwd: typeof existing.cwd === 'string' ? existing.cwd : '',
        prompt: typeof existing.prompt === 'string' ? existing.prompt : '',
        model: typeof existing.model === 'string' ? existing.model : '',
        startedAt: Number.isFinite(existing.startedAt) ? existing.startedAt : nowSec,
        stateChangedAt: Number.isFinite(existing.stateChangedAt) ? existing.stateChangedAt : nowSec,
        updatedAt: Number.isFinite(existing.updatedAt) ? existing.updatedAt : nowSec,
        lastEventAt: Number.isFinite(existing.lastEventAt) ? existing.lastEventAt : nowSec,
      }
    : {
        id: typeof safePayload.conversationId === 'string' && safePayload.conversationId.trim()
          ? safePayload.conversationId.trim()
          : key,
        state: 'thinking',
        activeTools: {},
        toolDetails: {},
        toolDetail: '',
        workspace: '',
        cwd: '',
        prompt: '',
        model: '',
        startedAt: nowSec,
        stateChangedAt: nowSec,
        updatedAt: nowSec,
        lastEventAt: nowSec,
      };

  if (typeof safePayload.conversationId === 'string' && safePayload.conversationId.trim()) {
    entry.id = safePayload.conversationId.trim();
  }

  const ws = extractWorkspace(safePayload);
  if (ws.workspace) entry.workspace = ws.workspace;
  if (ws.cwd) entry.cwd = ws.cwd;

  if (typeof safePayload.lastUserInput === 'string') {
    const cleanPrompt = sanitizeText(safePayload.lastUserInput).slice(0, MAX_PROMPT_CHARS);
    if (cleanPrompt) entry.prompt = cleanPrompt;
  }

  if (typeof safePayload.modelName === 'string') {
    const cleanModel = sanitizeText(safePayload.modelName).slice(0, MAX_MODEL_CHARS);
    if (cleanModel) entry.model = cleanModel;
  }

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
    entry.toolDetails = {};
    entry.toolDetail = '';
    entry.state = 'thinking';
  } else if (eventName === 'PreToolUse') {
    const label = formatToolName(tc);
    if (label !== null) {
      delete entry.activeTools[tid];
      entry.activeTools[tid] = label;
      const detail = extractToolDetail(tc);
      delete entry.toolDetails[tid];
      if (detail) entry.toolDetails[tid] = detail;
      entry.state = summarizeActiveTools(entry.activeTools);
      entry.toolDetail = summarizeActiveToolDetail(entry.activeTools, entry.toolDetails);
    }
  } else if (eventName === 'PostToolUse') {
    const label = formatToolName(tc);
    if (label !== null) {
      delete entry.activeTools[tid];
      delete entry.toolDetails[tid];
      entry.state = summarizeActiveTools(entry.activeTools);
      entry.toolDetail = summarizeActiveToolDetail(entry.activeTools, entry.toolDetails);
    }
  } else if (eventName === 'Stop') {
    entry.activeTools = {};
    entry.toolDetails = {};
    entry.toolDetail = '';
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

  if (isNew || entry.state !== prevState) {
    entry.stateChangedAt = nowSec;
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

  const hasKeepIdle = iniMap.has('keep_idle');
  const rawKeepIdle = hasKeepIdle ? sanitizeText(iniMap.get('keep_idle')) : '';
  let keepIdle = DEFAULT_KEEP_IDLE;
  if (rawKeepIdle) {
    const lower = rawKeepIdle.toLowerCase();
    if (lower === 'false' || lower === '0' || lower === 'no') {
      keepIdle = false;
    } else if (lower === 'true' || lower === '1' || lower === 'yes') {
      keepIdle = true;
    }
  }

  return {
    prefix,
    idleMinutes,
    keepIdle,
    hasPrefix,
    rawPrefix,
    hasIdleMinutes,
    rawIdleMinutes,
    hasKeepIdle,
    rawKeepIdle,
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

function renderIni(existingIniText, store, nowSec, staleSec = STALE_S, extraOpts = {}) {
  const iniMap = parseIni(existingIniText);
  const opts = readUserOptions(iniMap);
  const hasPillXOffset = iniMap.has('pill_x_offset');
  const rawPillXOffset = hasPillXOffset ? sanitizeText(iniMap.get('pill_x_offset')) : '';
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
  if (opts.hasKeepIdle) lines.push(`keep_idle = ${opts.rawKeepIdle}`);
  if (hasPillXOffset) lines.push(`pill_x_offset = ${rawPillXOffset}`);
  if (keys.length === 0) {
    if (extraOpts && extraOpts.antigravityRunning && opts.keepIdle) {
      lines.push(`status = ${buildSummary(['idle'], opts.prefix)}`);
      lines.push(`until = ${localTime(nowSec + staleSec)}`);
    } else {
      lines.push('status = ');
      lines.push('until = ');
    }
  } else {
    lines.push(`status = ${buildSummary(states, opts.prefix)}`);
    lines.push(`until = ${localTime(newest + staleSec)}`);
    for (const sl of sessionLines) lines.push(sl);
  }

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
  DEFAULT_KEEP_IDLE,
  BUSY_MAX_SILENCE_S,
  MAX_PILL_CHARS,
  QUIET,
  IGNORED_TOOLS,
  formatToolName,
  extractWorkspace,
  extractToolDetail,
  summarizeActiveTools,
  summarizeActiveToolDetail,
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
