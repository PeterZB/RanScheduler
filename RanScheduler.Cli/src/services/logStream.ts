import { EngineService } from './engineService';
import { AdminGrpcClient } from './grpcClient';

/**
 * 日志类型过滤：All 表示系统 + 任务，System 只看系统，Job 只看任务。
 */
export type LogTypeFilter = 'All' | 'System' | 'Job';

export function normalizeLogType(value: unknown): LogTypeFilter {
  const text = String(value ?? '').trim().toLowerCase();
  if (text === 'system') return 'System';
  if (text === 'job' || text === 'jobs') return 'Job';
  return 'All';
}

/**
 * 日志订阅的公共部分：解析目标节点、连上 Admin gRPC 流。
 *
 * 交互式界面（Ink）与非交互式输出共用这一段，避免两处各写一遍"找节点、连流、取消"。
 */
export interface LogSubscription {
  /** 收到的每一行（已格式化） */
  onLine: (line: string, level: string) => void;
  /** 流异常或结束时调用 */
  onStatus: (message: string) => void;
}

export interface LogStreamHandle {
  /** 结束订阅并释放连接 */
  close: () => void;
}

/** 本地时间 HH:mm:ss.SSS；日志需要精确到毫秒。 */
function formatLogTime(epochMs: number): string {
  const date = new Date(epochMs);
  const pad = (value: number, length: number) => String(value).padStart(length, '0');
  return `${pad(date.getHours(), 2)}:${pad(date.getMinutes(), 2)}:${pad(date.getSeconds(), 2)}.${pad(date.getMilliseconds(), 3)}`;
}

/**
 * 订阅某个节点（默认第一个在跑的）的引擎日志。
 *
 * @param nodeId 目标节点；留空取第一个在跑的
 * @param subscription 行与状态回调
 * @param logType 日志类型过滤；默认 All
 * @returns 句柄；调用 close() 结束订阅。找不到节点时立即以 onStatus 报告并返回空句柄。
 */
export function subscribeLogs(
  nodeId: string | undefined,
  subscription: LogSubscription,
  logType: LogTypeFilter = 'All',
  jobId?: string
): LogStreamHandle {
  const nodes = EngineService.getDiscoveredNodes();
  const target = nodeId ? nodes.find((n) => n.nodeId === nodeId) : nodes[0];

  if (!target) {
    subscription.onStatus(
      nodes.length === 0
        ? 'No nodes running. Start one with `start --config <file>`.'
        : `Node ${nodeId} not found. Running: ${nodes.map((n) => n.nodeId).join(', ')}`
    );
    return { close: () => {} };
  }

  return subscribeLogsToTarget(target, subscription, logType, jobId);
}

/**
 * 聚合所有本地节点的日志：每行加 `[node-xx]` 前缀，monitor 的 Logs 面板和
 * `rs logs --all` 都走这里。
 */
export function subscribeAllLogs(
  subscription: LogSubscription,
  logType: LogTypeFilter = 'All',
  jobId?: string
): LogStreamHandle {
  const nodes = EngineService.getDiscoveredNodes().sort((a, b) => a.nodeId.localeCompare(b.nodeId));

  if (nodes.length === 0) {
    subscription.onStatus('No nodes running. Start one with `start --config <file>`.');
    return { close: () => {} };
  }

  subscription.onStatus(`Streaming ${logType === 'All' ? '' : `${logType.toLowerCase()} `}logs from ${nodes.length} node(s)`);

  const handles = nodes.map((node) =>
    subscribeLogsToTarget(node, {
      onLine: (line, level) => subscription.onLine(`[${node.nodeId}] ${line}`, level),
      onStatus: (message) => {
        // 每个节点的 "Streaming..." 状态不重复刷；只上报异常/结束。
        if (!message.startsWith('Streaming ')) {
          subscription.onStatus(`${node.nodeId}: ${message}`);
        }
      },
    }, logType, jobId)
  );

  return {
    close: () => {
      for (const handle of handles) {
        try { handle.close(); } catch { /* ignore */ }
      }
    },
  };
}

function subscribeLogsToTarget(
  target: { nodeId: string; adminPort: number },
  subscription: LogSubscription,
  logType: LogTypeFilter,
  jobId?: string
): LogStreamHandle {
  const client = new AdminGrpcClient({ host: 'localhost', port: target.adminPort });
  let call: any;

  try {
    call = client.streamLogs(100, target.nodeId, logType, jobId);
  } catch (err: any) {
    subscription.onStatus(`Failed to open the log stream: ${err.message}`);
    client.close();
    return { close: () => {} };
  }

  subscription.onStatus(`Streaming ${logType === 'All' ? '' : `${logType.toLowerCase()} `}logs from ${target.nodeId}`);

  call.on('data', (entry: any) => {
    const level = String(entry.level ?? 'INFO');
    // 新引擎给 timestamp_ms；旧引擎只有秒级 timestamp，退化到秒级显示。
    const timestampMs = Number(entry.timestamp_ms) > 0
      ? Number(entry.timestamp_ms)
      : Number(entry.timestamp ?? 0) * 1000;
    const stamp = timestampMs > 0 ? formatLogTime(timestampMs) : '';
    const jobPart = entry.job_id && entry.job_id !== '0' ? ` [job ${entry.job_id}]` : '';
    // 老引擎不认 job_id 过滤：客户端再兜底一次，避免把别的任务日志混进来。
    if (jobId && String(entry.job_id ?? '') !== String(jobId)) {
      return;
    }
    const message = String(entry.message ?? '');
    const inferredType = entry.log_type === 'Job' || entry.log_type === 'System'
      ? entry.log_type
      : /^\[Job/i.test(message) ? 'Job' : 'System';

    // 旧引擎不返回 log_type、也不支持服务端过滤：客户端再兜底过滤一次。
    if (logType !== 'All' && inferredType !== logType) {
      return;
    }

    // 新引擎消息已由 LoggerManager 补 [System]/[Job]；这里只给旧引擎的裸消息补标签。
    const hasMarker = /^\[(System|Job)/i.test(message);
    const typePart = hasMarker ? '' : `[${inferredType}] `;
    subscription.onLine(
      `${stamp} ${level.padEnd(5)}${jobPart} ${typePart}${message}`.trimEnd(),
      level
    );
  });

  call.on('error', (err: any) => subscription.onStatus(`Log stream ended: ${err.message}`));
  call.on('end', () => subscription.onStatus('Log stream ended (engine stopped?)'));

  return {
    close: () => {
      try {
        call?.cancel();
      } catch {
        // 流已经结束
      }
      client.close();
    },
  };
}
