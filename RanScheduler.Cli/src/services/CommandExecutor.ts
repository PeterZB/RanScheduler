import { EngineService, IS_PACKAGED } from './engineService';
import { AdminGrpcClient } from './grpcClient';
import { parseArgv, parseCommand } from './CommandParser';
import { formatLocalDateTime } from './timeFormat';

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

export async function getStatus(): Promise<CommandResult> {
  const discovered = EngineService.getDiscoveredNodes();
  if (discovered.length === 0) {
    return {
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

  const lines: string[] = [];
  lines.push('Node           Role       State      Uptime     Jobs      PID');
  lines.push('─'.repeat(62));
  for (const n of results) {
    const stateStr = `${n.state === 'Running' ? '●' : '○'} ${n.state}`;
    const base = [
      n.nodeId.padEnd(14),
      n.role.padEnd(10),
      stateStr.padEnd(10),
      formatUptime(n.uptime).padEnd(10),
      `${n.executedJobs}/${n.totalJobs}`.padEnd(9),
      String(n.pid).padEnd(8),
    ].join('');
    lines.push(base + (n.error ? `  [${n.error}]` : ''));
  }
  return { output: lines.join('\n'), status: 'success' };
}

export async function restartNode(configFile?: string): Promise<CommandResult> {
  const lines: string[] = [];
  try {
    const nodes = EngineService.getDiscoveredNodes();
    let targetConfig = configFile;
    let targetNodeId = '';

    if (!targetConfig && nodes.length > 0) {
      targetNodeId = nodes[0].nodeId;
      // 用节点启动时录下的真实配置路径。旧实现是拼 `<nodeId>.yaml`——配置文件不叫这个名字、
      // 或者不在 config/ 与仓库根下时（例如临时目录里的绝对路径），重启必然报 Config file not found。
      targetConfig = nodes[0].configFile ?? `${targetNodeId}.yaml`;
    }

    if (!targetConfig) {
      return { output: 'No running nodes to restart, and no --config specified', status: 'error' };
    }

    lines.push(`Config: ${targetConfig}`);

    if (targetNodeId) {
      const n = nodes.find((x) => x.nodeId === targetNodeId);
      if (n) {
        lines.push(`Stopping ${n.nodeId}...`);
        await EngineService.stopNode(n.nodeId, false, n.adminPort);
        lines.push(`✓ ${n.nodeId} stopped`);
      }
    } else {
      const nodeIdFromConfig = targetConfig.replace('.yaml', '').replace('.yml', '');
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

export async function triggerJob(jobId: string, nodeId?: string): Promise<CommandResult> {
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

  try {
    const client = new AdminGrpcClient({ host: 'localhost', port: targetNode.adminPort });
    const res = await client.triggerJob(jobId);
    client.close();
    return { output: `${targetNode.nodeId}: ${res.message || 'OK'}`, status: 'success' };
  } catch (err: any) {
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
export async function listTasks(nodeId?: string): Promise<CommandResult> {
  const conn = connectToNode(nodeId);
  if ('error' in conn) return conn.error;

  try {
    const res = await conn.client.getJobs();
    conn.client.close();

    const jobs = res.jobs || [];
    if (jobs.length === 0) {
      return { output: `No jobs on ${conn.nodeId}. Add one with \`task add\`.`, status: 'info' };
    }

    const lines: string[] = [];
    lines.push('ID                Type      Name                           Next trigger            Retry');
    lines.push('─'.repeat(92));
    for (const job of jobs) {
      // proto 用 keepCase: true，字段名就是 proto 里的 snake_case（job_id / job_name …）；
      // 按 camelCase 取会全是 undefined，表格里只剩一排 undefined
      lines.push(
        [
          // job id 是 15-16 位的毫秒时间戳，列宽不到 17 会和类型挤在一起
          String(job.job_id ?? job.jobId ?? '-').padEnd(18),
          String(job.job_type ?? job.jobType ?? '-').padEnd(10),
          String(job.job_name ?? job.jobName ?? '-').slice(0, 30).padEnd(31),
          formatLocalDateTime(job.next_trigger ?? job.nextTrigger).slice(0, 23).padEnd(24),
          String(job.retry_count ?? job.retryCount ?? 0).padEnd(5),
        ].join('')
      );
    }
    lines.push('');
    lines.push(`${jobs.length} job(s) on ${conn.nodeId}`);
    return { output: lines.join('\n'), status: 'success' };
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

  const jobType = type === 'memory' ? 'Memory' : type === 'http' ? 'Http' : type === 'dll' ? 'Dll' : '';
  if (!jobType) {
    return { output: `Unknown --type '${type}'. Use memory, http or dll.`, status: 'error' };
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
  };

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

