'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const {
  formatToolName,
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
