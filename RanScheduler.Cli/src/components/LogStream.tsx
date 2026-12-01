import React, { useState, useEffect, useRef } from 'react';
import { Box, Text, useInput, useApp } from 'ink';
import { subscribeLogs, subscribeAllLogs, LogStreamHandle, LogTypeFilter } from '../services/logStream';

interface LogStreamProps {
  nodeId?: string;
  /** 只看某个 Job 的日志；空表示全部。 */
  jobId?: string;
  /** 只显示某一类日志；monitor 默认只显示 Job。 */
  logType?: LogTypeFilter;
  /** 聚合所有本地节点（每行加 [node-xx] 前缀）。 */
  allNodes?: boolean;
  /** 退出到调用方（REPL 回到提示符）；一次性命令没传这个，直接退出进程。 */
  onExit?: () => void;
}

/** 界面显示的窗口行数。 */
const MAX_VISIBLE_LINES = 200;

interface LogLine {
  key: string;
  text: string;
  level: string;
}

/**
 * 实时日志视图：订阅引擎的 Admin gRPC 日志流（见 services/logStream）。
 *
 * 以前读的是本机文件 `logs/<nodeId>.log`（CLI 启动引擎时捕获的 stdout）。两个问题：引擎不在本机时
 * 看不到它的日志；引擎不是 CLI 启动的（运维手工跑起来）也没有那个文件。
 */
export const LogStream: React.FC<LogStreamProps> = ({ nodeId, jobId, logType = 'All', allNodes = false, onExit }) => {
  const [logs, setLogs] = useState<LogLine[]>([]);
  const [status, setStatus] = useState<string>('Connecting...');
  const { exit } = useApp();
  const counter = useRef(0);

  useEffect(() => {
    let handle: LogStreamHandle = { close: () => {} };
    let cancelled = false;

    const subscription = {
      onLine: (text: string, level: string) => {
        if (cancelled) return;
        counter.current += 1;
        setLogs((prev) => {
          const next = [...prev, { key: `l-${counter.current}`, text, level }];
          return next.length > MAX_VISIBLE_LINES ? next.slice(next.length - MAX_VISIBLE_LINES) : next;
        });
      },
      onStatus: (message: string) => {
        if (!cancelled) setStatus(message);
      },
    };

    handle = allNodes
      ? subscribeAllLogs(subscription, logType, jobId)
      : subscribeLogs(nodeId, subscription, logType, jobId);

    return () => {
      cancelled = true;
      handle.close();
    };
  }, [nodeId, jobId, logType, allNodes]);

  useInput((input) => {
    if (input === 'q' || input === 'Q') {
      if (onExit) {
        onExit();
      } else {
        // 一次性命令（App 直接渲染本组件）没有调用方接手，按 q 不退出会让进程一直挂着
        exit();
      }
    }
  });

  return (
    <Box flexDirection="column" flexGrow={1}>
      <Box height={1}>
        <Text bold>Logs ({status})</Text>
      </Box>
      <Box flexGrow={1} flexDirection="column" overflow="hidden">
        {logs.map((line) => (
          <Text
            key={line.key}
            wrap="truncate"
            color={
              line.level.startsWith('Error') || line.level.startsWith('Fatal')
                ? 'red'
                : line.level.startsWith('Warn')
                  ? 'yellow'
                  : undefined
            }
          >
            {line.text}
          </Text>
        ))}
      </Box>
      <Box height={1}>
        <Text dimColor>Press Q to quit</Text>
      </Box>
    </Box>
  );
};
