import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';

import { getCompletions } from '../../src/services/TabCompletion';

// Tab 补全是纯函数，没有终端依赖。这里只断言"候选值的顺序与集合"，
// 不复制实现里的描述文案，避免文案一改测试就碎。

function values(input: string): string[] {
  return getCompletions(input).map((suggestion) => suggestion.value);
}

const ALL_COMMANDS = [
  'start',
  'stop',
  'restart',
  'status',
  'monitor',
  'logs',
  'trigger',
  'clear',
  'exit',
  'help',
];

describe('getCompletions', () => {
  it('returns every command for an empty input', () => {
    // 刚进 REPL、没敲任何字符时，Tab 应能给出全部命令。
    assert.deepEqual(values(''), ALL_COMMANDS);
  });

  it('returns every command for a whitespace-only input', () => {
    assert.deepEqual(values('   '), ALL_COMMANDS);
  });

  it('filters commands by prefix', () => {
    assert.deepEqual(values('st'), ['start', 'stop', 'status']);
  });

  it('filters commands case-insensitively', () => {
    // 大写 S 也要能补全（用户可能开着 Caps Lock）。
    assert.deepEqual(values('S'), ['start', 'stop', 'status']);
  });

  it('returns the exact command for a full command name', () => {
    assert.deepEqual(values('start'), ['start']);
  });

  it('ignores leading whitespace before the command', () => {
    assert.deepEqual(values('  st'), ['start', 'stop', 'status']);
  });

  it('returns no completions for an unknown command prefix', () => {
    assert.deepEqual(values('zzz'), []);
  });

  it('offers every start flag after a trailing space', () => {
    // 输入 "start " 之后按 Tab 应该补旗标，而不是继续补命令。
    assert.deepEqual(values('start '), ['--config', '-c', '--wizard']);
  });

  it('filters start flags by prefix', () => {
    assert.deepEqual(values('start --'), ['--config', '--wizard']);
  });

  it('offers stop flags', () => {
    assert.deepEqual(values('stop '), ['--all', '--force']);
    assert.deepEqual(values('stop --f'), ['--force']);
  });

  it('offers logs flags', () => {
    assert.deepEqual(values('logs '), ['--all', '-a', '--node', '-n', '--type', '-t', '--job', '-j']);
    assert.deepEqual(values('logs -'), ['--all', '-a', '--node', '-n', '--type', '-t', '--job', '-j']);
  });

  it('offers trigger flags', () => {
    assert.deepEqual(values('trigger '), ['--job', '-j', '--node', '-n', '--wait']);
  });

  it('filters flags case-insensitively', () => {
    assert.deepEqual(values('logs --N'), ['--node']);
  });

  it('returns an empty array for a command without flags', () => {
    // status/monitor 没有自己的旗标，补全不能凭空造候选。
    assert.deepEqual(values('status '), []);
    assert.deepEqual(values('monitor '), []);
  });

  it('returns an empty array for flags of an unknown command', () => {
    assert.deepEqual(values('unknown --x'), []);
  });

  it('returns an empty array for a lone dash', () => {
    // 只有 '-' 时命令还没确定，走的是命令补全分支，因此没有候选。
    assert.deepEqual(values('-'), []);
  });
});
