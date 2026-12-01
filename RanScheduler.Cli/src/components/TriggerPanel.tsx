import React, { useState, useEffect } from 'react';
import { Box, Text, useApp } from 'ink';
import Spinner from 'ink-spinner';
import { CommandOutput } from './CommandOutput';
import * as CommandExecutor from '../services/CommandExecutor';
import { exitWithCommandStatus } from '../services/exitCode';

interface TriggerPanelProps {
  jobId: string;
  nodeId: string;
  wait?: boolean;
}

export const TriggerPanel: React.FC<TriggerPanelProps> = ({ jobId, nodeId, wait = false }) => {
  const { exit } = useApp();
  const [result, setResult] = useState<CommandExecutor.CommandResult | null>(null);

  useEffect(() => {
    let cancelled = false;
    CommandExecutor.triggerJob(jobId, nodeId || undefined, wait).then((outcome) => {
      if (!cancelled) {
        setResult(outcome);
        setTimeout(() => exitWithCommandStatus(exit, outcome.status), 1000);
      }
    });
    return () => { cancelled = true; };
  }, [jobId, nodeId, wait, exit]);

  if (!result) {
    return (
      <CommandOutput title="Trigger Job" status="info">
        <Box>
          <Text color="cyan"><Spinner type="dots" /></Text>
          <Text> {wait ? 'Triggering and waiting for result' : 'Triggering'} {jobId}...</Text>
        </Box>
      </CommandOutput>
    );
  }

  return (
    <CommandOutput title="Trigger Job" status={result.status}>
      {result.output.split('\n').map((line, i) => <Text key={i}>{line}</Text>)}
    </CommandOutput>
  );
};
