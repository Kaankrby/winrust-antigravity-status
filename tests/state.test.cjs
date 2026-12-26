'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const {
  formatToolName,
  extractWorkspace,
  extractToolDetail,
  applyHookEvent,
  pruneSessions,
  localTime,
  parseIni,
  buildSummary,
  renderIni,
} = require('../scripts/state.cjs');

test('formatToolName maps built-in tools, ignores focus/steps, and handles MCP/long names', () => {
  assert.equal(formatToolName({ name: 'run_command' }), 'Shell');
  assert.equal(formatToolName({ name: 'read_file' }), 'Read');
  assert.equal(formatToolName({ name: 'view_file' }), 'Read');
  assert.equal(formatToolName({ name: 'write_file' }), 'Write');
  assert.equal(formatToolName({ name: 'edit_file' }), 'Edit');
  assert.equal(formatToolName({ name: 'replace_file_content' }), 'Edit');
  assert.equal(formatToolName({ name: 'multi_replace_file_content' }), 'Edit');
  assert.equal(formatToolName({ name: 'search_web' }), 'WebSearch');
  assert.equal(formatToolName({ name: 'grep_search' }), 'Grep');
  assert.equal(formatToolName({ name: 'find_by_name' }), 'Find');
  assert.equal(formatToolName({ name: 'list_dir' }), 'ListDir');
  assert.equal(formatToolName({ name: 'ask_question' }), 'waiting');
  assert.equal(formatToolName({ name: 'invoke_subagent' }), 'Subagent');
  assert.equal(formatToolName({ name: 'send_message' }), 'Message');
  assert.equal(formatToolName({ name: 'run_workflow' }), 'Workflow');
  assert.equal(formatToolName({ name: 'manage_task' }), 'Tasks');
  assert.equal(formatToolName({ name: 'manage_subagents' }), 'Subagents');
  assert.equal(formatToolName({ name: 'swarm' }), 'Swarm');
  assert.equal(formatToolName({ name: 'exit_plan_mode' }), 'Plan');
  assert.equal(formatToolName({ name: 'search_marketplace' }), 'Plugins');

  assert.equal(formatToolName({ name: 'update_focus' }), null);
  assert.equal(formatToolName({ name: 'update_steps' }), null);

  assert.equal(
    formatToolName({ name: 'call_mcp_tool', args: { ToolName: 'execute_sql' } }),
    'execute_sql'
  );
  assert.equal(
    formatToolName({ name: 'call_mcp_tool', args: { ToolName: 'very_long_mcp_tool_name_here' } }),
    'very_long_mcp_to'
  );
  assert.equal(
    formatToolName({ name: 'mcp_github__create_pull_request' }),
    'create_pull_requ'
  );
  assert.equal(
    formatToolName({ name: 'mcp_agy-fast_fast_read_slices' }),
    'read_slices'
  );
  assert.equal(
    formatToolName({ name: 'custom_super_long_tool_identifier' }).length,
    16
  );
});

test('single-session lifecycle handles parallel tools, waiting priority, and Stop reasons', () => {
  const store = { sessions: {} };
  const cid = 'abc12345-9999-0000-1111-222233334444';

  applyHookEvent(store, 'PreInvocation', { conversationId: cid }, 100);
  assert.equal(store.sessions.abc12345.state, 'thinking');

  applyHookEvent(store, 'PreToolUse', { conversationId: cid, toolCall: { id: 't1', name: 'read_file' } }, 101);
  assert.equal(store.sessions.abc12345.state, 'Read');

  // Ignored tool does not overwrite active tool state
  applyHookEvent(store, 'PreToolUse', { conversationId: cid, toolCall: { id: 't0', name: 'update_focus' } }, 102);
  assert.equal(store.sessions.abc12345.state, 'Read');

  // Parallel second tool becomes latest shown
  applyHookEvent(store, 'PreToolUse', { conversationId: cid, toolCall: { id: 't2', name: 'run_command' } }, 103);
  assert.equal(store.sessions.abc12345.state, 'Shell');

  // Waiting takes priority over other active tools
  applyHookEvent(store, 'PreToolUse', { conversationId: cid, toolCall: { id: 't3', name: 'ask_question' } }, 104);
  assert.equal(store.sessions.abc12345.state, 'waiting');

  applyHookEvent(store, 'PostToolUse', { conversationId: cid, toolCall: { id: 't3', name: 'ask_question' } }, 105);
  assert.equal(store.sessions.abc12345.state, 'Shell');

  applyHookEvent(store, 'PostToolUse', { conversationId: cid, toolCall: { id: 't2', name: 'run_command' } }, 106);
  assert.equal(store.sessions.abc12345.state, 'Read');

  applyHookEvent(store, 'PostToolUse', { conversationId: cid, toolCall: { id: 't1', name: 'read_file' } }, 107);
  assert.equal(store.sessions.abc12345.state, 'thinking');

  applyHookEvent(store, 'Stop', { conversationId: cid, terminationReason: 'NO_TOOL_CALL', fullyIdle: false }, 108);
  assert.equal(store.sessions.abc12345.state, 'background');

  applyHookEvent(store, 'Stop', { conversationId: cid, terminationReason: 'USER_CANCELED', fullyIdle: true }, 109);
  assert.equal(store.sessions.abc12345.state, 'stopped');

  applyHookEvent(store, 'Stop', { conversationId: cid, terminationReason: 'ERROR', fullyIdle: true }, 110);
  assert.equal(store.sessions.abc12345.state, 'error');

  applyHookEvent(store, 'Stop', { conversationId: cid, terminationReason: 'NO_TOOL_CALL', fullyIdle: true }, 111);
  assert.equal(store.sessions.abc12345.state, 'idle');
});

test('buildSummary aggregates multi-session states and enforces 40-char cap', () => {
  assert.equal(buildSummary([]), '');
  assert.equal(buildSummary(['Shell']), 'Antigravity · Shell');
  assert.equal(buildSummary(['Shell', 'idle', 'stopped']), 'Antigravity ×3 · Shell');
  assert.equal(buildSummary(['Shell', 'Read', 'idle']), 'Antigravity ×3 · 2 working');
  assert.equal(buildSummary(['waiting', 'waiting']), 'Antigravity ×2 · 2 waiting');
  assert.equal(buildSummary(['idle', 'error', 'stopped']), 'Antigravity ×3 · idle');
  assert.equal(buildSummary(['thinking'], 'AGY'), 'AGY · thinking');

  const capped = buildSummary(['a_very_long_tool_name_exceeding_limits'], 'SuperLongPrefix!');
  assert.ok(capped.length <= 40, `Expected <= 40 chars, got ${capped.length}: ${capped}`);
});

test('pruneSessions distinguishes heartbeat updatedAt from lastEventAt', () => {
  const store = {
    sessions: {
      idleOld: { state: 'idle', activeTools: {}, updatedAt: 1000, lastEventAt: 699 },
      idleFresh: { state: 'idle', activeTools: {}, updatedAt: 1000, lastEventAt: 800 },
      busyAlive: { state: 'Shell', activeTools: { t1: 'Shell' }, updatedAt: 1000, lastEventAt: 100 },
      busyStale: { state: 'thinking', activeTools: {}, updatedAt: 1000, lastEventAt: -900 },
    },
  };

  pruneSessions(store, 1000, { idleMinutes: 5, busyMaxSilenceSec: 1800 });
  assert.equal(store.sessions.idleOld, undefined);
  assert.ok(store.sessions.idleFresh);
  assert.ok(store.sessions.busyAlive);
  assert.equal(store.sessions.busyStale, undefined);
});

test('localTime formats YYYY-MM-DD HH:MM:SS in local timezone', () => {
  const ts = Math.floor(new Date(2026, 11, 26, 13, 5, 9).getTime() / 1000);
  assert.equal(localTime(ts), '2026-12-26 13:05:09');
});

test('renderIni preserves user prefix and idle_minutes and clears status/until when empty', () => {
  const existing = '\uFEFF# user comment\nprefix = AGY\nidle_minutes = 10\nstatus = old\nuntil = 2026-01-01 00:00:00\n';
  const store = {
    sessions: {
      aaaa1111: { state: 'Shell', activeTools: {}, updatedAt: 1700000000, lastEventAt: 1700000000 },
    },
  };

  const ini = renderIni(existing, store, 1700000000, 75);
  const map = parseIni(ini);
  assert.equal(map.get('prefix'), 'AGY');
  assert.equal(map.get('idle_minutes'), '10');
  assert.equal(map.get('status'), 'AGY · Shell');
  assert.equal(map.get('until'), localTime(1700000075));
  assert.equal(map.get('s.aaaa1111'), 'Shell|1700000000');

  const cleared = renderIni(ini, { sessions: {} }, 1700000100, 75);
  const clearedMap = parseIni(cleared);
  assert.equal(clearedMap.get('prefix'), 'AGY');
  assert.equal(clearedMap.get('idle_minutes'), '10');
  assert.equal(clearedMap.get('status'), '');
  assert.equal(clearedMap.get('until'), '');
  assert.equal(clearedMap.has('s.aaaa1111'), false);
});

test('extractWorkspace and extractToolDetail parse concise metadata', () => {
  assert.deepEqual(
    extractWorkspace({ workspacePaths: ['C:\\Users\\Dev\\MyProject\\'] }),
    { workspace: 'MyProject', cwd: 'C:\\Users\\Dev\\MyProject\\' }
  );
  assert.deepEqual(
    extractWorkspace({ cwd: '/home/dev/cool-app' }),
    { workspace: 'cool-app', cwd: '/home/dev/cool-app' }
  );
  assert.deepEqual(extractWorkspace({}), { workspace: '', cwd: '' });

  assert.equal(
    extractToolDetail({ name: 'run_command', args: { toolSummary: 'Run unit tests', CommandLine: 'npm test' } }),
    'Run unit tests'
  );
  assert.equal(
    extractToolDetail({ name: 'run_command', args: { CommandLine: 'echo hello world' } }),
    'echo hello world'
  );
  assert.equal(
    extractToolDetail({ name: 'read_file', args: { Path: 'C:\\src\\app\\index.ts' } }),
    'index.ts'
  );
  assert.equal(
    extractToolDetail({ name: 'search_web', args: { query: 'WinRust tray docs' } }),
    'WinRust tray docs'
  );
  assert.equal(
    extractToolDetail({ name: 'invoke_subagent', args: { Role: 'Codebase Researcher' } }),
    'Codebase Researcher'
  );
  assert.equal(
    extractToolDetail({ name: 'ask_question', args: { questions: [{ question: 'Which option?' }] } }),
    'Which option?'
  );
  assert.equal(
    extractToolDetail({ name: 'call_mcp_tool', args: { ServerName: 'supabase_mcp', ToolName: 'list_tables' } }),
    'supabase_mcp'
  );
});

test('applyHookEvent tracks and preserves session metadata and toolDetail lifecycle', () => {
  const store = { sessions: {} };
  const cid = 'deadbeef-1111-2222-3333-444455556666';

  applyHookEvent(store, 'PreInvocation', {
    conversationId: cid,
    workspacePaths: ['C:\\Work\\Triangles'],
    lastUserInput: 'Fix the failing build please',
    modelName: 'gemini-pro',
  }, 500);
  let s = store.sessions.deadbeef;
  assert.equal(s.id, cid);
  assert.equal(s.workspace, 'Triangles');
  assert.equal(s.cwd, 'C:\\Work\\Triangles');
  assert.equal(s.prompt, 'Fix the failing build please');
  assert.equal(s.model, 'gemini-pro');
  assert.equal(s.startedAt, 500);
  assert.equal(s.stateChangedAt, 500);
  assert.equal(s.toolDetail, '');

  // PreToolUse sets toolDetail and updates stateChangedAt; empty workspace/prompt must not overwrite
  applyHookEvent(store, 'PreToolUse', {
    conversationId: cid,
    toolCall: { id: 'c1', name: 'edit_file', args: { Path: 'C:\\Work\\Triangles\\main.ts' } },
  }, 510);
  s = store.sessions.deadbeef;
  assert.equal(s.state, 'Edit');
  assert.equal(s.toolDetail, 'main.ts');
  assert.equal(s.workspace, 'Triangles');
  assert.equal(s.prompt, 'Fix the failing build please');
  assert.equal(s.startedAt, 500);
  assert.equal(s.stateChangedAt, 510);

  // Second parallel tool replaces shown detail
  applyHookEvent(store, 'PreToolUse', {
    conversationId: cid,
    toolCall: { id: 'c2', name: 'run_command', args: { toolSummary: 'Build app' } },
  }, 515);
  s = store.sessions.deadbeef;
  assert.equal(s.state, 'Shell');
  assert.equal(s.toolDetail, 'Build app');

  // Finishing second tool falls back to first tool's detail
  applyHookEvent(store, 'PostToolUse', {
    conversationId: cid,
    toolCall: { id: 'c2', name: 'run_command' },
  }, 520);
  s = store.sessions.deadbeef;
  assert.equal(s.state, 'Edit');
  assert.equal(s.toolDetail, 'main.ts');

  // Finishing last tool clears toolDetail
  applyHookEvent(store, 'PostToolUse', {
    conversationId: cid,
    toolCall: { id: 'c1', name: 'edit_file' },
  }, 525);
  s = store.sessions.deadbeef;
  assert.equal(s.state, 'thinking');
  assert.equal(s.toolDetail, '');

  // Another PreInvocation preserves stateChangedAt when state is unchanged
  applyHookEvent(store, 'PreInvocation', { conversationId: cid }, 530);
  assert.equal(store.sessions.deadbeef.stateChangedAt, 525);

  // Stop clears toolDetail and updates stateChangedAt
  applyHookEvent(store, 'Stop', { conversationId: cid, terminationReason: 'NO_TOOL_CALL', fullyIdle: true }, 540);
  s = store.sessions.deadbeef;
  assert.equal(s.state, 'idle');
  assert.equal(s.toolDetail, '');
  assert.equal(s.stateChangedAt, 540);
});

test('renderIni keeps AGY · idle when Antigravity is running and preserves keep_idle and pill_x_offset', () => {
  const baseIni = 'prefix = AGY\npill_x_offset = -12\n';

  // Default keep_idle=true + running => show idle
  const kept = renderIni(baseIni, { sessions: {} }, 1700000000, 75, { antigravityRunning: true });
  const keptMap = parseIni(kept);
  assert.equal(keptMap.get('prefix'), 'AGY');
  assert.equal(keptMap.get('pill_x_offset'), '-12');
  assert.equal(keptMap.get('status'), 'AGY · idle');
  assert.equal(keptMap.get('until'), localTime(1700000075));

  // keep_idle=false + running => clear status/until and preserve option
  const disabledIni = 'prefix = AGY\nkeep_idle = false\npill_x_offset = -12\n';
  const hidden = renderIni(disabledIni, { sessions: {} }, 1700000000, 75, { antigravityRunning: true });
  const hiddenMap = parseIni(hidden);
  assert.equal(hiddenMap.get('keep_idle'), 'false');
  assert.equal(hiddenMap.get('pill_x_offset'), '-12');
  assert.equal(hiddenMap.get('status'), '');
  assert.equal(hiddenMap.get('until'), '');

  // keep_idle=true + not running => clear status/until and preserve option
  const closedIni = 'prefix = AGY\nkeep_idle = true\npill_x_offset = -12\n';
  const closed = renderIni(closedIni, { sessions: {} }, 1700000000, 75, { antigravityRunning: false });
  const closedMap = parseIni(closed);
  assert.equal(closedMap.get('keep_idle'), 'true');
  assert.equal(closedMap.get('pill_x_offset'), '-12');
  assert.equal(closedMap.get('status'), '');
  assert.equal(closedMap.get('until'), '');
});
