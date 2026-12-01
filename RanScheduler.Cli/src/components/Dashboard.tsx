import React, { useState, useEffect } from 'react';
import { Box, Text, useInput, useApp } from 'ink';
import { Layout } from './Layout';
import { NodePanel } from './NodePanel';
import { JobPanel } from './JobPanel';
import { LogStream } from './LogStream';
import { SystemChart } from './SystemChart';
import { EngineService } from '../services/engineService';
import { AdminGrpcClient } from '../services/grpcClient';
import { DisplayNode, mergeNodeStatus, offlineNode, summarizeNodes, formatRuntimeLabels } from '../services/nodeDisplay';

type PanelType = 'nodes' | 'jobs' | 'logs' | 'system';

interface DashboardProps {
  onExit?: () => void;
}

const PANEL_NAMES: Record<PanelType, string> = {
  nodes: 'Nodes',
  jobs: 'Jobs',
  logs: 'Logs',
  system: 'System',
};

export const Dashboard: React.FC<DashboardProps> = ({ onExit }) => {
  const [activePanel, setActivePanel] = useState<PanelType>('nodes');
  const [nodes, setNodes] = useState<DisplayNode[]>([]);
  const [lastUpdate, setLastUpdate] = useState<Date>(new Date());
  const { exit } = useApp();

  useEffect(() => {
    let cancelled = false;

    const refresh = async () => {
      try {
        const discovered = EngineService.getDiscoveredNodes();
        const nodeData = await Promise.all(
          discovered.map(async (n) => {
            try {
              const client = new AdminGrpcClient({ host: 'localhost', port: n.adminPort });
              const status = await client.getStatus();
              client.close();
              // 展示用引擎自报的 node_id（如 node-01），而不是 pid 文件名（可能是 cluster）
              return mergeNodeStatus(n, status);
            } catch (err: any) {
              return offlineNode(n, err?.message);
            }
          })
        );
        if (!cancelled) {
          setNodes(nodeData);
          setLastUpdate(new Date());
        }
      } catch {
        // Ignore polling errors
      }
    };

    // 立即拉一次：原先要等 3 秒的轮询，刚进 monitor 时面板一直是空的
    void refresh();
    const interval = setInterval(() => {
      void refresh();
    }, 3000);

    return () => {
      cancelled = true;
      clearInterval(interval);
    };
  }, []);

  useInput((input: string, key: any) => {
    if (input === 'q' || input === 'Q') {
      if (onExit) {
        onExit();
      } else {
        exit();
      }
    } else if (input === '1') {
      setActivePanel('nodes');
    } else if (input === '2') {
      setActivePanel('jobs');
    } else if (input === '3') {
      setActivePanel('logs');
    } else if (input === '4') {
      setActivePanel('system');
    }
  });

  const summary = summarizeNodes(nodes);

  return (
    <Layout
      title="RanScheduler Monitor"
      footer={`[1] Nodes [2] Jobs [3] Logs [4] System [Q] Quit  |  Active Jobs: ${summary.activeJobs}  ·  Ran: ${summary.ran}  ·  Executions: ${summary.executions}  |  Updated: ${lastUpdate.toLocaleTimeString()}`}
      activePanel={PANEL_NAMES[activePanel]}
    >
      {/* Left Sidebar — Node List */}
      <Box width="28%" borderStyle="single" borderColor={activePanel === 'nodes' ? 'cyan' : undefined} paddingX={1}>
        <NodePanel nodes={nodes} active={activePanel === 'nodes'} summary={{ running: summary.running, total: nodes.length, totalJobs: summary.activeJobs, executedJobs: summary.ran, executions: summary.executions }} />
      </Box>

      {/* Main Content Area */}
      <Box flexGrow={1} flexDirection="column" borderStyle="single" padding={1}>
        {activePanel === 'nodes' && (
          <Box flexDirection="column" flexGrow={1}>
            <Text bold underline>Node Overview</Text>
            <Box marginTop={1} flexDirection="column">
              {nodes.length === 0 && <Text dimColor>No nodes discovered. Start an engine with `rs start --config &lt;file&gt;`</Text>}
              {nodes.map((n) => {
                return (
                <Box key={`${n.nodeId}-${n.adminPort}`} flexDirection="column" marginY={1} borderStyle="single" padding={1}>
                  <Box flexDirection="row" justifyContent="space-between">
                    <Text bold color={n.status === 'Running' ? 'green' : 'red'}>
                      {n.status === 'Running' ? '●' : '○'} {n.nodeId}
                    </Text>
                    <Text dimColor>{n.nodeRole}</Text>
                  </Box>
                  <Box flexDirection="row" marginTop={1}>
                    <Text dimColor>Port: {n.port}  </Text>
                    <Text dimColor>Admin: {n.adminPort}  </Text>
                    <Text dimColor>PID: {n.pid}</Text>
                  </Box>
                  <Box flexDirection="row">
                    <Text dimColor>Ran: {n.executedJobs}  ·  Executions: {n.executions}  </Text>
                    <Text dimColor>Uptime: {n.uptimeSeconds}s</Text>
                  </Box>
                  {formatRuntimeLabels(n.runtimes) && (
                    <Text dimColor>Runtimes: {formatRuntimeLabels(n.runtimes)}</Text>
                  )}
                  {n.error && <Text color="red">Error: {n.error}</Text>}
                </Box>
                );
              })}
            </Box>
          </Box>
        )}

        {activePanel === 'jobs' && <JobPanel />}
        {activePanel === 'logs' && <LogStream logType="Job" allNodes />}
        {activePanel === 'system' && <SystemChart />}
      </Box>
    </Layout>
  );
};
