import { EngineService, IS_PACKAGED } from './engineService';
import { AdminGrpcClient } from './grpcClient';
import { parseArgv, parseCommand } from './CommandParser';
import { formatLocalDateTime } from './timeFormat';
import { formatTaskList } from './taskListFormat';

export interface CommandResult {
  output: string;
  status: 'success' | 'error' | 'info';
}

export async function startEngine(configFile: string): Promise<CommandResult> {
  try {
    // 打包版没给配置时默认 memory.yaml（零依赖、自动生成），避免直接报 "Config file is required"
    const effectiveConfig = configFile || (IS_PACKAGED ? 'memory.yaml' : configFile);
    const node = await EngineService.startNode(effectiveConfig);
    const wasAlreadyRunning = !node.process;
    const lines = wasAlreadyRunning
      ? [
          `Node '${node.nodeId}' is already running`,
          `  Config:     ${configFile}`,
          `  Port:       ${node.port}`,
          `  Admin Port: ${node.adminPort}`,
          `  PID:        ${node.pid}`,
          `  Next:       rs status · rs logs · rs task list · rs stop`,
        ]
      : [
          'Engine started successfully',
          `  Config:     ${configFile}`,
          `  Node ID:    ${node.nodeId}`,
          `  Port:       ${node.port}`,
          `  Admin Port: ${node.adminPort}`,
          `  PID:        ${node.pid}`,
          `  Log:        ${node.logFile}`,
          `  Next:       rs status · rs logs --plain --seconds 5 · rs task list`,
        ];
    return { output: lines.join('\n'), status: wasAlreadyRunning ? 'info' : 'success' };
  } catch (err: any) {
    return { output: `Failed to start engine: ${err.message}`, status: 'error' };
  }
}

/**
 * `rs stop`：停止节点。
 *
 * 只跑着一个节点时不需要 `--all`（单机是最常见的用法）；有多个节点时必须显式指定 `--node`
 * 或 `--all`——批量停掉别人的集群不该是一次手滑的默认行为。
 */
export async function stopNodes(options: {
  all?: boolean;
  force?: boolean;
  node?: string;
}): Promise<CommandResult> {
  const nodes = EngineService.getDiscoveredNodes();
  if (nodes.length === 0) {
    return { output: 'No nodes running', status: 'info' };
  }

  let targets = nodes;
  if (options.node) {
    targets = nodes.filter((n) => n.nodeId === options.node);
    if (targets.length === 0) {
      return {
        output: `Node ${options.node} not found. Running: ${nodes.map((n) => n.nodeId).join(', ')}`,
        status: 'error',
      };
    }
  } else if (!options.all) {
    if (nodes.length > 1) {
      return {
        output:
          `${nodes.length} nodes are running (${nodes.map((n) => n.nodeId).join(', ')}).\n` +
          'Specify --node <nodeId> to stop one, or --all to stop every node.',
        status: 'error',
      };
    }
    targets = nodes.slice(0, 1);
  }

  const lines: string[] = [];
  for (const n of targets) {
    try {
      await EngineService.stopNode(n.nodeId, options.force || false, n.adminPort);
      lines.push(`✓ ${n.nodeId}: stopped`);
    } catch (err: any) {
      lines.push(`✗ ${n.nodeId}: failed - ${err.message}`);
    }
  }

  const hasError = lines.some((l) => l.startsWith('✗'));
  return { output: lines.join('\n'), status: hasError ? 'error' : 'success' };
}

export async function getStatus(json: boolean = false): Promise<CommandResult> {
  const discovered = EngineService.getDiscoveredNodes();
  if (discovered.length === 0) {
    return json
      ? { output: JSON.stringify({ nodes: [] }, null, 2), status: 'info' }
      : {
          output: 'No nodes running\nUse `start --config <file>` to start an engine',
          status: 'info',
        };
  }

  const results = await Promise.all(
    discovered.map(async (n) => {
      try {
        const client = new AdminGrpcClient({ host: 'localhost', port: n.adminPort });
        const status = await client.getStatus();
        client.close();
        return {
          nodeId: status.node_id || n.nodeId,
          pid: n.pid,
          role: status.node_role || 'Unknown',
          state: status.engine_state || 'Unknown',
          uptime: status.uptime_seconds || 0,
          runningJobs: status.running_jobs || 0,
          executedJobs: status.executed_jobs || status.running_jobs || 0,
          totalJobs: status.total_jobs || 0,
          runtimes: status.runtimes || [],
        };
      } catch (err: any) {
        return {
          nodeId: n.nodeId,
          pid: n.pid,
          role: 'Unknown',
          state: 'Offline',
          uptime: 0,
          runningJobs: 0,
          executedJobs: 0,
          totalJobs: 0,
          runtimes: [],
          error: err.message,
        };
      }
    })
  );

  const formatUptime = (seconds: number) => {
    if (seconds < 60) return `${seconds}s`;
    if (seconds < 3600) return `${Math.floor(seconds / 60)}m`;
    return `${Math.floor(seconds / 3600)}h ${Math.floor((seconds % 3600) / 60)}m`;
  };

  if (json) {
    return { output: JSON.stringify({ nodes: results }, null, 2), status: 'success' };
  }

  const lines: string[] = [];
  lines.push('Node         Role     State      Uptime Active Ran  PID');
  lines.push('─'.repeat(57));
  for (const n of results) {
    const stateStr = `${n.state === 'Running' ? '●' : '○'} ${n.state}`;
    const line =
      n.nodeId.padEnd(13) +
      n.role.padEnd(9) +
      stateStr.slice(0, 10).padEnd(11) +
      formatUptime(n.uptime).padEnd(7) +
      String(n.totalJobs).padEnd(7) +
      String(n.executedJobs).padEnd(5) +
      String(n.pid).padEnd(6);
    lines.push(line + (n.error ? `  [${n.error}]` : ''));
  }
  return { output: lines.join('\n'), status: 'success' };
}

export async function restartNode(configFile?: string, nodeId?: string): Promise<CommandResult> {
  const lines: string[] = [];
  try {
    const nodes = EngineService.getDiscoveredNodes();
    let targetConfig = configFile;
    let targetNode = nodeId ? nodes.find((x) => x.nodeId === nodeId) : undefined;

    if (nodeId && !targetNode) {
      return {
        output: `Node ${nodeId} not found. Running: ${nodes.map((n) => n.nodeId).join(', ') || '(none)'}`,
        status: 'error',
      };
    }

    if (!targetNode && !nodeId && nodes.length > 0) {
      targetNode = nodes[0];
      targetConfig = targetConfig ?? targetNode.configFile;
    }

    if (!targetConfig && targetNode) {
      targetConfig = targetNode.configFile;
    }

    if (!targetConfig) {
      return { output: 'No running nodes to restart, and no --config specified', status: 'error' };
    }

    lines.push(`Config: ${targetConfig}`);
    if (targetNode) {
      lines.push(`Stopping ${targetNode.nodeId}...`);
      await EngineService.stopNode(targetNode.nodeId, false, targetNode.adminPort);
      lines.push(`✓ ${targetNode.nodeId} stopped`);
    } else {
      const nodeIdFromConfig = targetConfig.replace(/\.ya?ml$/i, '');
      const n = nodes.find((x) => x.nodeId === nodeIdFromConfig);
      if (n) {
        lines.push(`Stopping ${n.nodeId}...`);
        await EngineService.stopNode(n.nodeId, false, n.adminPort);
        lines.push(`✓ ${n.nodeId} stopped`);
      }
    }

    await new Promise((r) => setTimeout(r, 2000));
    lines.push(`Starting ${targetConfig}...`);
    await EngineService.startNode(targetConfig);
    lines.push(`✓ ${targetConfig} started`);
    return { output: lines.join('\n'), status: 'success' };
  } catch (err: any) {
    lines.push(`✗ Failed: ${err.message}`);
    return { output: lines.join('\n'), status: 'error' };
  }
}
/**
 * `rs doctor`：检查本机发现的节点、Admin 连通性、运行时和存储配置。
 */
export async function doctor(): Promise<CommandResult> {
  const nodes = EngineService.getDiscoveredNodes();
  const lines: string[] = ['RanScheduler Doctor', ''];

  if (nodes.length === 0) {
    lines.push('[FAIL] No running engine discovered');
    lines.push('       Start one with: rs start --config <file>');
    return { output: lines.join('\n'), status: 'error' };
  }

  lines.push(`[OK]   Discovered ${nodes.length} node(s)`);
  let reachable = 0;
  let storageChecked = false;

  for (const node of nodes) {
    try {
      const client = new AdminGrpcClient({ host: 'localhost', port: node.adminPort });
      const status = await client.getStatus();
      reachable += 1;
      lines.push(`[OK]   ${node.nodeId} Admin reachable (${status.node_role || 'Unknown'}, ${status.engine_state || 'Unknown'})`);

      const runtimes = status.runtimes || [];
      for (const runtime of runtimes) {
        if (runtime.available) {
          lines.push(`[OK]   ${node.nodeId} runtime ${runtime.name}: ${runtime.version}`);
        } else {
          lines.push(`[WARN] ${node.nodeId} runtime ${runtime.name}: missing${runtime.error ? ` (${runtime.error})` : ''}`);
        }
      }

      if (!storageChecked) {
        try {
          const storage = await client.getStorageInfo();
          storageChecked = true;
          if (storage.configured) {
            lines.push(`[OK]   DLL storage: ${storage.type || 'unknown'} ${storage.path || ''}`);
            if (!storage.exists) {
              lines.push('[WARN] DLL storage path does not exist');
            }
          } else {
            lines.push('[INFO] DLL storage: not configured');
          }
        } catch (err: any) {
          lines.push(`[WARN] DLL storage check failed: ${err.message}`);
        }
      }

      client.close();
    } catch (err: any) {
      lines.push(`[FAIL] ${node.nodeId} Admin unreachable: ${err.message}`);
    }
  }

  lines.push('');
  if (reachable === 0) {
    lines.push('[FAIL] No node reachable over Admin gRPC');
    return { output: lines.join('\n'), status: 'error' };
  }

  lines.push(`[OK]   ${reachable}/${nodes.length} node(s) reachable`);
  return { output: lines.join('\n'), status: 'success' };
}

export async function triggerJob(jobId: string, nodeId?: string, wait: boolean = false): Promise<CommandResult> {
  if (!jobId) {
    return { output: 'Please specify --job <jobId>', status: 'error' };
  }

  const nodes = EngineService.getDiscoveredNodes();
  if (nodes.length === 0) {
    return { output: 'No nodes running', status: 'error' };
  }

  const targetNode = nodeId ? nodes.find((n) => n.nodeId === nodeId) : nodes[0];
  if (!targetNode) {
    return { output: `Node ${nodeId || '(default)'} not found`, status: 'error' };
  }

  const client = new AdminGrpcClient({ host: 'localhost', port: targetNode.adminPort });
  try {
    const triggeredAt = Math.floor(Date.now() / 1000) - 1;
    const res = await client.triggerJob(jobId);
    if (res?.success === false) {
      client.close();
      return { output: `${targetNode.nodeId}: ${res.message || 'trigger rejected'}`, status: 'error' };
    }

    if (!wait) {
      client.close();
      return { output: `${targetNode.nodeId}: ${res.message || 'OK'}`, status: 'success' };
    }

    const deadline = Date.now() + 30_000;
    while (Date.now() < deadline) {
      const history = await client.getJobHistory(jobId);
      const records = history.executions || [];
      const latest = records.find((record: any) =>
        Number(record.timestamp) >= triggeredAt &&
        (record.status === 'Completed' || record.status === 'Failed')
      );
      if (latest) {
        const status = latest.status === 'Completed' ? 'success' : 'error';
        const duration = Number(latest.execution_time_ms) > 0 ? ` ${latest.execution_time_ms}ms` : '';
        const detail = String(latest.log || '').replace(/\s+/g, ' ').trim();
        client.close();
        return {
          output: `${targetNode.nodeId}: Job ${jobId} ${latest.status}${duration}${detail ? `\n  ${detail.slice(0, 200)}` : ''}`,
          status,
        };
      }
      await new Promise((resolve) => setTimeout(resolve, 500));
    }

    client.close();
    return { output: `${targetNode.nodeId}: Job ${jobId} triggered, but no result within 30s`, status: 'info' };
  } catch (err: any) {
    client.close();
    return { output: `${targetNode.nodeId}: ${err.message}`, status: 'error' };
  }
}

/** 连接第一个（或用 --node 指定的）在跑节点的 Admin 端口。 */
function connectToNode(
  nodeId?: string
): { client: AdminGrpcClient; nodeId: string } | { error: CommandResult } {
  const nodes = EngineService.getDiscoveredNodes();
  if (nodes.length === 0) {
    return { error: { output: 'No nodes running. Start one with `start --config <file>`.', status: 'error' } };
  }

  const target = nodeId ? nodes.find((n) => n.nodeId === nodeId) : nodes[0];
  if (!target) {
    return {
      error: {
        output: `Node ${nodeId} not found. Running: ${nodes.map((n) => n.nodeId).join(', ')}`,
        status: 'error',
      },
    };
  }

  return { client: new AdminGrpcClient({ host: 'localhost', port: target.adminPort }), nodeId: target.nodeId };
}

function flagString(flags: Record<string, string | boolean>, ...names: string[]): string {
  for (const name of names) {
    const value = flags[name];
    if (typeof value === 'string') return value;
  }
  return '';
}

/**
 * 把两种入参形态统一成旗标表：已分词的数组（CLI 入口）或一整行原文（REPL）。
 */
function toFlags(rawArgs: string | string[]): Record<string, string | boolean> {
  return Array.isArray(rawArgs)
    ? parseArgv(rawArgs).flags
    : parseCommand(`task ${rawArgs}`).flags;
}

/**
 * `rs task list`：列出引擎里的任务。
 *
 * 数据来自 Admin gRPC 的 GetJobs（引擎把它手上的 DB 任务与内存任务合并后返回），
 * 因此看到的是引擎**现在真的会调度**的任务，而不是库里有哪些行。
 */
export async function listTasks(nodeId?: string, json: boolean = false): Promise<CommandResult> {
  const conn = connectToNode(nodeId);
  if ('error' in conn) return conn.error;

  try {
    const res = await conn.client.getJobs();
    conn.client.close();

    const jobs = res.jobs || [];
    if (json) {
      return { output: JSON.stringify(jobs, null, 2), status: 'success' };
    }
    if (jobs.length === 0) {
      return { output: `No jobs on ${conn.nodeId}. Add one with \`task add\`.`, status: 'info' };
    }

    let lines = formatTaskList(
      jobs.map((job: any) => ({
        id: String(job.job_id ?? job.jobId ?? '-'),
        type: String(job.job_type ?? job.jobType ?? '-'),
        name: String(job.job_name ?? job.jobName ?? '-'),
        status: String(job.status ?? '-'),
        nextTrigger: String(job.next_trigger ?? job.nextTrigger ?? ''),
        retry: Number(job.retry_count ?? job.retryCount ?? 0),
      })),
      process.stdout.columns || 100
    );
    lines += `\n`;
    return { output: `${lines}${jobs.length} job(s) on ${conn.nodeId}`, status: 'success' };
  } catch (err: any) {
    conn.client.close();
    return { output: `Failed to list jobs: ${err.message}`, status: 'error' };
  }
}

/**
 * `rs task add`：通过 Admin gRPC 在引擎里新增一个任务。
 *
 * 三种类型（--type）：
 *   memory（默认）进程内任务，执行体只写一条日志，重启即消失；
 *   http            远程调用，引擎另写一份请求配置，按 cron 发请求；
 *   dll             程序集入口（--assembly + --handler），由引擎的 Dll 分发路径执行。
 *
 * 参数可以直接给 `process.argv` 那种已分词的数组（CLI 入口用它，引号保护在 OS 层已经生效），
 * 也可以给 REPL 里那一整行原文（走 parseCommand 处理引号）。
 */
export async function addTask(rawArgs: string | string[]): Promise<CommandResult> {
  const flags = toFlags(rawArgs);

  const name = flagString(flags, 'name', 'n');
  const cron = flagString(flags, 'cron', 'c');
  const type = (flagString(flags, 'type', 't') || 'memory').toLowerCase();

  if (!name) {
    return { output: 'Missing --name. Example: task add --name hello --cron "0/10 * * * * ?"', status: 'error' };
  }
  if (!cron) {
    return { output: 'Missing --cron. Example: --cron "0/10 * * * * ?" (6 fields: sec min hour day month dow)', status: 'error' };
  }

  const jobTypes: Record<string, string> = {
    memory: 'Memory',
    http: 'Http',
    dll: 'Dll',
    python: 'PythonScript',
    go: 'Go',
    java: 'Java',
  };
  const jobType = jobTypes[type] || '';
  if (!jobType) {
    return { output: `Unknown --type '${type}'. Use memory, http, dll, python, go or java.`, status: 'error' };
  }

  const conn = connectToNode(flagString(flags, 'node'));
  if ('error' in conn) return conn.error;

  const options: any = {
    jobType,
    name,
    cron,
    description: flagString(flags, 'description', 'd'),
    allowedNodes: flagString(flags, 'nodes'),
    maxRetry: parseInt(flagString(flags, 'retry') || '0', 10) || 0,
    timeoutSeconds: parseInt(flagString(flags, 'timeout') || '0', 10) || 0,
    concurrencyPolicy: 0,
    runType: flags.once === true ? 0 : 1,
  };

  if (options.timeoutSeconds < 0) {
    conn.client.close();
    return { output: '--timeout must be 0 or a positive number of seconds.', status: 'error' };
  }

  const concurrency = (flagString(flags, 'concurrency') || 'allow').toLowerCase();
  if (concurrency !== 'allow' && concurrency !== 'forbid') {
    conn.client.close();
    return { output: `Unknown --concurrency '${concurrency}'. Use allow or forbid.`, status: 'error' };
  }
  options.concurrencyPolicy = concurrency === 'forbid' ? 1 : 0;

  if (jobType === 'Http') {
    options.httpUrl = flagString(flags, 'url');
    options.httpMethod = flagString(flags, 'method');
    options.httpHeaders = flagString(flags, 'headers');
    options.httpBody = flagString(flags, 'body');

    const authType = (flagString(flags, 'auth') || '').toLowerCase();
    if (authType) {
      const authTypes: Record<string, number> = { basic: 1, bearer: 2, apikey: 3 };
      if (!(authType in authTypes)) {
        conn.client.close();
        return { output: `Unknown --auth '${authType}'. Use basic, bearer or apikey.`, status: 'error' };
      }
      options.httpAuthType = authTypes[authType];
      options.httpAuthUsername = flagString(flags, 'auth-user');
      options.httpAuthSecret = flagString(flags, 'auth-secret');
    }

    if (!options.httpUrl) {
      conn.client.close();
      return { output: 'Http tasks need --url <absolute http(s) address>.', status: 'error' };
    }
  }

  if (jobType === 'Dll') {
    options.assemblyName = flagString(flags, 'assembly');
    options.handlerName = flagString(flags, 'handler');
    if (!options.assemblyName || !options.handlerName) {
      conn.client.close();
      return {
        output: 'Dll tasks need --assembly <name> and --handler <Namespace.Type::Method>.',
        status: 'error',
      };
    }
  }

  if (jobType === 'PythonScript' || jobType === 'Go' || jobType === 'Java') {
    options.artifactPath =
      flagString(flags, 'script') ||
      flagString(flags, 'binary') ||
      flagString(flags, 'jar') ||
      flagString(flags, 'path');
    options.handlerName =
      flagString(flags, 'entry') ||
      flagString(flags, 'class');
    options.runtimeArgs = flagString(flags, 'args-json') || flagString(flags, 'args');

    const artifactFlag = jobType === 'PythonScript' ? '--script' : jobType === 'Go' ? '--binary' : '--jar';
    if (!options.artifactPath) {
      conn.client.close();
      return {
        output: `${jobType} tasks need ${artifactFlag} <path>.`,
        status: 'error',
      };
    }
  }

  try {
    const res = await conn.client.addJob(options);
    conn.client.close();
    if (!res.success) {
      return { output: res.message || 'The engine rejected the job.', status: 'error' };
    }
    return {
      output: [
        res.message,
        `  Node: ${conn.nodeId}`,
        `  Type: ${jobType}`,
        `  Cron: ${cron}`,
      ].join('\n'),
      status: 'success',
    };
  } catch (err: any) {
    conn.client.close();
    return { output: `Failed to add the job: ${err.message}`, status: 'error' };
  }
}

/**
 * `rs task history <jobId>`：读取 Admin.GetJobHistory，显示最近执行记录。
 */
export async function getTaskHistory(rawArgs: string | string[]): Promise<CommandResult> {
  const flags = toFlags(rawArgs);
  const jobId = flagString(flags, 'id', 'j') || (Array.isArray(rawArgs) ? rawArgs.find((arg) => /^\d+$/.test(arg)) : undefined);
  if (!jobId) {
    return { output: 'Missing job id. Example: task history 179602496972363', status: 'error' };
  }

  const conn = connectToNode(flagString(flags, 'node'));
  if ('error' in conn) return conn.error;

  try {
    const history = await conn.client.getJobHistory(jobId);
    conn.client.close();
    if (flags.json === true) {
      return { output: JSON.stringify(history, null, 2), status: 'success' };
    }
    const records = history.executions || [];
    const title = `Job ${history.job_id || jobId}${history.job_name ? ` - ${history.job_name}` : ''}`;
    if (records.length === 0) {
      return { output: `${title}\nNo execution history.`, status: 'info' };
    }

    const limit = Math.max(1, parseInt(flagString(flags, 'limit') || '20', 10) || 20);
    const lines = [title, `Last ${Math.min(limit, records.length)} execution(s):`, ''];
    for (const record of records.slice(0, limit)) {
      const timestamp = Number(record.timestamp) > 0
        ? formatLocalDateTime(new Date(Number(record.timestamp) * 1000).toISOString())
        : '-';
      const duration = Number(record.execution_time_ms) > 0 ? `${record.execution_time_ms}ms` : '-';
      const status = String(record.status || 'Unknown');
      const node = String(record.node_id || '-');
      const result = String(record.log || '').replace(/\s+/g, ' ').trim();
      lines.push(`${timestamp}  ${status.padEnd(10)}  ${node.padEnd(8)}  ${duration.padEnd(8)}`);
      if (result) {
        lines.push(`  ${result.slice(0, 160)}`);
      }
    }
    return { output: lines.join('\n'), status: 'success' };
  } catch (err: any) {
    conn.client.close();
    return { output: `Failed to get job history: ${err.message}`, status: 'error' };
  }
}

/**
 * `rs task update --id ...`：保留 JobId，只更新指定字段。
 */
export async function updateTask(rawArgs: string | string[]): Promise<CommandResult> {
  const flags = toFlags(rawArgs);
  const jobId = flagString(flags, 'id', 'j');
  if (!jobId) {
    return { output: 'Missing --id. Example: task update --id 1796... --cron "0 0/5 * * * ?"', status: 'error' };
  }

  const patch: Record<string, unknown> = {};
  const has = (...names: string[]) => names.some((key) => flags[key] !== undefined);
  const name = flagString(flags, 'name', 'n');
  const cron = flagString(flags, 'cron', 'c');
  const description = flagString(flags, 'description', 'd');
  const retry = flagString(flags, 'retry');
  const nodes = flagString(flags, 'nodes');
  const args = flagString(flags, 'args-json') || flagString(flags, 'args');
  const artifact = flagString(flags, 'artifact') || flagString(flags, 'script') || flagString(flags, 'binary') || flagString(flags, 'jar') || flagString(flags, 'path');
  const handler = flagString(flags, 'entry') || flagString(flags, 'class') || flagString(flags, 'handler');
  const timeout = flagString(flags, 'timeout');
  const concurrency = (flagString(flags, 'concurrency') || '').toLowerCase();

  if (has('name', 'n')) patch.name = name;
  if (has('cron', 'c')) patch.cron = cron;
  if (has('description', 'd')) patch.description = description;
  if (has('retry')) patch.retry = parseInt(retry, 10) || 0;
  if (has('nodes')) patch.nodes = nodes;
  if (has('args-json', 'args')) patch.args = args;
  if (has('artifact', 'script', 'binary', 'jar', 'path')) patch.artifact_path = artifact;
  if (has('entry', 'class', 'handler')) patch.handler = handler;
  if (has('timeout')) patch.timeout = parseInt(timeout, 10) || 0;
  if (concurrency) {
    if (concurrency !== 'allow' && concurrency !== 'forbid') {
      return { output: `Unknown --concurrency '${concurrency}'. Use allow or forbid.`, status: 'error' };
    }
    patch.concurrency = concurrency === 'forbid' ? 1 : 0;
  }
  if (flags.once === true) patch.run_type = 0;

  if (Object.keys(patch).length === 0) {
    return { output: 'Nothing to update. Pass --name/--cron/--retry/--nodes/--args-json/--timeout/--concurrency.', status: 'error' };
  }

  const conn = connectToNode(flagString(flags, 'node'));
  if ('error' in conn) return conn.error;
  try {
    const res = await conn.client.updateJob(jobId, patch);
    conn.client.close();
    return res.success
      ? { output: res.message || `Job ${jobId} updated.`, status: 'success' }
      : { output: res.message || 'The engine rejected the update.', status: 'error' };
  } catch (err: any) {
    conn.client.close();
    return { output: `Failed to update job: ${err.message}`, status: 'error' };
  }
}

async function setTaskActive(rawArgs: string | string[], active: boolean): Promise<CommandResult> {
  const flags = toFlags(rawArgs);
  const jobId = flagString(flags, 'id', 'j');
  if (!jobId) {
    return { output: `Missing --id. Example: task ${active ? 'enable' : 'disable'} --id 1796...`, status: 'error' };
  }
  const conn = connectToNode(flagString(flags, 'node'));
  if ('error' in conn) return conn.error;
  try {
    const res = await conn.client.updateJob(jobId, { active });
    conn.client.close();
    return res.success
      ? { output: res.message || `Job ${jobId} ${active ? 'enabled' : 'disabled'}.`, status: 'success' }
      : { output: res.message || 'The engine rejected the update.', status: 'error' };
  } catch (err: any) {
    conn.client.close();
    return { output: `Failed to ${active ? 'enable' : 'disable'} job: ${err.message}`, status: 'error' };
  }
}

export function enableTask(rawArgs: string | string[]): Promise<CommandResult> {
  return setTaskActive(rawArgs, true);
}

export function disableTask(rawArgs: string | string[]): Promise<CommandResult> {
  return setTaskActive(rawArgs, false);
}

/** `rs task rm --id <jobId>`：删除一个任务（连同它的 HTTP 配置行）。 */
export async function removeTask(rawArgs: string | string[]): Promise<CommandResult> {
  const flags = toFlags(rawArgs);

  const jobId = flagString(flags, 'id', 'j');
  if (!jobId) {
    return { output: 'Missing --id. Example: task rm --id 175900000000000', status: 'error' };
  }

  const conn = connectToNode(flagString(flags, 'node'));
  if ('error' in conn) return conn.error;

  try {
    const res = await conn.client.removeJob(jobId);
    conn.client.close();
    return {
      output: `${conn.nodeId}: ${res.message || (res.success ? 'removed' : 'failed')}`,
      status: res.success ? 'success' : 'error',
    };
  } catch (err: any) {
    conn.client.close();
    return { output: `Failed to remove the job: ${err.message}`, status: 'error' };
  }
}

