import * as grpc from '@grpc/grpc-js';
import * as protoLoader from '@grpc/proto-loader';
import { existsSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

/**
 * 进程内的 Admin gRPC 假引擎。
 *
 * E2E 不启动真正的 .NET 引擎（那需要 dotnet build + 数据库，CI 上慢且不稳定），
 * 而是在测试进程里按 `admin.proto` 起一个 AdminService：
 *   - CLI 走的是真实 gRPC 编解码与真实服务发现，只是对面的实现是桩；
 *   - 桩把收到的请求原样记下来，测试既能断言 CLI 的输出，也能断言**请求字段**
 *     （snake_case 漂移这类问题只会在请求侧显形，输出侧看不出来）。
 */

const CLI_DIR = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');

/** 构建产物里的 proto：与 dist/cli.js 一起发布，测试的就是这份契约。 */
export const PROTO_PATH = path.join(CLI_DIR, 'dist', 'admin.proto');

export interface RecordedCall {
  method: string;
  request: any;
}

/** 假引擎的行为开关：每个测试可以按需改。 */
export interface MockAdminState {
  /** GetStatus 的返回值 */
  status: any;
  /** GetJobs 的返回值 */
  jobs: any[];
  /** GetJobHistory 的返回值 */
  history: any;
  /** AddJob 的返回值构造函数（默认成功） */
  addJob: (request: any) => any;
  /** UpdateJob 的返回值构造函数 */
  updateJob: (request: any) => any;
  /** RemoveJob 的返回值构造函数 */
  removeJob: (request: any) => any;
  /** TriggerJob 的返回值构造函数 */
  triggerJob: (request: any) => any;
  /** StreamLogs 首次推送的日志条目 */
  logEntries: any[];
  /** StopEngine 被调用时触发（用来让占位引擎进程退出，模拟真实停机的时序） */
  onStopEngine?: () => void;
}

let cachedAdminProto: any = null;

function loadAdminProto(): any {
  if (cachedAdminProto) {
    return cachedAdminProto;
  }
  if (!existsSync(PROTO_PATH)) {
    throw new Error(`找不到 ${PROTO_PATH}：先运行 \`npm run build\`（E2E 测的是 dist 构建产物）`);
  }
  const definition = protoLoader.loadSync(PROTO_PATH, {
    keepCase: true,
    longs: String,
    enums: String,
    defaults: true,
    oneofs: true,
  });
  cachedAdminProto = (grpc.loadPackageDefinition(definition) as any).ranscheduler.admin;
  return cachedAdminProto;
}

/** 默认引擎状态：Running、单机、已跑 75 秒、1 个在跑 / 共 3 个任务。 */
function defaultStatus(): any {
  return {
    node_id: 'e2e-node',
    node_role: 'Single',
    engine_state: 'Running',
    uptime_seconds: 75,
    running_jobs: 1,
    total_jobs: 3,
    version: '0.2.0',
  };
}

/** 默认任务清单：一条内存任务、一条 HTTP 任务。 */
function defaultJobs(): any[] {
  return [
    {
      job_id: '1759000000000001',
      job_name: 'e2e-job-memory',
      job_type: 'Memory',
      status: 'Active',
      next_trigger: '2026-11-25T12:00:00+00:00',
      retry_count: 0,
    },
    {
      job_id: '1759000000000002',
      job_name: 'e2e-job-http',
      job_type: 'Http',
      status: 'Active',
      next_trigger: '2026-11-25T12:01:00+00:00',
      retry_count: 2,
    },
  ];
}

export class MockAdminServer {
  readonly calls: RecordedCall[] = [];
  readonly state: MockAdminState = {
    status: defaultStatus(),
    jobs: defaultJobs(),
    history: { job_id: '0', job_name: '', executions: [] },
    addJob: () => ({
      success: true,
      message: 'Job 1759000000000099 added successfully',
      job_id: '1759000000000099',
    }),
    updateJob: (request: any) => ({ success: true, message: `Job ${request.job_id} updated` }),
    removeJob: (request: any) => ({ success: true, message: `Job ${request.job_id} removed` }),
    triggerJob: (request: any) => ({ success: true, message: `Job ${request.job_id} triggered` }),
    logEntries: [
      { timestamp: '1795000000', level: 'INFO', message: 'e2e log line A', node_id: 'e2e-node', job_id: '0', sequence: '1', log_type: 'System' },
      { timestamp: '1795000001', level: 'WARN', message: 'e2e log line B', node_id: 'e2e-node', job_id: '0', sequence: '2', log_type: 'Job' },
    ],
  };

  private server: grpc.Server | null = null;
  private adminPort = 0;
  private openStreams: any[] = [];

  /** 启动假引擎，返回它实际绑定的 Admin 端口（CLI 会按 node 端口 +1000 连过来）。 */
  async start(): Promise<number> {
    const adminProto = loadAdminProto();
    const server = new grpc.Server();
    this.server = server;

    server.addService(adminProto.AdminService.service, {
      getStatus: (_call: any, callback: any) => {
        this.record('getStatus', _call.request);
        callback(null, this.state.status);
      },
      getNodes: (_call: any, callback: any) => {
        this.record('getNodes', _call.request);
        callback(null, { nodes: [] });
      },
      getNodeDetails: (call: any, callback: any) => {
        this.record('getNodeDetails', call.request);
        callback(null, {});
      },
      getJobs: (_call: any, callback: any) => {
        this.record('getJobs', _call.request);
        callback(null, { jobs: this.state.jobs });
      },
      getJobHistory: (call: any, callback: any) => {
        this.record('getJobHistory', call.request);
        callback(null, this.state.history);
      },
      getSystemMetrics: (_call: any, callback: any) => {
        this.record('getSystemMetrics', _call.request);
        callback(null, {});
      },
      getStorageInfo: (_call: any, callback: any) => {
        this.record('getStorageInfo', _call.request);
        callback(null, {});
      },
      addJob: (call: any, callback: any) => {
        this.record('addJob', call.request);
        callback(null, this.state.addJob(call.request));
      },
      updateJob: (call: any, callback: any) => {
        this.record('updateJob', call.request);
        callback(null, this.state.updateJob(call.request));
      },
      removeJob: (call: any, callback: any) => {
        this.record('removeJob', call.request);
        callback(null, this.state.removeJob(call.request));
      },
      triggerJob: (call: any, callback: any) => {
        this.record('triggerJob', call.request);
        callback(null, this.state.triggerJob(call.request));
      },
      stopEngine: (call: any, callback: any) => {
        this.record('stopEngine', call.request);
        this.state.onStopEngine?.();
        callback(null, { success: true, message: 'stopping' });
      },
      // 服务端流：先推预置日志，然后保持打开，由客户端在 --seconds 到期后取消。
      streamLogs: (call: any) => {
        this.record('streamLogs', call.request);
        this.openStreams.push(call);
        for (const entry of this.state.logEntries) {
          call.write(entry);
        }
      },
    });

    this.adminPort = await new Promise<number>((resolve, reject) => {
      server.bindAsync('127.0.0.1:0', grpc.ServerCredentials.createInsecure(), (err, port) => {
        if (err) {
          reject(err);
        } else {
          resolve(port);
        }
      });
    });

    return this.adminPort;
  }

  get port(): number {
    return this.adminPort;
  }

  /** 与 CLI 的约定：Admin 端口 = 节点端口 + 1000。 */
  get nodePort(): number {
    return this.adminPort - 1000;
  }

  /** 最近一次某方法的请求（用来断言 CLI 真正发出去的字段）。 */
  lastCall(method: string): any {
    for (let i = this.calls.length - 1; i >= 0; i--) {
      if (this.calls[i].method === method) {
        return this.calls[i].request;
      }
    }
    return undefined;
  }

  /** 某方法被调用的次数。 */
  callCount(method: string): number {
    return this.calls.filter((call) => call.method === method).length;
  }

  async close(): Promise<void> {
    for (const stream of this.openStreams) {
      try {
        stream.end();
      } catch {
        // 流已经被客户端取消
      }
    }
    this.openStreams = [];
    const server = this.server;
    this.server = null;
    if (!server) {
      return;
    }
    await new Promise<void>((resolve) => {
      let settled = false;
      const finish = () => {
        if (!settled) {
          settled = true;
          resolve();
        }
      };
      try {
        server.tryShutdown(finish);
      } catch {
        finish();
      }
      // 还有没结束的调用时 tryShutdown 不会回调，最多等 1 秒就强关
      const timer = setTimeout(() => {
        try {
          server.forceShutdown();
        } catch {
          // 已关闭
        }
        finish();
      }, 1000);
      timer.unref?.();
    });
  }

  private record(method: string, request: any): void {
    this.calls.push({ method, request });
  }
}
