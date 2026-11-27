#!/usr/bin/env node
import React from 'react';
import { render } from 'ink';
import { App } from './app';
import { ReplShell } from './components/ReplShell';
import { resolveConfigFile } from './services/CommandParser';
import { EngineService, IS_PACKAGED } from './services/engineService';

/**
 * 命令分发。
 *
 * 带子命令时走 `App`（一次性执行、跑完自己退出），不带子命令时进交互式 REPL。
 * 菜单、补全与 REPL 里那套命令表在 `ReplShell`；`App` 是同一批命令的非交互入口，
 * 两者共用 `services/CommandExecutor`。
 *
 * `rs start --foreground`（别名 `-f` / `--attach`）是唯一的例外：它要长时间占住终端、
 * 把引擎日志原样留在屏幕上，和 Ink 抢 stdout 只会互相覆盖，所以走纯文本路径，不进 Ink。
 */
const [command, ...args] = process.argv.slice(2);

// 前台旗标先摘掉再解析：否则 "--foreground config.yaml" 会把配置路径当成旗标值吞掉
const FOREGROUND_FLAGS = new Set(['--foreground', '--attach', '-f']);
const wantsForeground = command === 'start' && args.some((arg) => FOREGROUND_FLAGS.has(arg));
const startArgs = wantsForeground ? args.filter((arg) => !FOREGROUND_FLAGS.has(arg)) : args;

if (wantsForeground) {
  runForegroundStart(startArgs)
    .then((code) => process.exit(code))
    .catch((err: any) => {
      console.error('\n启动失败：' + (err?.message || err));
      process.exit(1);
    });
} else if (!command) {
  render(<ReplShell />);
} else {
  render(<App command={command} args={args} />);
}

/**
 * 前台启动：引擎进程与当前终端共享 stdin/stdout/stderr，Ctrl+C 停止。
 *
 * 退出码沿用引擎进程的退出码；无论正常退出、Ctrl+C 还是被 `rs stop` 停掉，
 * 都会清掉 pid/config 记录，避免下次启动被误判为"already running"。
 */
async function runForegroundStart(argv: string[]): Promise<number> {
  const configFile = resolveConfigFile(argv) ?? (IS_PACKAGED ? 'memory.yaml' : '');
  if (!configFile) {
    console.error('需要配置文件：rs start <config.yaml> --foreground');
    return 2;
  }

  const { node, exit, close } = await EngineService.startNodeForeground(configFile, (phase) => {
    if (phase === 'building') {
      console.log('· 准备引擎（构建 / 解包）...');
    } else if (phase === 'spawning') {
      console.log('· 启动引擎进程...');
    }
  });

  console.log('');
  console.log('RanScheduler 引擎已在前台运行，Ctrl+C 停止');
  console.log('  Node ID:    ' + node.nodeId);
  console.log('  Config:     ' + node.configFile);
  console.log('  Port:       ' + node.port);
  console.log('  Admin Port: ' + node.adminPort);
  console.log('  PID:        ' + node.pid);
  console.log('');
  console.log('另一个终端仍可执行：rs status · rs logs · rs stop --node ' + node.nodeId);
  console.log('');

  let stopping = false;
  const shutdown = (reason: string) => {
    if (stopping) {
      return;
    }
    stopping = true;
    console.log('\n收到 ' + reason + '，正在停止引擎（最多等 15 秒）...');
    // 引擎自己会处理 Ctrl+C；15 秒还没退就强杀，避免终端卡住
    const timer = setTimeout(() => {
      if (node.process.exitCode === null) {
        node.process.kill();
      }
    }, 15_000);
    timer.unref?.();
  };

  process.on('SIGINT', () => shutdown('Ctrl+C'));
  process.on('SIGTERM', () => shutdown('SIGTERM'));
  process.on('SIGHUP', () => shutdown('SIGHUP'));

  try {
    const code = await exit;
    return code;
  } finally {
    close();
    console.log('引擎已退出，pid/config 记录已清理。');
  }
}
