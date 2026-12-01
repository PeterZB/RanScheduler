import React from 'react';
import { Box, Text } from 'ink';
import { formatRuntimeLabels } from '../services/nodeDisplay';

interface NodePanelProps {
  nodes: any[];
  active: boolean;
  summary: { running: number; total: number; totalJobs: number; executedJobs: number; executions: number };
}

export const NodePanel: React.FC<NodePanelProps> = ({ nodes, active, summary }) => {
  return (
    <Box flexDirection="column">
      <Text bold underline={active} color={active ? 'cyan' : 'white'}>
        Nodes ({summary.running}/{summary.total})
      </Text>

      <Box marginY={1} flexDirection="column">
        <Text dimColor>Active Jobs: {summary.totalJobs} (cluster-wide)</Text>
      </Box>

      {nodes.length === 0 && (
        <Text dimColor>No nodes</Text>
      )}

      {nodes.map((node) => {
        const executedJobs = node.executedJobs ?? node.executed_jobs ?? node.runningJobs ?? 0;
        const executions = node.executions ?? node.total_executions ?? 0;
        const runtimeLabels = formatRuntimeLabels(node.runtimes);

        return (
          <Box key={`${node.nodeId}-${node.adminPort}`} flexDirection="column" marginY={1}>
            <Box flexDirection="row">
              <Text color={node.status === 'Running' ? 'green' : 'red'}>
                {node.status === 'Running' ? '●' : '○'}
              </Text>
              <Text bold> {node.nodeId}</Text>
            </Box>
            <Text dimColor>  {node.nodeRole || node.node_role}</Text>
            <Text dimColor>  Ran: {executedJobs}  ·  Executions: {executions}</Text>
            {runtimeLabels && (
              <Text dimColor>  Runtimes: {runtimeLabels}</Text>
            )}
          </Box>
        );
      })}
    </Box>
  );
};
