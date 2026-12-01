import React, { useEffect, useState } from 'react';
import { Box, Text, useApp } from 'ink';
import Spinner from 'ink-spinner';
import { CommandOutput } from './CommandOutput';
import * as CommandExecutor from '../services/CommandExecutor';
import { exitWithCommandStatus } from '../services/exitCode';

/** `rs doctor`：一次性诊断面板。 */
export const DoctorPanel: React.FC = () => {
  const { exit } = useApp();
  const [result, setResult] = useState<CommandExecutor.CommandResult | null>(null);

  useEffect(() => {
    let cancelled = false;
    CommandExecutor.doctor().then((outcome) => {
      if (!cancelled) {
        setResult(outcome);
        setTimeout(() => exitWithCommandStatus(exit, outcome.status), 500);
      }
    });
    return () => { cancelled = true; };
  }, [exit]);

  if (!result) {
    return (
      <CommandOutput title="RanScheduler Doctor" status="info">
        <Box>
          <Text color="cyan"><Spinner type="dots" /></Text>
          <Text> Checking engines, runtimes and storage...</Text>
        </Box>
      </CommandOutput>
    );
  }

  return (
    <CommandOutput title="RanScheduler Doctor" status={result.status}>
      <Box flexDirection="column">
        {result.output.split('\n').map((line, i) => (
          <Text key={i} color={line.startsWith('[FAIL]') ? 'red' : line.startsWith('[WARN]') ? 'yellow' : undefined}>
            {line}
          </Text>
        ))}
      </Box>
    </CommandOutput>
  );
};
