import { subscribeLogs, subscribeAllLogs, LogTypeFilter } from './logStream';

/**
 * 非交互式日志跟踪：把引擎日志按行打到 stdout。
 *
 * 交互式界面（`rs logs` 的 Ink 视图）需要 TTY 的 raw mode，在管道、CI、`> file` 这些场景下会直接
 * 报 "Raw mode is not supported"。脚本、排障、把日志喂给别的工具都需要一个纯文本通道，这里就是它，
 * 与界面共用同一份订阅逻辑。
 *
 * @param nodeId 目标节点；留空取第一个在跑的
 * @param timeoutSeconds 只跟这么久（0 表示跟到 Ctrl+C）；脚本里必须给一个，否则会挂住
 * @param logType 日志类型过滤：All / System / Job
 * @param allNodes true 时聚合所有本地节点，每行带 [node-xx] 前缀
 * @returns 进程退出码：拿到节点并订阅成功为 0
 */
export function followLogsPlain(
  nodeId: string | undefined,
  timeoutSeconds: number,
  logType: LogTypeFilter = 'All',
  allNodes: boolean = false,
  jobId?: string
): Promise<number> {
  return new Promise((resolve) => {
    let settled = false;
    // 先声明后赋值：onStatus 可能在 subscribeLogs 内部同步触发（例如找不到节点），
    // 那时下面的 handle 还没赋值，用 const 会落进暂时性死区。
    let handle = { close: () => {} };
    let timer: NodeJS.Timeout | null = null;

    const finish = (code: number) => {
      if (settled) return;
      settled = true;
      handle.close();
      if (timer) clearTimeout(timer);
      resolve(code);
    };

    const subscription = {
      onLine: (text: string) => process.stdout.write(`${text}\n`),
      onStatus: (message: string) => {
        // --seconds 到点后 handle.close() 还会触发 CANCELLED/end 状态；已经结束时不再打印，
        // 否则脚本日志里会出现 "Log stream ended (engine stopped?)" 这类误导信息。
        if (settled) return;
        process.stdout.write(`# ${message}\n`);
        // 找不到节点是失败：脚本要能靠退出码判断
        if (message.startsWith('No nodes running') || message.startsWith('Node ') || message.startsWith('Failed to open')) {
          finish(1);
        }
      },
    };

    handle = allNodes
      ? subscribeAllLogs(subscription, logType, jobId)
      : subscribeLogs(nodeId, subscription, logType, jobId);

    timer = timeoutSeconds > 0
      ? setTimeout(() => {
          process.stdout.write(`# stopped after ${timeoutSeconds}s\n`);
          finish(0);
        }, timeoutSeconds * 1000)
      : null;

    if (timeoutSeconds <= 0) {
      process.on('SIGINT', () => finish(0));
    }
  });
}
