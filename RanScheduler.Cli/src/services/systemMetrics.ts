/**
 * SystemMetrics 的展示层数据转换。
 *
 * admin.proto 里的 `SystemMetrics` 字段是 `cpu_percent` / `memory_mb` / `memory_percent` /
 * `thread_count` / `total_executions`；CLI 的 grpcClient 用 `protoLoader.loadSync(..., { keepCase: true })`
 * 加载，所以响应对象的键就是这些 **snake_case** 名字。
 *
 * 以前的 `SystemChart` 按 `cpuPercent` / `memoryMb` 这种 camelCase 读，结果全取到 undefined：
 * CPU 显示 0.0%、内存显示 `undefined MB`、Threads/Total Executions 空白——用户看到的就是
 * "system metrics 没有任何数据"。这里把映射收敛成一个纯函数并允许 camelCase 兜底，
 * 既修好当前界面，也避免以后又有人按 JS 习惯猜字段名。
 */

export interface SystemMetricsView {
  cpuPercent: number;
  memoryMb: number;
  memoryPercent: number;
  threadCount: number;
  totalExecutions: number;
}

/** 依次尝试候选键，取第一个可解释为有限数字的值。 */
function pickNumber(source: Record<string, unknown>, keys: string[]): number {
  for (const key of keys) {
    const value = source[key];
    if (typeof value === 'number' && Number.isFinite(value)) {
      return value;
    }
    // proto-loader 配了 longs: String，int64 字段（total_executions）到达时是字符串
    if (typeof value === 'string' && value.trim() !== '') {
      const parsed = Number(value);
      if (Number.isFinite(parsed)) {
        return parsed;
      }
    }
  }
  return 0;
}

function clampPercent(value: number): number {
  if (!Number.isFinite(value)) {
    return 0;
  }
  return Math.min(Math.max(value, 0), 100);
}

function clampCount(value: number): number {
  if (!Number.isFinite(value) || value <= 0) {
    return 0;
  }
  return Math.trunc(value);
}

/**
 * Admin gRPC 的 SystemMetrics 响应 → 展示用数值。
 *
 * 同时接受 snake_case（线上真实字段名）与 camelCase（历史代码/手工构造的兜底），
 * 缺失或非法字段一律回落到 0，避免界面出现 `undefined` / `NaN`。
 */
export function normalizeSystemMetrics(raw: unknown): SystemMetricsView {
  const source = (raw ?? {}) as Record<string, unknown>;
  return {
    cpuPercent: clampPercent(pickNumber(source, ['cpu_percent', 'cpuPercent'])),
    memoryMb: Math.max(0, pickNumber(source, ['memory_mb', 'memoryMb'])),
    memoryPercent: clampPercent(pickNumber(source, ['memory_percent', 'memoryPercent'])),
    threadCount: clampCount(pickNumber(source, ['thread_count', 'threadCount'])),
    totalExecutions: clampCount(pickNumber(source, ['total_executions', 'totalExecutions'])),
  };
}

/** 画一条固定宽度的进度条；value/max 非法时按 0 处理，任何输入都不会产生负宽度或超长条。 */
export function barChart(value: number, max: number, width: number = 30): string {
  const safeWidth = Math.max(1, Math.trunc(width));
  const safeMax = Number.isFinite(max) && max > 0 ? max : 100;
  const safeValue = Number.isFinite(value) ? Math.min(Math.max(value, 0), safeMax) : 0;
  const filled = Math.min(safeWidth, Math.max(0, Math.round((safeValue / safeMax) * safeWidth)));
  return '█'.repeat(filled) + '░'.repeat(safeWidth - filled);
}
