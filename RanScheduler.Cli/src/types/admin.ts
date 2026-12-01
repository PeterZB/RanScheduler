/**
 * Admin gRPC 线上字段名。
 *
 * 注意：CLI 的 grpcClient 用 `protoLoader.loadSync(..., { keepCase: true })` 加载契约，
 * 响应对象的键与 `RanScheduler.Core/Proto/admin.proto` 完全一致，是 **snake_case**。
 * 这里不要写成 camelCase —— SystemChart 曾按 camelCase 读 SystemMetrics，
 * 每个字段都是 undefined，整块面板显示 "没有数据"。
 *
 * 这些接口目前用于文档/类型参考；grpcClient 的方法返回 any，展示层取值时仍应
 * 兼容 camelCase 兜底（见 services/systemMetrics.ts）。
 */

export interface RuntimeCapability {
  name: string;
  available: boolean;
  version: string;
  executable?: string;
  error?: string;
}

export interface EngineStatus {
  node_id: string;
  node_role: string;
  engine_state: string;
  uptime_seconds: number;
  running_jobs: number;
  total_jobs: number;
  executed_jobs?: number;
  total_executions?: number;
  runtimes?: RuntimeCapability[];
  version: string;
}

export interface NodeInfo {
  node_id: string;
  node_address: string;
  role: string;
  status: string;
  last_heartbeat: number;
  task_count: number;
}

export interface JobInfo {
  job_id: number;
  job_name: string;
  job_type: string;
  status: string;
  next_trigger: string;
  retry_count: number;
}

export interface LogEntry {
  timestamp: number;
  level: string;
  message: string;
  node_id: string;
  job_id: number;
}

export interface SystemMetrics {
  cpu_percent: number;
  memory_mb: number;
  memory_percent: number;
  thread_count: number;
  total_executions: number;
}
