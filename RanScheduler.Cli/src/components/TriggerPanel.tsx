import React, { useState, useEffect } from 'react';
import { Box, Text, useApp } from 'ink';
import Spinner from 'ink-spinner';
import { CommandOutput } from './CommandOutput';
import { EngineService } from '../services/engineService';
import { AdminGrpcClient } from '../services/grpcClient';

interface TriggerPanelProps {
  jobId: string;
  nodeId: string;
}

export const TriggerPanel: React.FC<TriggerPanelProps> = ({ jobId, nodeId }) => {
  const { exit } = useApp();
  const [result, setResult] = useState<{ success: boolean; message: string } | null>(null);

  useEffect(() => {
    async function trigger() {
      if (!jobId) {
        setResult({ success: false, message: 'Please specify --job <jobId>' });
        return;
      }

      const nodes = EngineService.getDiscoveredNodes();
      if (nodes.length === 0) {
        setResult({ success: false, message: 'No nodes running' });
        return;
      }

      const targetNode = nodeId ? nodes.find((n) => n.nodeId === nodeId) : nodes[0];
      if (!targetNode) {
        setResult({ success: false, message: `Node ${nodeId || '(default)'} not found` });
        return;
      }

      try {
        const client = new AdminGrpcClient({ host: 'localhost', port: targetNode.adminPort });
        const res = await client.triggerJob(jobId);
        client.close();
        setResult({ success: true, message: `${targetNode.nodeId}: ${res.message || 'OK'}` });
      } catch (err: any) {
        setResult({ success: false, message: `${targetNode.nodeId}: ${err.message}` });
      }
    }

    trigger();
  }, [jobId, nodeId]);

  useEffect(() => {
    if (result) {
      setTimeout(() => exit(), 1000);
    }
  }, [result, exit]);

  if (!result) {
    return (
      <CommandOutput title="Trigger Job" status="info">
        <Box>
          <Text color="cyan"><Spinner type="dots" /></Text>
          <Text> Triggering job {jobId}...</Text>
        </Box>
      </CommandOutput>
    );
  }

  return (
    <CommandOutput
      title="Trigger Job"
      status={result.success ? 'success' : 'error'}
    >
      <Text>{result.message}</Text>
    </CommandOutput>
  );
};
