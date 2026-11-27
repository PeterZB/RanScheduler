import { EngineService } from './engineService';
import { AdminGrpcClient } from './grpcClient';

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

/**
 * 订阅某个节点（默认第一个在跑的）的引擎日志。
 *
 * @param nodeId 目标节点；留空取第一个在跑的
 * @param subscription 行与状态回调
 * @returns 句柄；调用 close() 结束订阅。找不到节点时立即以 onStatus 报告并返回空句柄。
 */
export function subscribeLogs(nodeId: string | undefined, subscription: LogSubscription): LogStreamHandle {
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

  const client = new AdminGrpcClient({ host: 'localhost', port: target.adminPort });
  let call: any;

  try {
    call = client.streamLogs(100, target.nodeId);
  } catch (err: any) {
    subscription.onStatus(`Failed to open the log stream: ${err.message}`);
    client.close();
    return { close: () => {} };
  }

  subscription.onStatus(`Streaming logs from ${target.nodeId}`);

  call.on('data', (entry: any) => {
    const level = String(entry.level ?? 'INFO');
    const stamp = entry.timestamp ? new Date(Number(entry.timestamp) * 1000).toLocaleTimeString() : '';
    const jobPart = entry.job_id && entry.job_id !== '0' ? ` [job ${entry.job_id}]` : '';
    subscription.onLine(`${stamp} ${level.padEnd(5)}${jobPart} ${entry.message ?? ''}`.trimEnd(), level);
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
