import React, { useState } from 'react';
import { Box, Text, useApp } from 'ink';
import { Dashboard } from './components/Dashboard';
import { Wizard } from './components/Wizard';
import { LogStream } from './components/LogStream';
import { StartPanel } from './components/StartPanel';
import { StopPanel } from './components/StopPanel';
import { StatusPanel } from './components/StatusPanel';
import { DoctorPanel } from './components/DoctorPanel';
import { RestartPanel } from './components/RestartPanel';
import { TriggerPanel } from './components/TriggerPanel';
import { TaskPanel } from './components/TaskPanel';
import { Logo } from './components/Logo';
import { parseArgv, resolveConfigFile } from './services/CommandParser';
import { IS_PACKAGED } from './services/engineService';
import { followLogsPlain } from './services/plainLogView';
import { normalizeLogType, LogTypeFilter } from './services/logStream';

interface AppProps {
  command: string;
  args: string[];
}

export const App: React.FC<AppProps> = ({ command, args }) => {
  // Interactive commands — full-screen TUI
  if (command === 'monitor') {
    return <Dashboard />;
  }

  if (command === 'logs') {
    const { flags } = parseArgv(args);
    const nodeId = typeof flags.node === 'string' ? flags.node : typeof flags.n === 'string' ? flags.n : '';
    const seconds = typeof flags.seconds === 'string' ? parseInt(flags.seconds, 10) || 0 : 0;
    const logType = normalizeLogType(flags.type ?? flags.t);
    const allNodes = flags.all === true || flags.a === true;
    const jobId = typeof flags.job === 'string' ? flags.job : typeof flags.j === 'string' ? flags.j : '';

    // 纯文本模式：管道、CI、`rs logs > file` 里 Ink 的 raw mode 不可用会直接报错；
    // --plain 显式要求，--seconds 隐含它（脚本里必须给超时，否则会一直跟下去）
    if (flags.plain === true || seconds > 0) {
      followLogsPlain(nodeId, seconds, logType, allNodes, jobId).then((code) => process.exit(code));
      return <Text>Streaming logs…</Text>;
    }

    return <LogStreamInteractive nodeId={nodeId} jobId={jobId} logType={logType} allNodes={allNodes} />;
  }

  // task add|list|rm：子命令 + 旗标，交给一次性面板执行
  if (command === 'task') {
    // 按 argv 逐项解析，不要拼回字符串：OS 已经把引号去掉，
    // `--cron "0/5 * * * * ?"` 到这里是 ['--cron', '0/5 * * * * ?']，
    // 拼回去会把这项里的空格重新变成分隔符
    const { args: positionals, flags } = parseArgv(args);
    const action = positionals[0] || 'list';
    const rawArgs = args.slice(args.indexOf(action) + 1);
    return <TaskPanel action={action} flags={flags} rawArgs={rawArgs} />;
  }

  // Background commands — show result then exit
  if (command === 'start') {
    // --config/-c 与位置参数都认（rs start config/single.yaml 是最常见的写法）。
    // 以前只认 --config，位置参数被静默丢掉：打包版于是回落到默认 memory.yaml，
    // 用户以为启动的是 single.yaml，实际跑的是内存模式。
    const { flags } = parseArgv(args);
    if (flags.wizard === true) {
      return (
        <Wizard
          onExit={() => process.exit(0)}
          onComplete={() => process.exit(0)}
        />
      );
    }

    const configFile = resolveConfigFile(args);
    if (configFile) {
      return <StartPanel configFile={configFile} />;
    }
    if (IS_PACKAGED) {
      // 打包版没有仓库/向导落盘位置：直接默认内存模式，双击后 rs start 即可
      return <StartPanel configFile="memory.yaml" />;
    }
    return (
      <Wizard
        onExit={() => process.exit(0)}
        onComplete={() => process.exit(0)}
      />
    );
  }

  if (command === 'stop') {
    const { flags } = parseArgv(args);
    return (
      <StopPanel
        force={flags.force === true}
        all={flags.all === true}
        node={typeof flags.node === 'string' ? flags.node : undefined}
      />
    );
  }

  if (command === 'status') {
    const { flags } = parseArgv(args);
    return <StatusPanel json={flags.json === true} />;
  }

  if (command === 'doctor') {
    return <DoctorPanel />;
  }

  if (command === 'restart') {
    const configFile = resolveConfigFile(args) ?? '';
    const { flags } = parseArgv(args);
    const nodeId = typeof flags.node === 'string' ? flags.node : typeof flags.n === 'string' ? flags.n : undefined;
    return <RestartPanel configFile={configFile} nodeId={nodeId} />;
  }

  if (command === 'trigger') {
    const jobIndex = args.findIndex((a) => a === '--job' || a === '-j');
    const nodeIndex = args.findIndex((a) => a === '--node' || a === '-n');
    const jobId = jobIndex >= 0 ? args[jobIndex + 1] : '';
    const nodeId = nodeIndex >= 0 ? args[nodeIndex + 1] : '';
    return <TriggerPanel jobId={jobId} nodeId={nodeId} wait={args.includes('--wait')} />;
  }

  return <HelpText />;
};

const LogStreamInteractive: React.FC<{ nodeId: string; jobId: string; logType: LogTypeFilter; allNodes: boolean }> = ({ nodeId, jobId, logType, allNodes }) => {
  const { exit } = useApp();
  return (
    <Box flexDirection="column" height={process.stdout.rows || 24}>
      <Box height={3} borderStyle="single" justifyContent="center" alignItems="center">
        <Text bold color="cyan">RanScheduler Log Viewer ({allNodes ? 'all nodes' : 'single node'} · {logType}{jobId ? ` · job ${jobId}` : ''})</Text>
      </Box>
      <Box flexGrow={1}>
        <LogStream nodeId={nodeId} jobId={jobId} logType={logType} allNodes={allNodes} />
      </Box>
      <Box height={3} borderStyle="single" paddingX={1}>
        <Text dimColor>Press Q to quit</Text>
      </Box>
    </Box>
  );
};

const HelpText: React.FC = () => {
  return (
    <Box flexDirection="column" padding={1}>
      <Logo />
      <Box marginTop={1}>
        <Text>Usage: rs &lt;command&gt; [options]</Text>
      </Box>
      <Box marginTop={1} flexDirection="column">
        <Text bold>Commands:</Text>
        <Box marginLeft={2} flexDirection="column">
          <Text>  rs start                  Start engine (wizard in source mode; memory when packaged)</Text>
          <Text>  rs start --wizard         Interactive setup wizard</Text>
          <Text>  rs start --config FILE    Start engine with config</Text>
          <Text>  rs monitor                Open real-time dashboard</Text>
          <Text>  rs stop --all             Stop all nodes</Text>
          <Text>  rs restart --config FILE  Restart a node</Text>
          <Text>  rs restart --node NODE    Restart one node (uses its recorded config)</Text>
          <Text>  rs status                 Show cluster status</Text>
          <Text>  rs status --json          Machine-readable status</Text>
          <Text>  rs doctor                 Check engines, runtimes and storage</Text>
          <Text>  rs logs --node NODE       Tail node logs</Text>
          <Text>  rs logs --all            Aggregate logs from all nodes ([node-id] prefix)</Text>
          <Text>  rs logs --type system|job  Filter system / job logs (default all)</Text>
          <Text>  rs logs --job JOBID       Only show one job's logs</Text>
          <Text>  rs task list              List the engine's jobs</Text>
          <Text>  rs task show JOBID        Show recent execution history</Text>
          <Text>  rs task update --id JOBID [--cron ...] [--timeout N]</Text>
          <Text>  rs task enable|disable --id JOBID</Text>
          <Text>  rs task add --name N --cron "0/10 * * * * ?" [--type memory|http|dll]</Text>
          <Text>  rs task add ... --type python --script FILE [--args-json JSON]</Text>
          <Text>  rs task add ... --type go --binary FILE</Text>
          <Text>  rs task add ... --type java --jar FILE [--class MAIN]</Text>
          <Text>  rs task add ... [--timeout SEC] [--once] [--concurrency allow|forbid]</Text>
          <Text>  rs task rm --id JOBID     Remove a job</Text>
          <Text>  rs trigger --job ID       Manually trigger a job</Text>
          <Text>  rs trigger --job ID --wait  Wait for this execution's result</Text>
        </Box>
      </Box>
    </Box>
  );
};
