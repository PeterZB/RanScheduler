import { describe, it } from 'node:test';
import * as assert from 'node:assert/strict';

import {
  parseArgv,
  parseCommand,
  resolveConfigFile,
  resolveConfigFileFromParsed,
} from '../../src/services/CommandParser';
import type { ParsedCommand } from '../../src/services/CommandParser';

// 这一层被"一次性命令"（`rs start ...`）和 REPL 共用，历史上两条路径各坏过一次：
// 1) argv 里 `0/5 * * * * ?` 被空格拆开，引擎收到残缺 cron；
// 2) REPL 的双引号只被吞掉、没有保护空格，同样把 cron 拆成两段。
// 下面把这两条回归钉死，其余用例覆盖旗标/位置参数的取舍规则。

function parsedCommand(
  args: string[],
  flags: Record<string, string | boolean>
): ParsedCommand {
  return { name: 'start', args, flags, raw: '' };
}

describe('parseArgv', () => {
  it('keeps a quoted cron expression in one piece', () => {
    // 关键回归：操作系统交来的 argv 已经是 ['--cron', '0/5 * * * * ?']，
    // 每一项本身就是完整取值；这里若再拼回字符串按空格切，引擎只会收到 '0/5'。
    const { args, flags } = parseArgv(['--cron', '0/5 * * * * ?']);

    assert.deepEqual(args, []);
    assert.deepEqual(flags, { cron: '0/5 * * * * ?' });
    assert.equal(flags.cron, '0/5 * * * * ?');
  });

  it('keeps an expression that starts with zero intact', () => {
    // `0 0/5 * * * ?` 同样带空格且以数字 0 开头：既不能按空格拆，也不能被当成数字处理。
    const { flags } = parseArgv(['--cron', '0 0/5 * * * ?']);
    assert.equal(flags.cron, '0 0/5 * * * ?');
  });

  it('keeps a value that contains spaces as a single token', () => {
    // 值本身带空格（例如 Windows 路径）时仍是同一项，不能被后续解析拆开。
    const { flags } = parseArgv(['--config', 'C:\\Program Files\\rs\\node1.yaml']);
    assert.equal(flags.config, 'C:\\Program Files\\rs\\node1.yaml');
  });

  it('supports --flag=value syntax', () => {
    const { args, flags } = parseArgv(['--config=config/memory.yaml']);
    assert.deepEqual(args, []);
    assert.deepEqual(flags, { config: 'config/memory.yaml' });
  });

  it('supports short flags with a separate value', () => {
    const { flags } = parseArgv(['-c', 'config/node1.yaml']);
    assert.deepEqual(flags, { c: 'config/node1.yaml' });
  });

  it('treats flags without a following value as booleans', () => {
    const { args, flags } = parseArgv(['--all', '--force', '-f']);
    assert.deepEqual(args, []);
    assert.deepEqual(flags, { all: true, force: true, f: true });
  });

  it('distinguishes positional arguments from flags', () => {
    const { args, flags } = parseArgv(['--config', 'a.yaml', 'node-01', '--force']);
    assert.deepEqual(args, ['node-01']);
    assert.deepEqual(flags, { config: 'a.yaml', force: true });
  });

  it('returns empty containers for an empty token list', () => {
    assert.deepEqual(parseArgv([]), { args: [], flags: {} });
  });
});

describe('resolveConfigFile', () => {
  it('prefers --config over the positional argument', () => {
    // `rs start node1.yaml --config other.yaml` 里显式旗标优先，这是用户最明确的表达。
    assert.equal(
      resolveConfigFile(['node1.yaml', '--config', 'config/other.yaml']),
      'config/other.yaml'
    );
  });

  it('accepts the -c short flag', () => {
    assert.equal(
      resolveConfigFile(['node1.yaml', '-c', 'config/single.yaml']),
      'config/single.yaml'
    );
  });

  it('trims whitespace around the flag value', () => {
    // 脚本/打包调用时可能带引号残留的空白，trim 后才是真实路径。
    assert.equal(resolveConfigFile(['--config', '  node1.yaml  ']), 'node1.yaml');
  });

  it('falls back to the first positional argument', () => {
    // 位置参数写法（dotnet/npm/docker 的习惯）必须生效；以前被静默忽略，
    // 于是打包版回落到默认 memory.yaml，用户以为启动的是 single.yaml。
    assert.equal(resolveConfigFile(['node1.yaml', '--all']), 'node1.yaml');
  });

  it('ignores positional tokens that look like flags', () => {
    // 单独一个 '-' 既不是值也不是旗标，不能当成配置文件。
    assert.equal(resolveConfigFile(['-']), undefined);
  });

  it('returns undefined when no config is given', () => {
    assert.equal(resolveConfigFile([]), undefined);
    assert.equal(resolveConfigFile(['--all']), undefined);
  });
});

describe('parseCommand', () => {
  it('keeps a double-quoted cron value in one piece', () => {
    // 关键回归：REPL 输入 `--cron "0/5 * * * * ?"`。旧实现遇空格就断词，引号只被吞掉、
    // 没有起到保护作用，flags.cron 只剩 '0/5'。这条同时守住"双引号内不拆词"与 raw 字段。
    const cmd = parseCommand('task add --name x --cron "0/5 * * * * ?"');

    assert.equal(cmd.name, 'task');
    assert.deepEqual(cmd.args, ['add']);
    assert.deepEqual(cmd.flags, { name: 'x', cron: '0/5 * * * * ?' });
    assert.equal(cmd.flags.cron, '0/5 * * * * ?');
    assert.equal(cmd.raw, 'task add --name x --cron "0/5 * * * * ?"');
  });

  it('keeps a single-quoted value in one piece', () => {
    // 单引号同样要保护：路径里带空格时（`config/my config.yaml`）不能被拆成两个 token。
    const cmd = parseCommand("start 'config/my config.yaml'");
    assert.equal(cmd.name, 'start');
    assert.deepEqual(cmd.args, ['config/my config.yaml']);
    assert.deepEqual(cmd.flags, {});
  });

  it('parses a flag value wrapped in quotes', () => {
    const cmd = parseCommand('start --config "config/node 1.yaml"');
    assert.equal(cmd.flags.config, 'config/node 1.yaml');
  });

  it('supports --flag=value in REPL input', () => {
    const cmd = parseCommand('trigger --job=job-1 --node=node-01');
    assert.deepEqual(cmd.flags, { job: 'job-1', node: 'node-01' });
  });

  it('treats a trailing flag as a boolean', () => {
    const cmd = parseCommand('stop --all');
    assert.deepEqual(cmd.flags, { all: true });
  });

  it('parses short flags in REPL input', () => {
    const cmd = parseCommand('start -c config/node1.yaml');
    assert.deepEqual(cmd.flags, { c: 'config/node1.yaml' });
  });

  it('tolerates repeated whitespace between tokens', () => {
    const cmd = parseCommand('stop    --all\t--force');
    assert.deepEqual(cmd.flags, { all: true, force: true });
  });

  it('returns an empty command for blank input', () => {
    // 空输入（回车、全空格）必须走安全路径：name 为空，调用方据此忽略，不能抛错。
    const empty: ParsedCommand = { name: '', args: [], flags: {}, raw: '' };
    assert.deepEqual(parseCommand(''), empty);
    assert.deepEqual(parseCommand('   '), empty);
    assert.deepEqual(parseCommand('\t\n'), empty);
  });

  it('keeps the raw text trimmed', () => {
    const cmd = parseCommand('  status  ');
    assert.equal(cmd.name, 'status');
    assert.equal(cmd.raw, 'status');
  });
});

describe('resolveConfigFileFromParsed', () => {
  it('uses the --config flag value', () => {
    assert.equal(
      resolveConfigFileFromParsed(parsedCommand([], { config: 'config/node1.yaml' })),
      'config/node1.yaml'
    );
  });

  it('prefers --config over -c', () => {
    assert.equal(
      resolveConfigFileFromParsed(parsedCommand([], { config: 'a.yaml', c: 'b.yaml' })),
      'a.yaml'
    );
  });

  it('falls back to -c when --config is absent', () => {
    assert.equal(resolveConfigFileFromParsed(parsedCommand([], { c: 'b.yaml' })), 'b.yaml');
  });

  it('trims the flag value', () => {
    assert.equal(
      resolveConfigFileFromParsed(parsedCommand([], { config: '  node1.yaml  ' })),
      'node1.yaml'
    );
  });

  it('ignores blank flag values and uses the positional argument', () => {
    // 空白串不能当成路径；此时应继续看位置参数，而不是返回空串导致后续静默回退。
    assert.equal(
      resolveConfigFileFromParsed(parsedCommand(['node1.yaml'], { config: '   ' })),
      'node1.yaml'
    );
  });

  it('ignores boolean flags and uses the positional argument', () => {
    assert.equal(
      resolveConfigFileFromParsed(parsedCommand(['node1.yaml'], { config: true })),
      'node1.yaml'
    );
  });

  it('returns undefined when nothing usable is present', () => {
    assert.equal(resolveConfigFileFromParsed(parsedCommand([], {})), undefined);
    assert.equal(resolveConfigFileFromParsed(parsedCommand(['--weird'], {})), undefined);
  });
});
