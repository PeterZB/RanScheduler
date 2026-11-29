import React, { useState, useEffect } from 'react';
import { Box, Text, useApp } from 'ink';
import Spinner from 'ink-spinner';
import { CommandOutput } from './CommandOutput';
import { EngineService } from '../services/engineService';
import { AdminGrpcClient } from '../services/grpcClient';

interface NodeStatus {
  nodeId: string;
  pid: number;
  role: string;
  state: string;
  uptime: number;
  runningJobs: number;
  executedJobs: number;
  totalJobs: number;
  error?: string;
}

export const StatusPanel: React.FC = () => {
  const { exit } = useApp();
  const [nodes, setNodes] = useState<NodeStatus[]>([]);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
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
      setTimeout(() => exit(), 500);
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

  return (
    <CommandOutput title="Cluster Status" status="success">
      <Box flexDirection="column">
        <Box flexDirection="row" marginBottom={1}>
          <Box width={16}><Text bold>Node</Text></Box>
          <Box width={10}><Text bold>Role</Text></Box>
          <Box width={10}><Text bold>State</Text></Box>
          <Box width={12}><Text bold>Uptime</Text></Box>
          <Box width={14}><Text bold>Jobs ran/all</Text></Box>
          <Box width={10}><Text bold>PID</Text></Box>
        </Box>
        {nodes.map((n, i) => (
          <Box key={i} flexDirection="row">
            <Box width={16}>
              <Text color={n.error ? 'red' : 'white'}>{n.nodeId}</Text>
            </Box>
            <Box width={10}><Text>{n.role}</Text></Box>
            <Box width={10}>
              <Text color={n.state === 'Running' ? 'green' : 'red'}>
                {n.state === 'Running' ? '●' : '○'} {n.state}
              </Text>
            </Box>
            <Box width={12}><Text>{formatUptime(n.uptime)}</Text></Box>
            <Box width={14}>
              <Text>{n.executedJobs}/{n.totalJobs}</Text>
            </Box>
            <Box width={10}><Text dimColor>{n.pid}</Text></Box>
            {n.error && (
              <Text color="red">  {n.error}</Text>
            )}
          </Box>
        ))}
      </Box>
    </CommandOutput>
  );
};
