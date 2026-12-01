import React, { useState, useEffect } from 'react';
import { Box, Text, useApp } from 'ink';
import Spinner from 'ink-spinner';
import { CommandOutput } from './CommandOutput';
import * as CommandExecutor from '../services/CommandExecutor';
import { exitWithCommandStatus } from '../services/exitCode';

interface RestartPanelProps {
  configFile: string;
  nodeId?: string;
}

/**
 * `rs restart` 的一次性面板。
 *
 * 刻意不自己实现重启逻辑，而是调 CommandExecutor.restartNode——与 REPL 里的 `restart` 命令同一份实现。
 * 这里曾经自带一套：它把配置路径拼成 `<nodeId>.yaml`，只在配置文件恰好叫这个名字、且位于 config/
 * 或仓库根时才找得到，于是在 config/ 之外用绝对路径启动的节点永远重启不了。REPL 那条路径修好之后，
 * 一次性命令仍会走旧逻辑——两份实现正是这类问题的来源（stop 早已并成一份，见 StopPanel 的注释）。
 */
export const RestartPanel: React.FC<RestartPanelProps> = ({ configFile, nodeId }) => {
  const { exit } = useApp();
  const [result, setResult] = useState<CommandExecutor.CommandResult | null>(null);

  useEffect(() => {
    let cancelled = false;

    CommandExecutor.restartNode(configFile || undefined, nodeId).then((outcome) => {
      if (!cancelled) {
        setResult(outcome);
        setTimeout(() => exitWithCommandStatus(exit, outcome.status), outcome.status === 'error' ? 3000 : 1000);
      }
    });

    return () => {
      cancelled = true;
    };
  }, [configFile, nodeId, exit]);

  if (!result) {
    return (
      <CommandOutput title="Restart Node" status="info">
        <Box>
          <Text color="cyan"><Spinner type="dots" /></Text>
          <Text> Restarting...</Text>
        </Box>
      </CommandOutput>
    );
  }

  return (
    <CommandOutput title="Restart Node" status={result.status}>
      <Box flexDirection="column">
        {result.output.split('\n').map((line, i) => (
          <Text key={i}>{line}</Text>
        ))}
      </Box>
    </CommandOutput>
  );
};
