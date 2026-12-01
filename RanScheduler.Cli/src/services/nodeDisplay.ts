/**
 * 把"本地发现的节点"与"Admin gRPC 返回的引擎状态"合并成展示用模型。
 *
 * 两个来源的 id 不是一回事：
 *   - 本地发现（`logs/*.pid`）：id 来自 pid 文件名；旧版 `rs start` 用配置文件名当节点名，
 *     于是 `config/cluster.yaml` 启动的节点会被显示成 "cluster"；
 *   - 引擎状态（GetStatus）：`node_id` 才是集群配置里真正的 `cluster.node_id`（如 node-01）。
 *
 * 展示一律以引擎自报的 `node_id` 为准；端口按"Admin 端口 = 节点端口 + 1000"反推，
 * 因为本地发现记录里只有 adminPort。这样 monitor 里不会再出现文件名冒充节点名、
 * 以及 `Port:` 空白的问题。
 */

export interface DiscoveredNodeLike {
  nodeId: string;
  pid: number;
  adminPort: number;
  configFile?: string;
}

export interface AdminStatusLike {
  node_id?: string;
  node_role?: string;
  engine_state?: string;
  uptime_seconds?: number | string;
  running_jobs?: number | string;
  total_jobs?: number | string;
  executed_jobs?: number | string;
  total_executions?: number | string;
  runtimes?: Array<{
    name?: string;
    available?: boolean;
    version?: string;
    executable?: string;
    error?: string;
  }>;
  version?: string;
}

export interface RuntimeCapabilityView {
  name: string;
  available: boolean;
  version: string;
  executable?: string;
  error?: string;
}

export interface DisplayNode {
  nodeId: string;
  pid: number;
  adminPort: number;
  /** 节点业务端口 = adminPort - 1000 */
  port: number;
  nodeRole: string;
  engineState: string;
  uptimeSeconds: number;
  runningJobs: number;
  /** 本节点进程已经运行过的不同任务数（monitor 的 Ran 口径）。 */
  executedJobs: number;
  /** 本节点进程累计执行次数（monitor 的 Executions 口径）。 */
  executions: number;
  /** 节点启动时检测到的 Python/Java/Go 运行时。 */
  runtimes: RuntimeCapabilityView[];
  totalJobs: number;
  /** 'Running' | 'Offline'，供 NodePanel 上色使用 */
  status: 'Running' | 'Offline';
  version?: string;
  error?: string;
}

function toNumber(value: unknown): number {
  if (typeof value === 'number' && Number.isFinite(value)) {
    return value;
  }
  if (typeof value === 'string' && value.trim() !== '') {
    const parsed = Number(value);
    return Number.isFinite(parsed) ? parsed : 0;
  }
  return 0;
}

/** 节点业务端口：引擎约定 Admin 端口 = 节点端口 + 1000。 */
function nodePortFromAdmin(adminPort: number): number {
  return adminPort > 1000 ? adminPort - 1000 : adminPort;
}

/** 在线节点：用引擎自报的 node_id/角色/任务数覆盖本地发现的临时 id。 */
export function mergeNodeStatus(discovered: DiscoveredNodeLike, status: AdminStatusLike): DisplayNode {
  const reportedId = typeof status?.node_id === 'string' ? status.node_id.trim() : '';
  return {
    nodeId: reportedId || discovered.nodeId,
    pid: discovered.pid,
    adminPort: discovered.adminPort,
    port: nodePortFromAdmin(discovered.adminPort),
    nodeRole: status?.node_role || 'Unknown',
    engineState: status?.engine_state || 'Unknown',
    uptimeSeconds: toNumber(status?.uptime_seconds),
    runningJobs: toNumber(status?.running_jobs),
    executedJobs: toNumber(status?.executed_jobs) || toNumber(status?.running_jobs),
    executions: toNumber(status?.total_executions),
    runtimes: (status?.runtimes ?? []).map((runtime) => ({
      name: String(runtime?.name ?? '').trim(),
      available: runtime?.available === true,
      version: String(runtime?.version ?? '').trim(),
      executable: runtime?.executable,
      error: runtime?.error,
    })).filter((runtime) => runtime.name.length > 0),
    totalJobs: toNumber(status?.total_jobs),
    status: 'Running',
    version: status?.version,
  };
}

/** 离线节点：gRPC 连不上时保留本地发现信息，状态明确标 Offline 并带上错误。 */
export function offlineNode(discovered: DiscoveredNodeLike, error?: string): DisplayNode {
  return {
    nodeId: discovered.nodeId,
    pid: discovered.pid,
    adminPort: discovered.adminPort,
    port: nodePortFromAdmin(discovered.adminPort),
    nodeRole: 'Unknown',
    engineState: 'Offline',
    uptimeSeconds: 0,
    runningJobs: 0,
    executedJobs: 0,
    executions: 0,
    runtimes: [],
    totalJobs: 0,
    status: 'Offline',
    error,
  };
}

/**
 * 把运行时能力压成一行展示：Python 3.14.8 · Java ✗ · Go ✗
 */
export function formatRuntimeLabels(runtimes: RuntimeCapabilityView[] | undefined): string {
  return (runtimes ?? []).map((runtime) => {
    const label = runtime.name === 'python'
      ? 'Python'
      : runtime.name === 'java'
        ? 'Java'
        : runtime.name === 'go'
          ? 'Go'
          : runtime.name;
    if (!runtime.available) {
      return `${label} ✗`;
    }

    let version = runtime.version;
    if (runtime.name === 'python') {
      version = /(\d+(?:\.\d+)+)/.exec(version)?.[1] ?? version;
    } else if (runtime.name === 'java') {
      version = /"([^"]+)"/.exec(version)?.[1] ?? /(\d+(?:\.\d+)+)/.exec(version)?.[1] ?? version;
    } else if (runtime.name === 'go') {
      version = /(go\d+(?:\.\d+)*)/.exec(version)?.[1] ?? version;
    }
    return `${label} ${version}`.trim();
  }).join('  ·  ');
}

/**
 * status 表格的紧凑列版本：Py 3.14.8 · J✗ · Go。
 * 状态表必须能塞进 80 列终端，不能再用完整的 “Python / Java” 文案。
 */
export function formatRuntimeStatus(runtimes: RuntimeCapabilityView[] | undefined): string {
  return (runtimes ?? []).map((runtime) => {
    if (runtime.name === 'python') {
      if (!runtime.available) return 'Py✗';
      const version = /(\d+(?:\.\d+)+)/.exec(runtime.version)?.[1] ?? runtime.version;
      return `Py ${version}`;
    }
    if (runtime.name === 'java') {
      if (!runtime.available) return 'J✗';
      const version = /"([^"]+)"/.exec(runtime.version)?.[1] ?? /(\d+(?:\.\d+)+)/.exec(runtime.version)?.[1] ?? runtime.version;
      return `J ${version}`;
    }
    if (runtime.name === 'go') {
      if (!runtime.available) return 'Go✗';
      if (/^binary/i.test(runtime.version)) return 'Go';
      const version = /(go\d+(?:\.\d+)*)/.exec(runtime.version)?.[1] ?? runtime.version;
      return `Go ${version}`;
    }
    return `${runtime.name}${runtime.available ? '' : '✗'}`;
  }).join(' · ');
}


export function summarizeNodes(nodes: DisplayNode[]): {
  running: number;
  activeJobs: number;
  ran: number;
  executions: number;
} {
  return {
    running: nodes.filter((n) => n.status === 'Running').length,
    activeJobs: nodes.reduce((max, n) => Math.max(max, n.totalJobs), 0),
    ran: nodes.reduce((sum, n) => sum + n.executedJobs, 0),
    executions: nodes.reduce((sum, n) => sum + n.executions, 0),
  };
}
