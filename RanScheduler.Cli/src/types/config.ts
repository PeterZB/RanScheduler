export interface AppConfig {
  mode: number;
  cluster?: ClusterConfig;
  db?: DbConfig;
  job?: JobConfig;
}

export interface ClusterConfig {
  // 单机与内存模式只需要 node_address（引擎据此定端口与 Admin 端口），其余字段是集群模式才用的
  node_address: string;
  node_id?: string;
  nodes?: string[];
  heartbeat_interval?: number;
  election_timeout?: number;
  distribution_strategy?: string;
  dll_storage?: DllStorageConfig;
}

export interface DllStorageConfig {
  type: string;
  config: Record<string, string>;
}

export interface DbConfig {
  log_enabled: boolean;
  type: string;
  conn_str: string;
}

export interface JobConfig {
  max_concurrency: number;
  time_out: number;
  dead_lock_detection: number;
  retry: RetryConfig;
}

export interface RetryConfig {
  retries: number;
  delay: number;
  exponential_backoff: boolean;
}

export type EngineMode = 'single' | 'memory' | 'distributed';
