import React, { useEffect, useState } from 'react';
import { Box, Text, useApp } from 'ink';
import Spinner from 'ink-spinner';
import * as CommandExecutor from '../services/CommandExecutor';
import { exitWithCommandStatus } from '../services/exitCode';

interface TaskPanelProps {
  /** add / list / rm */
  action: string;
  /** 解析后的旗标（list 用） */
  flags: Record<string, string | boolean>;
  /**
   * 子命令之后的原始参数片段（`process.argv` 那一份）。
   *
   * add/rm 用这一段而不是上面那份旗标：`--cron "0/5 * * * * ?"` 的空格由 OS 的引号处理保护，
   * argv 里它就是完整的一项；按空格拼回字符串会让它重新被切开。
   */
  rawArgs?: string[];
}

/**
 * `rs task <add|list|rm>` 的一次性执行面板：跑完把结果打出来再退出。
 *
 * REPL 里的同名命令走 ReplShell → CommandExecutor（共用同一批函数），这里只是非交互入口。
 */
export const TaskPanel: React.FC<TaskPanelProps> = ({ action, flags, rawArgs }) => {
  const [result, setResult] = useState<CommandExecutor.CommandResult | null>(null);
  const { exit } = useApp();

  useEffect(() => {
    let cancelled = false;

    const run = async () => {
      let outcome: CommandExecutor.CommandResult;

      switch (action) {
        case 'add':
          outcome = await CommandExecutor.addTask(rawArgs ?? []);
          break;
        case 'rm':
        case 'remove':
        case 'delete':
          outcome = await CommandExecutor.removeTask(rawArgs ?? []);
          break;
        case 'list':
        case 'ls':
          outcome = await CommandExecutor.listTasks(
            typeof flags.node === 'string' ? flags.node : undefined,
            flags.json === true
          );
          break;
        case 'history':
        case 'show':
          outcome = await CommandExecutor.getTaskHistory(rawArgs ?? []);
          break;
        case 'update':
          outcome = await CommandExecutor.updateTask(rawArgs ?? []);
          break;
        case 'enable':
          outcome = await CommandExecutor.enableTask(rawArgs ?? []);
          break;
        case 'disable':
          outcome = await CommandExecutor.disableTask(rawArgs ?? []);
          break;
        default:
          outcome = {
            output:
              `Unknown task action '${action}'.\n` +
              '  task add --name <name> --cron "<expr>" [--type memory|http|dll] [...]\n' +
              '  task list [--node <nodeId>]\n' +
              '  task show <jobId>\n' +
              '  task history <jobId> [--limit 20]\n' +
              '  task update --id <jobId> [--cron ...] [--retry N]\n' +
              '  task enable|disable --id <jobId>\n' +
              '  task rm --id <jobId>',
            status: 'error',
          };
      }

      if (!cancelled) {
        setResult(outcome);
        setTimeout(() => exitWithCommandStatus(exit, outcome.status), 300);
      }
    };

    run();
    return () => {
      cancelled = true;
    };
  }, [action, flags, exit]);

  if (!result) {
    return (
      <Box>
        <Text color="cyan">
          <Spinner type="dots" />
        </Text>
        <Text> Working...</Text>
      </Box>
    );
  }

  const color = result.status === 'error' ? 'red' : result.status === 'success' ? 'green' : 'white';
  return (
    <Box flexDirection="column" paddingX={1}>
      {result.output.split('\n').map((line, i) => (
        <Text key={i} color={color}>
          {line}
        </Text>
      ))}
    </Box>
  );
};
