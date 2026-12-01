import React, { useState, useCallback } from 'react';
import { Box, Text, useInput, useApp } from 'ink';
import { parseCommand, resolveConfigFileFromParsed, ParsedCommand } from '../services/CommandParser';
import * as CommandExecutor from '../services/CommandExecutor';
import { getCompletions, CompletionSuggestion } from '../services/TabCompletion';
import { Logo } from './Logo';
import { Dashboard } from './Dashboard';
import { LogStream } from './LogStream';
import { normalizeLogType, LogTypeFilter } from '../services/logStream';
import { Wizard } from './Wizard';
import { HistoryBlock } from './HistoryBlock';
import { CompletionMenu } from './CompletionMenu';
import { EngineService, IS_PACKAGED } from '../services/engineService';
import { sanitizePastedText } from '../services/paste';

export interface HistoryEntry {
  id: string;
  type: 'command' | 'system';
  input?: string;
  output: string | React.ReactNode;
  status: 'success' | 'error' | 'info' | 'pending';
  timestamp: Date;
}

type ShellMode = 'shell' | 'dashboard' | 'logs' | 'wizard';

let historyCounter = 0;
function nextId() {
  return `h-${++historyCounter}`;
}

export const ReplShell: React.FC = () => {
  const [mode, setMode] = useState<ShellMode>('shell');
  const [history, setHistory] = useState<HistoryEntry[]>([]);
  const [input, setInput] = useState('');
  const [cursorPos, setCursorPos] = useState(0);
  const [historyIndex, setHistoryIndex] = useState(-1);
  const [showLogo, setShowLogo] = useState(true);
  const [logNodeId, setLogNodeId] = useState<string>('');
  const [logJobId, setLogJobId] = useState<string>('');
  const [logType, setLogType] = useState<LogTypeFilter>('All');
  const [logAllNodes, setLogAllNodes] = useState(false);
  const [completions, setCompletions] = useState<CompletionSuggestion[]>([]);
  const [showCompletions, setShowCompletions] = useState(false);
  const [completionIndex, setCompletionIndex] = useState(0);
  const { exit } = useApp();

  const getCommandHistory = useCallback(() => {
    return history.filter((h) => h.type === 'command' && h.input).map((h) => h.input!);
  }, [history]);

  const pushEntry = useCallback((entry: Omit<HistoryEntry, 'id' | 'timestamp'>) => {
    const id = nextId();
    setShowLogo(false);
    setHistory((prev) => {
      const next = [...prev, { ...entry, id, timestamp: new Date() }];
      if (next.length > 1000) next.shift();
      return next;
    });
    return id;
  }, []);

  const updateEntry = useCallback((id: string, update: Partial<Omit<HistoryEntry, 'id'>>) => {
    setHistory((prev) => prev.map((e) => (e.id === id ? { ...e, ...update } : e)));
  }, []);

  const insertCompletion = useCallback((value: string) => {
    const trimmed = input.trimStart();
    const tokens = trimmed.split(/\s+/);
    const lastToken = tokens[tokens.length - 1];

    if (tokens.length === 1 && !lastToken.startsWith('-')) {
      // Command completion
      const newInput = value + ' ';
      setInput(newInput);
      setCursorPos(newInput.length);
    } else if (lastToken.startsWith('-')) {
      // Flag completion — replace partial flag
      tokens[tokens.length - 1] = value;
      const newInput = tokens.join(' ') + ' ';
      setInput(newInput);
      setCursorPos(newInput.length);
    } else {
      // New flag after command/args
      const newInput = trimmed + ' ' + value + ' ';
      setInput(newInput);
      setCursorPos(newInput.length);
    }
  }, [input]);

  const executeBackgroundCommand = useCallback(async (raw: string, cmd: ParsedCommand) => {
    const pendingId = pushEntry({
      type: 'command',
      input: raw,
      output: 'Working...',
      status: 'pending',
    });

    let result: CommandExecutor.CommandResult;

    try {
      switch (cmd.name) {
        case 'start':
          result = await CommandExecutor.startEngine(resolveConfigFileFromParsed(cmd) ?? '');
          break;
        case 'stop':
          result = await CommandExecutor.stopNodes({
            all: !!cmd.flags.all,
            force: !!cmd.flags.force,
            node: typeof cmd.flags.node === 'string' ? cmd.flags.node : undefined,
          });
          break;
        case 'status':
          result = await CommandExecutor.getStatus(cmd.flags.json === true);
          break;
        case 'doctor':
          result = await CommandExecutor.doctor();
          break;
        case 'restart':
          result = await CommandExecutor.restartNode(
            resolveConfigFileFromParsed(cmd) ?? '',
            typeof cmd.flags.node === 'string' ? cmd.flags.node : undefined
          );
          break;
        case 'trigger':
          result = await CommandExecutor.triggerJob(
            String(cmd.flags.job || cmd.flags.j || ''),
            String(cmd.flags.node || cmd.flags.n || ''),
            cmd.flags.wait === true
          );
          break;
        default:
          result = { output: `Unknown command: ${cmd.name}. Type 'help' for available commands.`, status: 'error' };
      }
    } catch (err: any) {
      result = { output: `Error: ${err.message}`, status: 'error' };
    }

    updateEntry(pendingId, { output: result.output, status: result.status });
  }, [pushEntry, updateEntry]);

  const executeCommand = useCallback(async (raw: string) => {
    if (!raw.trim()) return;

    const cmd = parseCommand(raw);

    if (cmd.name === 'exit' || cmd.name === 'quit') {
      pushEntry({ type: 'system', output: 'Goodbye!', status: 'info' });
      setTimeout(() => exit(), 500);
      return;
    }

    if (cmd.name === 'clear') {
      setHistory([]);
      setShowLogo(true);
      setHistoryIndex(-1);
      return;
    }

    if (cmd.name === 'help' || cmd.name === '') {
      pushEntry({ type: 'system', output: helpText, status: 'info' });
      return;
    }

    if (cmd.name === 'monitor') {
      setMode('dashboard');
      return;
    }

    // task add|list|rm：与 `rs task ...` 共用同一批执行函数
    if (cmd.name === 'task') {
      const action = cmd.args[0] || 'list';
      const pendingId = pushEntry({
        type: 'command',
        input: raw,
        output: 'Working...',
        status: 'pending',
      });

      let result: CommandExecutor.CommandResult;
      if (action === 'add') {
        // 传原始片段而不是解析后的旗标：cron 这类带空格的值由引号保护，
        // 解析成旗标表之后就丢了这层保护
        result = await CommandExecutor.addTask(raw.replace(/^task\s+\w+\s*/i, ''));
      } else if (action === 'rm' || action === 'remove' || action === 'delete') {
        result = await CommandExecutor.removeTask(raw.replace(/^task\s+\w+\s*/i, ''));
      } else if (action === 'list' || action === 'ls') {
        result = await CommandExecutor.listTasks(
          typeof cmd.flags.node === 'string' ? cmd.flags.node : undefined,
          cmd.flags.json === true
        );
      } else if (action === 'history' || action === 'show') {
        result = await CommandExecutor.getTaskHistory(raw.replace(/^task\s+\w+\s*/i, ''));
      } else if (action === 'update') {
        result = await CommandExecutor.updateTask(raw.replace(/^task\s+\w+\s*/i, ''));
      } else if (action === 'enable') {
        result = await CommandExecutor.enableTask(raw.replace(/^task\s+\w+\s*/i, ''));
      } else if (action === 'disable') {
        result = await CommandExecutor.disableTask(raw.replace(/^task\s+\w+\s*/i, ''));
      } else {
        result = {
          output:
            `Unknown task action '${action}'.\n` +
            '  task add --name <name> --cron "<expr>" [--type memory|http|dll]\n' +
            '  task list\n' +
            '  task show <jobId>\n' +
            '  task history <jobId> [--limit 20]\n' +
            '  task update --id <jobId> [...]\n' +
            '  task enable|disable --id <jobId>\n' +
            '  task rm --id <jobId>',
          status: 'error',
        };
      }

      updateEntry(pendingId, { output: result.output, status: result.status });
      return;
    }

    if (cmd.name === 'logs') {
      setLogNodeId(String(cmd.flags.node || cmd.flags.n || ''));
      setLogJobId(String(cmd.flags.job || cmd.flags.j || ''));
      setLogType(normalizeLogType(cmd.flags.type || cmd.flags.t));
      setLogAllNodes(cmd.flags.all === true || cmd.flags.a === true);
      setMode('logs');
      return;
    }

    if (
      cmd.name === 'start' &&
      (Boolean(cmd.flags.foreground) || Boolean(cmd.flags.attach) || Boolean(cmd.flags.f))
    ) {
      pushEntry({
        type: 'command',
        input: raw,
        output:
          '前台模式请在系统终端里执行：rs start <config.yaml> --foreground\n' +
          '（REPL 独占终端，无法把引擎日志接进来）',
        status: 'error',
      });
      return;
    }

    if (cmd.name === 'start' && !resolveConfigFileFromParsed(cmd)) {
      // 打包版没有仓库/向导落盘位置：直接默认内存模式，双击 exe 后输入 start 即可
      if (IS_PACKAGED) {
        cmd.flags.config = 'memory.yaml';
      } else {
        setMode('wizard');
        return;
      }
    }

    setHistoryIndex(-1);
    await executeBackgroundCommand(raw, cmd);
  }, [exit, pushEntry, executeBackgroundCommand]);

  useInput((char, key) => {
    if (mode !== 'shell') return;

    if (key.tab) {
      const comps = getCompletions(input);
      if (comps.length === 1) {
        insertCompletion(comps[0].value);
        setShowCompletions(false);
      } else if (comps.length > 0) {
        setCompletions(comps);
        setShowCompletions(true);
        setCompletionIndex(0);
      }
      return;
    }

    if (showCompletions) {
      if (key.upArrow) {
        setCompletionIndex((i) => (i - 1 + completions.length) % completions.length);
        return;
      }
      if (key.downArrow) {
        setCompletionIndex((i) => (i + 1) % completions.length);
        return;
      }
      if (key.return) {
        insertCompletion(completions[completionIndex].value);
        setShowCompletions(false);
        return;
      }
      if (key.escape) {
        setShowCompletions(false);
        return;
      }
    }

    if (key.return) {
      executeCommand(input);
      setInput('');
      setCursorPos(0);
      setHistoryIndex(-1);
      setShowCompletions(false);
      return;
    }

    if (key.ctrl && char === 'c') {
      if (input) {
        setInput('');
        setCursorPos(0);
        setHistoryIndex(-1);
        setShowCompletions(false);
      } else {
        pushEntry({ type: 'system', output: '^C', status: 'info' });
      }
      return;
    }

    if (key.ctrl && char === 'l') {
      setHistory([]);
      setShowLogo(true);
      setHistoryIndex(-1);
      setShowCompletions(false);
      return;
    }

    if (key.upArrow) {
      const cmds = getCommandHistory();
      const newIndex = Math.min(historyIndex + 1, cmds.length - 1);
      if (newIndex >= 0 && cmds.length > 0) {
        const reversed = [...cmds].reverse();
        const text = reversed[newIndex] || '';
        setInput(text);
        setCursorPos(text.length);
        setHistoryIndex(newIndex);
      }
      return;
    }

    if (key.downArrow) {
      const cmds = getCommandHistory();
      const newIndex = Math.max(historyIndex - 1, -1);
      if (newIndex >= 0 && cmds.length > 0) {
        const reversed = [...cmds].reverse();
        const text = reversed[newIndex] || '';
        setInput(text);
        setCursorPos(text.length);
        setHistoryIndex(newIndex);
      } else {
        setInput('');
        setCursorPos(0);
        setHistoryIndex(-1);
      }
      return;
    }

    if (key.leftArrow) {
      setCursorPos((p) => Math.max(0, p - 1));
      return;
    }

    if (key.rightArrow) {
      setCursorPos((p) => Math.min(input.length, p + 1));
      return;
    }

    if (key.backspace || key.delete) {
      if (cursorPos > 0) {
        const newInput = input.slice(0, cursorPos - 1) + input.slice(cursorPos);
        setInput(newInput);
        setCursorPos(cursorPos - 1);
      }
      return;
    }

    // 粘贴时 char 是整段文本（甚至带 bracketed-paste 标记），不能再按单字符判断
    const pasted = sanitizePastedText(char);
    if (pasted) {
      const newInput = input.slice(0, cursorPos) + pasted + input.slice(cursorPos);
      setInput(newInput);
      setCursorPos(cursorPos + pasted.length);
      setShowCompletions(false);
    }
  });

  if (mode === 'dashboard') {
    return <Dashboard onExit={() => setMode('shell')} />;
  }

  if (mode === 'logs') {
    return <LogStream nodeId={logNodeId} jobId={logJobId} logType={logType} allNodes={logAllNodes} onExit={() => setMode('shell')} />;
  }

  if (mode === 'wizard') {
    return (
      <Wizard
        onExit={() => setMode('shell')}
        onComplete={() => setMode('shell')}
      />
    );
  }

  const beforeCursor = input.slice(0, cursorPos);
  const atCursor = input[cursorPos] || ' ';
  const afterCursor = input.slice(cursorPos + 1);

  return (
    <Box flexDirection="column" height={process.stdout.rows || 24}>
      <Box flexDirection="column" flexGrow={1} overflow="hidden">
        {showLogo && (
          <Box marginBottom={1} flexDirection="column">
            <Box flexDirection="row">
              <Logo small />
              <Text dimColor>  RanScheduler — Distributed Job Scheduler</Text>
            </Box>
            <Box marginLeft={2}>
              <Text dimColor>Type 'help' for available commands</Text>
            </Box>
          </Box>
        )}

        {history.map((entry) => (
          <Box key={entry.id} flexDirection="column" marginY={0}>
            {entry.type === 'command' && entry.input && (
              <Box>
                <Text bold color="cyan">rs{'>'} </Text>
                <Text>{entry.input}</Text>
              </Box>
            )}
            {entry.output && (
              <Box marginLeft={2} flexDirection="column">
                {typeof entry.output === 'string' ? (
                  <HistoryBlock status={entry.status}>
                    {entry.output.split('\n').map((line, i) => (
                      <Text
                        key={i}
                        color={
                          entry.status === 'error' ? 'red' :
                          entry.status === 'success' ? 'green' :
                          entry.status === 'pending' ? 'yellow' :
                          'white'
                        }
                      >
                        {line}
                      </Text>
                    ))}
                  </HistoryBlock>
                ) : (
                  entry.output
                )}
              </Box>
            )}
          </Box>
        ))}
      </Box>

      <Box marginTop={1}>
        <Text bold color="cyan">rs{'>'} </Text>
        <Text>{beforeCursor}</Text>
        <Text backgroundColor="cyan" color="black">{atCursor}</Text>
        <Text>{afterCursor}</Text>
      </Box>

      {showCompletions && (
        <CompletionMenu suggestions={completions} selectedIndex={completionIndex} />
      )}
    </Box>
  );
};

const helpText = `
Available commands:
  start [FILE] [--config FILE] [--foreground]
                            Start engine (wizard / config / foreground)
  stop [--all] [--node ID]  Stop the running node (--all stops every node)
  restart --config FILE     Restart a node
  status                    Show cluster status
  monitor                   Open real-time dashboard
  logs --node NODE          Tail node logs
  task list                 List the engine's jobs
  task add --name N --cron "0/10 * * * * ?" [--type memory|http|dll] [--url U] [--assembly A --handler H]
  task rm --id JOBID        Remove a job
  trigger --job ID          Manually trigger a job
  clear                     Clear screen
  exit                      Exit CLI
`;
