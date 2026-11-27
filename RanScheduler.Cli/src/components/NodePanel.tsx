import React from 'react';
import { Box, Text } from 'ink';

interface NodePanelProps {
  nodes: any[];
  active: boolean;
  summary: { running: number; total: number; totalJobs: number; runningJobs: number };
}

export const NodePanel: React.FC<NodePanelProps> = ({ nodes, active, summary }) => {
  return (
    <Box flexDirection="column">
      <Text bold underline={active} color={active ? 'cyan' : 'white'}>
        Nodes ({summary.running}/{summary.total})
      </Text>
      
      <Box marginY={1} flexDirection="column">
        <Text dimColor>Total Jobs: {summary.totalJobs}  ·  Running: {summary.runningJobs}</Text>
      </Box>

      {nodes.length === 0 && (
        <Text dimColor>No nodes</Text>
      )}
      
      {nodes.map((node) => {
        const totalJobs = node.totalJobs ?? node.total_jobs ?? 0;
        const runningJobs = node.runningJobs ?? node.running_jobs ?? 0;

        return (
          <Box key={`${node.nodeId}-${node.adminPort}`} flexDirection="column" marginY={1}>
            <Box flexDirection="row">
              <Text color={node.status === 'Running' ? 'green' : 'red'}>
                {node.status === 'Running' ? '●' : '○'}
              </Text>
              <Text bold> {node.nodeId}</Text>
            </Box>
            <Text dimColor>  {node.nodeRole || node.node_role}</Text>
            <Text dimColor>  Jobs: {totalJobs}  ·  Running: {runningJobs}</Text>
          </Box>
        );
      })}
    </Box>
  );
};
