import * as grpc from '@grpc/grpc-js';
import * as protoLoader from '@grpc/proto-loader';
import { existsSync, writeFileSync } from 'fs';
import { tmpdir } from 'os';
import { resolve, dirname, join } from 'path';
import { fileURLToPath } from 'url';
import adminProtoText from '../../../RanScheduler.Core/Proto/admin.proto';

/**
 * Admin gRPC 契约只有一份：引擎仓库里的 <c>RanScheduler.Core/Proto/admin.proto</c>。
 *
 * 构建时（tsup.config.ts 的 onSuccess）把它复制到 dist/admin.proto，运行时从这里读——打出来的
 * dist/cli.js + dist/admin.proto 可以单独拷走使用。从源码直跑（npm run dev）时读引擎那份原件。
 * 以前 CLI 目录里放着一份手抄的副本，和引擎已经漂移过（引擎加了 RPC，CLI 这边没有）。
 */
function resolveProtoPath(): string {
  const here = dirname(fileURLToPath(import.meta.url));
  const candidates = [
    // 构建产物：dist/cli.js 旁边的 admin.proto
    resolve(here, 'admin.proto'),
    // 源码直跑：src/services → 仓库根的引擎 proto
    resolve(here, '../../RanScheduler.Core/Proto/admin.proto'),
    resolve(process.cwd(), 'RanScheduler.Core/Proto/admin.proto'),
    resolve(process.cwd(), '../RanScheduler.Core/Proto/admin.proto'),
  ];

  for (const candidate of candidates) {
    if (existsSync(candidate)) {
      return candidate;
    }
  }

  // pkg 打的 exe 里没有 dist/admin.proto（快照路径不可寻址），proto 已由 esbuild 以文本内联进 bundle：
  // 写到临时文件再交给 proto-loader，exe 从任何目录双击都能用。
  const fallback = join(tmpdir(), `ranscheduler-admin-${process.pid}.proto`);
  writeFileSync(fallback, adminProtoText, 'utf8');
  return fallback;
}

const packageDefinition = protoLoader.loadSync(resolveProtoPath(), {
  keepCase: true,
  longs: String,
  enums: String,
  defaults: true,
  oneofs: true,
});

const protoDescriptor = grpc.loadPackageDefinition(packageDefinition) as any;
const adminProto = protoDescriptor.ranscheduler.admin;

/** 单次 admin gRPC 调用的超时上限（毫秒）。 */
const DEFAULT_CALL_TIMEOUT_MS = 8000;

export interface GrpcClientOptions {
  host: string;
  port: number;
}

export interface AddJobOptions {
  jobType?: string;
  name: string;
  cron: string;
  description?: string;
  assemblyName?: string;
  handlerName?: string;
  artifactPath?: string;
  runtimeArgs?: string;
  httpUrl?: string;
  httpMethod?: string;
  httpHeaders?: string;
  httpBody?: string;
  httpAuthType?: number;
  httpAuthUsername?: string;
  httpAuthSecret?: string;
  allowedNodes?: string;
  maxRetry?: number;
  timeoutSeconds?: number;
  concurrencyPolicy?: number;
  runType?: number;
}

/**
 * 请求/响应里的字段名就是 proto 的定义名（**snake_case**）。
 *
 * proto-loader 配了 `keepCase: true`，字段名与 `.proto` 里写的一致：`job_id` / `node_id` /
 * `http_url` / `is_active`…… 用 JS 习惯的 camelCase 发请求不会报错，只是那些键**在消息里根本不存在**，
 * 服务端读到的全是零值——`rs trigger` 因此把 job id 发成了 0，`task add --type http|dll` 的类型也从来没生效过。
 * 单词字段名（`name` / `cron`）两种写法恰好一致，所以问题只在多词字段上显形。
 */
export class AdminGrpcClient {
  private client: any;

  constructor(options: GrpcClientOptions) {
    const address = `${options.host}:${options.port}`;
    this.client = new adminProto.AdminService(address, grpc.credentials.createInsecure());
  }

  getStatus(): Promise<any> {
    return this.call('getStatus', {});
  }

  stopEngine(force: boolean = false): Promise<any> {
    return this.call('stopEngine', { force });
  }

  getNodes(): Promise<any> {
    return this.call('getNodes', {});
  }

  getNodeDetails(nodeId: string): Promise<any> {
    return this.call('getNodeDetails', { node_id: nodeId });
  }

  getStorageInfo(): Promise<any> {
    return this.call('getStorageInfo', {});
  }

  getJobs(): Promise<any> {
    return this.call('getJobs', {});
  }

  getJobHistory(jobId: number | string): Promise<any> {
    return this.call('getJobHistory', { job_id: toLong(jobId) });
  }

  getSystemMetrics(): Promise<any> {
    return this.call('getSystemMetrics', {});
  }

  triggerJob(jobId: number | string): Promise<any> {
    return this.call('triggerJob', { job_id: toLong(jobId) });
  }

  addJob(options: AddJobOptions): Promise<any> {
    return this.call('addJob', {
      job_type: options.jobType || 'Memory',
      name: options.name,
      cron: options.cron,
      description: options.description || '',
      assembly_name: options.assemblyName || '',
      handler_name: options.handlerName || '',
      artifact_path: options.artifactPath || '',
      runtime_args: options.runtimeArgs || '',
      http_url: options.httpUrl || '',
      http_method: options.httpMethod || '',
      http_headers: options.httpHeaders || '',
      http_body: options.httpBody || '',
      http_auth_type: options.httpAuthType || 0,
      http_auth_username: options.httpAuthUsername || '',
      http_auth_secret: options.httpAuthSecret || '',
      is_active: true,
      allowed_nodes: options.allowedNodes || '',
      max_retry: options.maxRetry || 0,
      timeout_seconds: options.timeoutSeconds || 0,
      concurrency_policy: options.concurrencyPolicy || 0,
      run_type: options.runType === 0 ? 0 : 1,
    });
  }

  updateJob(jobId: number | string, patch: Record<string, unknown>): Promise<any> {
    return this.call('updateJob', {
      job_id: toLong(jobId),
      patch_json: JSON.stringify(patch),
    });
  }

  removeJob(jobId: number | string): Promise<any> {
    return this.call('removeJob', { job_id: toLong(jobId) });
  }

  /**
   * 订阅引擎的实时日志。
   *
   * 这是唯一能在**引擎不在本机**时看到日志的通道；`logs/<nodeId>.log` 是本机文件副本。
   * 服务端按日志缓冲区的自增序号推进，因此重连后不会重复也不会漏（缓冲上限 1000 条，
   * 断得太久只能看到最近的那一批）。
   *
   * @param tailLines 首次拉取的行数
   * @returns gRPC 流；调用方用 on('data'|'error'|'end') 消费，用 cancel() 结束
   */
  streamLogs(tailLines: number = 50, nodeId: string = '', logType: string = 'All', jobId?: string | number): any {
    return this.client.streamLogs({
      node_id: nodeId,
      log_level: 'All',
      tail_lines: tailLines,
      log_type: logType,
      job_id: jobId ? toLong(jobId) : '0',
    });
  }

  /**
   * 单次调用默认 8 秒超时。
   *
   * 没有 deadline 时，只要引擎那边卡住（最常见的是数据库连不上，每条查询都要等满连接超时），
   * CLI 就会一直挂着——用户看到的是"rs 命令很慢"。设上限后至少能在有限时间内给出明确错误。
   */
  private call(method: string, request: any, timeoutMs: number = DEFAULT_CALL_TIMEOUT_MS): Promise<any> {
    return new Promise((resolve, reject) => {
      const deadline = new Date(Date.now() + timeoutMs);
      this.client[method](request, { deadline }, (err: any, response: any) => {
        if (err) {
          if (err.code === grpc.status.DEADLINE_EXCEEDED) {
            reject(
              new Error(
                '引擎在 ' + timeoutMs / 1000 + ' 秒内没有响应：数据库可能不可用，或引擎卡住了'
              )
            );
            return;
          }
          reject(err);
        } else {
          resolve(response);
        }
      });
    });
  }

  close(): void {
    grpc.closeClient(this.client);
  }
}

/** proto 的 int64 在 JS 里用字符串最稳（proto-loader 配 longs: String）。 */
function toLong(value: number | string): string {
  return typeof value === 'string' ? value : String(value);
}
