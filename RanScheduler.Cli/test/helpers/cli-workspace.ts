import { spawn, ChildProcess } from 'node:child_process';
import fs from 'node:fs';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { stripAnsi } from './output';

/**
 * E2E 的隔离工作区。
 *
 * CLI 的节点发现（`EngineService.getDiscoveredNodes`）读的是**仓库根**的 `logs/*.pid`；
 * 直接把测试节点写进仓库 logs/ 会和开发机上真正在跑的引擎互相干扰。这里的做法是：
 *   1. 把 `dist/cli.js` + `dist/admin.proto` 复制到系统临时目录；
 *   2. 给子进程设 `RANSCHEDULER_DATA_DIR=<临时目录>/data`；
 *   3. 因为 CLI 不在仓库里，`resolveRepoRoot()` 返回 null，logs/config 全部落到临时目录。
 * 于是每个测试文件都有自己的一套 pid 文件，互不干扰，也不会污染仓库。
 */

const CLI_DIR = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const CLI_ENTRY = path.join(CLI_DIR, 'dist', 'cli.js');
const ADMIN_PROTO = path.join(CLI_DIR, 'dist', 'admin.proto');

export interface RunResult {
  /** 退出码；被超时强杀时为 null */
  code: number | null;
  /** 原始 stdout（已剥 ANSI，可直接断言） */
  stdout: string;
  /** 原始 stderr（已剥 ANSI） */
  stderr: string;
  /** 是否因为超时被强杀（测试里应当视为失败，而不是静默挂住） */
  timedOut: boolean;
  durationMs: number;
}

export interface AddedNode {
  nodeId: string;
  pid: number;
  pidFile: string;
  configRecordFile: string;
  configFile: string;
}

/** addNode 的选项：集群测试要给每个节点不同的 Admin 端口与 mode。 */
export interface AddNodeOptions {
  /** 该节点假引擎的 Admin 端口；节点端口 = adminPort - 1000 */
  adminPort?: number;
  /** 配置里的 mode：0=memory 1=single 2=distributed（CLI 不读它，但夹具与真实集群保持一致） */
  mode?: number;
  /** 配置里的 cluster.node_id；不传则按 fileName 推断，不写该字段 */
  nodeIdInConfig?: string;
  /** 配置里的 cluster.nodes 列表（集群测试用） */
  clusterNodes?: string[];
}

export function isProcessAlive(pid: number): boolean {
  try {
    process.kill(pid, 0);
    return true;
  } catch {
    return false;
  }
}

/** 占位子进程是否还活着（同时看 exitCode，避免 pid 被系统复用的误判）。 */
function isChildAlive(child: ChildProcess | undefined): boolean {
  if (!child || child.pid === undefined || child.exitCode !== null) {
    return false;
  }
  return isProcessAlive(child.pid);
}

/** 找一个当前空闲的本地端口（用于构造"连不上的 Admin 端口"场景）。 */
export function getFreePort(): Promise<number> {
  return new Promise((resolve, reject) => {
    const probe = net.createServer();
    probe.once('error', reject);
    probe.listen(0, '127.0.0.1', () => {
      const address = probe.address();
      const port = typeof address === 'object' && address ? address.port : 0;
      probe.close(() => resolve(port));
    });
  });
}

function delay(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

export class CliWorkspace {
  readonly dir: string;
  readonly dataDir: string;
  readonly cliEntry: string;
  private readonly defaultAdminPort: number;
  /** nodeId -> 占位引擎进程；集群测试需要按节点单独杀（模拟 Leader 失联） */
  private readonly engineProcesses = new Map<string, ChildProcess>();

  /**
   * @param defaultAdminPort 默认假引擎的 Admin 端口；节点配置里的 node_address 端口取它减 1000
   *                          （与引擎约定一致：Admin 端口 = 节点端口 + 1000）
   */
  constructor(defaultAdminPort: number) {
    if (!fs.existsSync(CLI_ENTRY) || !fs.existsSync(ADMIN_PROTO)) {
      throw new Error(
        `找不到 CLI 构建产物 ${CLI_ENTRY}：先运行 \`npm run build\`（E2E 跑的是 dist 里的真实产物）`
      );
    }

    this.defaultAdminPort = defaultAdminPort;
    this.dir = fs.mkdtempSync(path.join(os.tmpdir(), 'rs-cli-e2e-'));
    this.dataDir = path.join(this.dir, 'data');
    fs.mkdirSync(path.join(this.dataDir, 'logs'), { recursive: true });
    fs.mkdirSync(path.join(this.dataDir, 'config'), { recursive: true });

    this.cliEntry = path.join(this.dir, 'cli.js');
    fs.copyFileSync(CLI_ENTRY, this.cliEntry);
    fs.copyFileSync(ADMIN_PROTO, path.join(this.dir, 'admin.proto'));
  }

  get logDir(): string {
    return path.join(this.dataDir, 'logs');
  }

  pidFile(nodeId: string): string {
    return path.join(this.logDir, `${nodeId}.pid`);
  }

  configRecordFile(nodeId: string): string {
    return path.join(this.logDir, `${nodeId}.config`);
  }

  /**
   * 造一个"正在运行的节点"：
   *   - 起一个占位子进程（真实进程，`process.kill(pid, 0)` 能探到）；
   *   - 写 `<nodeId>.pid`，CLI 据此发现节点；
   *   - 写 `<nodeId>.config`，记下启动时的配置绝对路径；
   *   - 配置里只放 cluster.node_address，CLI 从中解析节点端口并 +1000 得到 Admin 端口。
   */
  addNode(nodeId: string, options: AddNodeOptions = {}): AddedNode {
    const adminPort = options.adminPort ?? this.defaultAdminPort;
    const nodePort = adminPort - 1000;
    const configFile = path.join(this.dataDir, 'config', `${nodeId}.yaml`);

    const mode = options.mode ?? 0;
    const nodeIdLine = options.nodeIdInConfig ? `  node_id: ${options.nodeIdInConfig}\n` : '';
    const nodesLine = options.clusterNodes && options.clusterNodes.length > 0
      ? `  nodes:\n${options.clusterNodes.map((node) => `    - ${node}\n`).join('')}`
      : '';
    fs.writeFileSync(
      configFile,
      `mode: ${mode}\ncluster:\n${nodeIdLine}  node_address: localhost:${nodePort}\n${nodesLine}`,
      'utf8'
    );

    const child = spawn(process.execPath, ['-e', 'setInterval(() => {}, 1000)'], {
      stdio: 'ignore',
      windowsHide: true,
    });
    if (!child.pid) {
      throw new Error(`无法为节点 ${nodeId} 启动占位引擎进程`);
    }
    this.engineProcesses.set(nodeId, child);

    const pidFile = this.pidFile(nodeId);
    const configRecordFile = this.configRecordFile(nodeId);
    fs.writeFileSync(pidFile, String(child.pid), 'utf8');
    fs.writeFileSync(configRecordFile, configFile, 'utf8');

    return { nodeId, pid: child.pid, pidFile, configRecordFile, configFile };
  }

  /** 删掉节点的 pid/config 记录（模拟"节点已经不在了"），不杀占位进程。 */
  removeNode(nodeId: string): void {
    for (const file of [this.pidFile(nodeId), this.configRecordFile(nodeId)]) {
      try {
        fs.unlinkSync(file);
      } catch {
        // 已经不存在
      }
    }
  }

  readPid(nodeId: string): number | null {
    try {
      const raw = fs.readFileSync(this.pidFile(nodeId), 'utf8').trim();
      const pid = Number.parseInt(raw, 10);
      return Number.isFinite(pid) ? pid : null;
    } catch {
      return null;
    }
  }

  /**
   * 假引擎收到 StopEngine 时调用：让所有占位引擎进程退出。
   * 真实引擎收到 StopEngine 后也是自己走停机、进程消失，CLI 的 stopNode 才能等到退出。
   */
  killEngineProcesses(): void {
    for (const child of this.engineProcesses.values()) {
      try {
        child.kill();
      } catch {
        // 已经退出
      }
    }
  }

  /** 只杀某个节点的占位引擎进程（模拟 Leader 进程崩溃；pid 文件先留着，由 CLI 判定为陈旧记录）。 */
  killNode(nodeId: string): void {
    const child = this.engineProcesses.get(nodeId);
    if (!child) {
      return;
    }
    try {
      child.kill();
    } catch {
      // 已经退出
    }
  }

  /** 等到所有占位引擎进程都退出；返回是否全部退出。 */
  async waitForEngineExit(timeoutMs = 5000): Promise<boolean> {
    return this.waitFor(
      () => ![...this.engineProcesses.values()].some((child) => isChildAlive(child)),
      timeoutMs
    );
  }

  /** 等到某个节点的占位引擎进程退出；返回是否退出。 */
  async waitForNodeExit(nodeId: string, timeoutMs = 5000): Promise<boolean> {
    return this.waitFor(() => !isChildAlive(this.engineProcesses.get(nodeId)), timeoutMs);
  }

  private async waitFor(predicate: () => boolean, timeoutMs: number): Promise<boolean> {
    const deadline = Date.now() + timeoutMs;
    while (Date.now() < deadline) {
      if (predicate()) {
        return true;
      }
      await delay(100);
    }
    return predicate();
  }

  /** 以子进程方式跑一条 `rs <args...>`，收集输出与退出码。 */
  run(args: string[], options: { timeoutMs?: number } = {}): Promise<RunResult> {
    const timeoutMs = options.timeoutMs ?? 30000;
    const startedAt = Date.now();

    return new Promise<RunResult>((resolve) => {
      const child = spawn(process.execPath, [this.cliEntry, ...args], {
        cwd: this.dir,
        env: {
          ...process.env,
          RANSCHEDULER_DATA_DIR: this.dataDir,
          // 关闭颜色，输出更好读；断言前仍会统一剥 ANSI
          NO_COLOR: '1',
        },
        stdio: ['ignore', 'pipe', 'pipe'],
        windowsHide: true,
      });

      let stdout = '';
      let stderr = '';
      let timedOut = false;

      child.stdout?.on('data', (chunk: Buffer | string) => {
        stdout += chunk.toString();
      });
      child.stderr?.on('data', (chunk: Buffer | string) => {
        stderr += chunk.toString();
      });

      const timer = setTimeout(() => {
        timedOut = true;
        try {
          child.kill();
        } catch {
          // 已经退出
        }
      }, timeoutMs);

      child.on('close', (code) => {
        clearTimeout(timer);
        resolve({
          code,
          stdout: stripAnsi(stdout),
          stderr: stripAnsi(stderr),
          timedOut,
          durationMs: Date.now() - startedAt,
        });
      });
    });
  }

  /** 杀掉占位进程并删除临时目录；Windows 上文件句柄可能晚一拍释放，带重试。 */
  async cleanup(): Promise<void> {
    this.killEngineProcesses();
    await this.waitForEngineExit(3000);
    try {
      fs.rmSync(this.dir, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
    } catch {
      // 临时目录删不掉不影响测试判定（系统会自己清理）
    }
  }
}
