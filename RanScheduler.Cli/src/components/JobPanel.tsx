import React, { useState, useEffect } from 'react';
import { Box, Text } from 'ink';
import { AdminGrpcClient } from '../services/grpcClient';
import { EngineService } from '../services/engineService';
import { formatLocalDateTime } from '../services/timeFormat';

interface JobRow {
  ID: string;
  Name: string;
  Type: string;
  Status: string;
  NextTrigger: string;
  Retry: number;
}

const COLS = [
  { key: 'ID', width: 20 },
  { key: 'Name', width: 20 },
  { key: 'Type', width: 12 },
  { key: 'Status', width: 10 },
  { key: 'NextTrigger', width: 20 },
  { key: 'Retry', width: 6 },
] as const;

function truncate(str: string, len: number): string {
  if (str.length <= len) return str.padEnd(len, ' ');
  return str.slice(0, len - 1) + '…';
}

export const JobPanel: React.FC = () => {
  const [jobs, setJobs] = useState<JobRow[]>([]);
  const [error, setError] = useState('');
  const [hint, setHint] = useState('');

  useEffect(() => {
    const interval = setInterval(async () => {
      try {
        // monitor 是独立进程：内存里的 running nodes 在这边永远是空的，
        // 必须像 Dashboard 一样从 logs/*.pid 发现节点
        const nodes = EngineService.getDiscoveredNodes();
        if (nodes.length === 0) {
          setHint('No engine discovered — start one with rs start --config <file>');
          return;
        }
        setHint('');

        const leader = nodes.find((n) => n.nodeId.includes('node-01')) || nodes[0];
        const client = new AdminGrpcClient({ host: 'localhost', port: leader.adminPort });
        const result = await client.getJobs();
        client.close();

        if (result && result.jobs) {
          setJobs(
            result.jobs.map((j: any) => ({
              // proto 用 keepCase，字段是 snake_case；camelCase 只作兜底
              ID: String(j.job_id ?? j.jobId ?? ''),
              Name: j.job_name ?? j.jobName ?? '',
              Type: j.job_type ?? j.jobType ?? '',
              Status: j.status ?? '',
              NextTrigger: formatLocalDateTime(j.next_trigger ?? j.nextTrigger),
              Retry: j.retry_count ?? j.retryCount ?? 0,
            }))
          );
        }
      } catch (err: any) {
        setError(err.message);
      }
    }, 3000);

    return () => clearInterval(interval);
  }, []);

  if (error) {
    return <Text color="red">Error: {error}</Text>;
  }

  return (
    <Box flexDirection="column" flexGrow={1}>
      <Text bold>Active Jobs ({jobs.length})</Text>
      {hint && <Text dimColor>{hint}</Text>}
      {jobs.length === 0 ? (
        <Text dimColor>No jobs found</Text>
      ) : (
        <Box flexDirection="column">
          {/* Header */}
          <Box flexDirection="row">
            {COLS.map((c) => (
              <Box key={c.key} width={c.width + 1}>
                <Text bold underline>{truncate(c.key, c.width)}</Text>
              </Box>
            ))}
          </Box>
          {/* Rows */}
          {jobs.map((j, idx) => (
            <Box flexDirection="row" key={idx}>
              {COLS.map((c) => (
                <Box key={c.key} width={c.width + 1}>
                  <Text>{truncate(String(j[c.key as keyof JobRow]), c.width)}</Text>
                </Box>
              ))}
            </Box>
          ))}
        </Box>
      )}
    </Box>
  );
};
