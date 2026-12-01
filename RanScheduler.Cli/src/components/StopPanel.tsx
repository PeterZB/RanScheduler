import React, { useState, useEffect } from 'react';
import { Box, Text, useApp } from 'ink';
import Spinner from 'ink-spinner';
import { CommandOutput } from './CommandOutput';
import * as CommandExecutor from '../services/CommandExecutor';
import { exitWithCommandStatus } from '../services/exitCode';

interface StopPanelProps {
  force: boolean;
  all: boolean;
  node?: string;
}

/**
 * `rs stop` 的一次性面板。
 *
 * 刻意不自己实现停止逻辑，而是调 CommandExecutor.stopNodes——与 REPL 里的 `stop` 命令同一份实现。
 * 这里曾经自带一套（还要求必须 `--all`），于是同一个命令在两个入口行为不一样。
 */
export const StopPanel: React.FC<StopPanelProps> = ({ force, all, node }) => {
  const { exit } = useApp();
  const [result, setResult] = useState<CommandExecutor.CommandResult | null>(null);

  useEffect(() => {
    let cancelled = false;

    CommandExecutor.stopNodes({ all, force, node }).then((outcome) => {
      if (!cancelled) {
        setResult(outcome);
        setTimeout(() => exitWithCommandStatus(exit, outcome.status), 300);
      }
    });

    return () => {
      cancelled = true;
    };
  }, [all, force, node, exit]);

  if (!result) {
    return (
      <CommandOutput title="Stopping Nodes" status="info">
        <Box>
          <Text color="cyan"><Spinner type="dots" /></Text>
          <Text> Stopping...</Text>
        </Box>
      </CommandOutput>
    );
  }

  return (
    <CommandOutput title="Stopping Nodes" status={result.status}>
      <Box flexDirection="column">
        {result.output.split('\n').map((line, i) => (
          <Text key={i}>{line}</Text>
        ))}
      </Box>
    </CommandOutput>
  );
};
