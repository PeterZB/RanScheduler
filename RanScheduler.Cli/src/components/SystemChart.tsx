import React, { useState, useEffect } from 'react';
import { Box, Text } from 'ink';
import { AdminGrpcClient } from '../services/grpcClient';
import { EngineService } from '../services/engineService';
import { normalizeSystemMetrics, barChart, SystemMetricsView } from '../services/systemMetrics';

/**
 * `rs monitor` 的 System 面板。
 *
 * 数据来自当前第一个被发现节点的 Admin gRPC `GetSystemMetrics`；字段名是 snake_case，
 * 统一交给 normalizeSystemMetrics 转换（曾经因为按 camelCase 读，整块面板没有数据）。
 * 首次挂载立即拉一次，之后每 2 秒刷新；没有节点时给出明确提示，而不是停在 Loading。
 */
export const SystemChart: React.FC = () => {
  const [metrics, setMetrics] = useState<SystemMetricsView | null>(null);
  const [nodeLabel, setNodeLabel] = useState('');
  const [error, setError] = useState('');
  const [attempted, setAttempted] = useState(false);

  useEffect(() => {
    let cancelled = false;

    const refresh = async () => {
      try {
        const nodes = EngineService.getDiscoveredNodes();
        if (nodes.length === 0) {
          if (!cancelled) {
            setMetrics(null);
            setNodeLabel('');
            setError('');
          }
          return;
        }

        const target = nodes[0];
        const client = new AdminGrpcClient({ host: 'localhost', port: target.adminPort });
        try {
          const result = await client.getSystemMetrics();
          if (!cancelled) {
            setMetrics(normalizeSystemMetrics(result));
            setNodeLabel(target.nodeId);
            setError('');
          }
        } finally {
          client.close();
        }
      } catch (err: any) {
        if (!cancelled) {
          setError(err?.message || String(err));
        }
      } finally {
        if (!cancelled) {
          setAttempted(true);
        }
      }
    };

    // 立即拉一次：原先只在 setInterval 里拉，进面板后要空等 2 秒才可能有数据
    void refresh();
    const interval = setInterval(() => {
      void refresh();
    }, 2000);

    return () => {
      cancelled = true;
      clearInterval(interval);
    };
  }, []);

  if (error) {
    return <Text color="red">Error: {error}</Text>;
  }

  if (!attempted) {
    return <Text dimColor>Loading metrics...</Text>;
  }

  if (!metrics) {
    return <Text dimColor>No running node. Start an engine with `rs start --config &lt;file&gt;`</Text>;
  }

  return (
    <Box flexDirection="column" flexGrow={1}>
      <Text bold underline>System Metrics</Text>
      <Text dimColor>Node: {nodeLabel}</Text>

      <Box marginTop={1} flexDirection="column">
        <Text>CPU Usage: {metrics.cpuPercent.toFixed(1)}%</Text>
        <Text color={metrics.cpuPercent > 80 ? 'red' : metrics.cpuPercent > 50 ? 'yellow' : 'green'}>
          {barChart(metrics.cpuPercent, 100)}
        </Text>
      </Box>

      <Box marginTop={1} flexDirection="column">
        <Text>
          Memory: {metrics.memoryMb.toFixed(0)} MB ({metrics.memoryPercent.toFixed(1)}%)
        </Text>
        <Text color={metrics.memoryPercent > 80 ? 'red' : metrics.memoryPercent > 50 ? 'yellow' : 'green'}>
          {barChart(metrics.memoryPercent, 100)}
        </Text>
      </Box>

      <Box marginTop={1} flexDirection="column">
        <Text>Threads: {metrics.threadCount}</Text>
        {/* 计数器由引擎进程维护：重启清零；分布式下每个节点各算各的，这里显示的是当前节点 */}
        <Text>Total Executions: {metrics.totalExecutions} (this node, since start)</Text>
      </Box>
    </Box>
  );
};
