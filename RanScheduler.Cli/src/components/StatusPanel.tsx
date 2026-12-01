import React, { useState, useEffect } from 'react';
import { Box, Text, useApp } from 'ink';
import Spinner from 'ink-spinner';
import { CommandOutput } from './CommandOutput';
import { EngineService } from '../services/engineService';
import { AdminGrpcClient } from '../services/grpcClient';
import * as CommandExecutor from '../services/CommandExecutor';
import { formatRuntimeStatus, RuntimeCapabilityView } from '../services/nodeDisplay';
import { exitWithCommandStatus } from '../services/exitCode';

interface NodeStatus {
  nodeId: string;
  pid: number;
  role: string;
  state: string;
  uptime: number;
  runningJobs: number;
  executedJobs: number;
  totalJobs: number;
  runtimes: any[];
  error?: string;
}

interface StatusPanelProps {
  json?: boolean;
}

export const StatusPanel: React.FC<StatusPanelProps> = ({ json = false }) => {
  const { exit } = useApp();
  const [nodes, setNodes] = useState<NodeStatus[]>([]);
  const [jsonOutput, setJsonOutput] = useState('');
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    if (json) {
      CommandExecutor.getStatus(true).then((result) => {
        setJsonOutput(result.output);
        setLoading(false);
      });
      return;
    }

    async function fetch() {
      const discovered = EngineService.getDiscoveredNodes();
      if (discovered.length === 0) {
        setNodes([]);
        setLoading(false);
        return;
      }

      const results = await Promise.all(
        discovered.map(async (n) => {
          try {
            const client = new AdminGrpcClient({ host: 'localhost', port: n.adminPort });
            const status = await client.getStatus();
            client.close();
            return {
              nodeId: status.node_id || n.nodeId,
              pid: n.pid,
              role: status.node_role || 'Unknown',
              state: status.engine_state || 'Unknown',
              uptime: status.uptime_seconds || 0,
              runningJobs: status.running_jobs || 0,
              executedJobs: status.executed_jobs || status.running_jobs || 0,
              totalJobs: status.total_jobs || 0,
              runtimes: status.runtimes || [],
            };
          } catch (err: any) {
            return {
              nodeId: n.nodeId,
              pid: n.pid,
              role: 'Unknown',
              state: 'Offline',
              uptime: 0,
              runningJobs: 0,
              executedJobs: 0,
              totalJobs: 0,
              runtimes: [],
              error: err.message,
            };
          }
        })
      );

      setNodes(results);
      setLoading(false);
    }

    fetch();
  }, []);

  useEffect(() => {
    if (!loading) {
      setTimeout(() => exitWithCommandStatus(exit, 'success'), 500);
    }
  }, [loading, exit]);

  if (loading) {
    return (
      <CommandOutput title="Cluster Status" status="info">
        <Box>
          <Text color="cyan"><Spinner type="dots" /></Text>
          <Text> Querying nodes...</Text>
        </Box>
      </CommandOutput>
    );
  }

  if (json) {
    return <Text>{jsonOutput || 'Querying nodes...'}</Text>;
  }

  if (nodes.length === 0) {
    return (
      <CommandOutput title="Cluster Status" status="warning">
        <Text>No nodes running</Text>
        <Text dimColor>Use `rs start --config &lt;file&gt;` to start an engine</Text>
      </CommandOutput>
    );
  }

  const formatUptime = (seconds: number) => {
    if (seconds < 60) return `${seconds}s`;
    if (seconds < 3600) return `${Math.floor(seconds / 60)}m`;
    return `${Math.floor(seconds / 3600)}h ${Math.floor((seconds % 3600) / 60)}m`;
  };

  const header = 'Node         Role     State      Uptime Active Ran  PID';
  return (
    <CommandOutput title="Cluster Status" status="success">
      <Box flexDirection="column">
        <Text bold>{header}</Text>
        <Text>{'─'.repeat(57)}</Text>
        {nodes.map((n, i) => (
          <Text key={i}>
            <Text color={n.error ? 'red' : undefined}>{n.nodeId.padEnd(13)}</Text>
            <Text>{n.role.padEnd(9)}</Text>
            <Text color={n.state === 'Running' ? 'green' : 'red'}>
              {`${n.state === 'Running' ? '●' : '○'} ${n.state}`.padEnd(11)}
            </Text>
            <Text>{formatUptime(n.uptime).padEnd(7)}</Text>
            <Text>{String(n.totalJobs).padEnd(7)}</Text>
            <Text>{String(n.executedJobs).padEnd(5)}</Text>
            <Text dimColor>{String(n.pid).padEnd(6)}</Text>
            {n.error && <Text color="red">  [{n.error}]</Text>}
          </Text>
        ))}
      </Box>
    </CommandOutput>
  );
}