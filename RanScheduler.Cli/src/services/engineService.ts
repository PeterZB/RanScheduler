import { spawn, ChildProcess, spawnSync } from 'child_process';
import * as fs from 'fs';
import * as path from 'path';
import { homedir } from 'os';
import { fileURLToPath } from 'url';
import { AdminGrpcClient } from './grpcClient';
import { loadRuntimeEnv } from './runtimeEnv';

loadRuntimeEnv();

function resolveRepoRoot(): string | null {
  // 1. Try import.meta.url (works for both tsx dev and bundled dist)
  try {
    const __file = fileURLToPath(import.meta.url);
    let dir = path.dirname(__file);
    for (let i = 0; i < 5; i++) {
      if (fs.existsSync(path.join(dir, 'RanScheduler.Console'))) {
        return dir;
      }
      const parent = path.dirname(dir);
      if (parent === dir) break;
      dir = parent;
    }
  } catch { /* import.meta.url may not be available in all contexts */ }

  // 2. Try process.cwd() and its parents (for when run from subdirectories)
  let cwdDir = process.cwd();
  for (let i = 0; i < 3; i++) {
    if (fs.existsSync(path.join(cwdDir, 'RanScheduler.Console'))) {
      return cwdDir;
    }
    const parent = path.dirname(cwdDir);
    if (parent === cwdDir) break;
    cwdDir = parent;
  }

  // 3. 没找到仓库：打包后的 exe 允许脱离仓库运行（引擎从内嵌副本解压）
  return null;
}

/** 打包后的单文件 exe（pkg）里 process.pkg 存在。 */
export const IS_PACKAGED = Boolean((process as any).pkg);

const REPO = resolveRepoRoot();

/** 无仓库时的数据目录：配置、日志、解压出来的引擎都放这里。 */
const DATA_ROOT = process.env.RANSCHEDULER_DATA_DIR?.trim()
  || path.join(homedir(), '.ranscheduler');

const ENGINE_CACHE_VERSION = '0.2.2';
const ENGINE_EXECUTABLE_NAME = process.platform === 'win32' ? 'RanScheduler.Test.exe' : 'RanScheduler.Test';

/**
 * 诊断开关：RANSCHEDULER_TIMING=1 时把启动各阶段耗时打到 stderr。
 * 排查"rs start 慢"时不用再猜是构建、spawn 还是等 gRPC。
 */
const TIMING_ENABLED = process.env.RANSCHEDULER_TIMING === '1';
const TIMING_START = Date.now();
function timing(label: string): void {
  if (TIMING_ENABLED) {
    console.error('[timing] ' + label + ' +' + (Date.now() - TIMING_START) + 'ms');
  }
}

const REPO_ROOT = REPO;
const LOG_DIR = path.resolve(REPO_ROOT ?? DATA_ROOT, 'logs');
const PROJECT_ROOT = REPO_ROOT ?? DATA_ROOT;
const CONFIG_DIR = path.resolve(REPO_ROOT ?? DATA_ROOT, 'config');

const DEFAULT_MEMORY_CONFIG = `mode: 0
cluster:
  node_address: localhost:5001
job:
  max_concurrency: 100
  time_out: 300
  dead_lock_detection: 600
  retry:
    retries: 3
    delay: 10
    exponential_backoff: false
`;

/**
 * 引擎的宿主项目：临时测试宿主（不是给用户的操作入口），CLI 借它启动引擎进程。
 */
const HOST_PROJECT = REPO_ROOT ? path.join(REPO_ROOT, 'RanScheduler.Console') : '';

/**
 * 默认启动哪个目标框架的宿主。
 *
 * 宿主是 net8.0;net9.0;net10.0 三目标的，`dotnet run` 不带 --framework 时会因为歧义直接报错，
 * 所以必须选一个。可通过 RANSCHEDULER_ENGINE_FRAMEWORK 覆盖（装了别的 SDK 的机器上要用它）。
 */
function engineFramework(): string {
  return process.env.RANSCHEDULER_ENGINE_FRAMEWORK?.trim() || 'net8.0';
}

/**
 * 宿主编译产物（RanScheduler.Test.dll）。
 *
 * 用 `dotnet <dll>` 直接启动，而不是 `dotnet run`：后者会再拉起一个
 * RanScheduler.Test.exe 孙进程，那个进程在自己的控制台里启动，windowsHide 管不到，
 * 桌面上会凭空多出一个 cmd 窗口；而且 pid 文件记下的是 dotnet run 的 pid，不是引擎本身的。
 */
function hostDllPath(): string {
  return path.join(PROJECT_ROOT, 'RanScheduler.Console', 'bin', 'Debug', engineFramework(), 'RanScheduler.Test.dll');
}

/**
 * 把用户给的 --config 解析成绝对路径。
 *
 * 支持三种写法：绝对路径、相对仓库根（如 config/node1.yaml）、以及 config/ 目录下的裸文件名
 * （如 node1.yaml）。以前是把参数直接拼进 config/ 目录，传绝对路径会拼出一个不存在的路径，
 * 而传 config/node1.yaml 会变成 config/config/node1.yaml。
 */
export function resolveConfigPath(configFile: string): string {
  if (!configFile) {
    throw new Error('Config file is required (for example: node1.yaml or config/node1.yaml)');
  }

  if (path.isAbsolute(configFile)) {
    if (!fs.existsSync(configFile)) {
      throw new Error(`Config file not found: ${configFile}`);
    }
    return configFile;
  }

  const candidates = [path.resolve(CONFIG_DIR, configFile)];
  if (REPO_ROOT) {
    candidates.push(path.resolve(REPO_ROOT, configFile));
  }
  candidates.push(path.resolve(process.cwd(), configFile));

  for (const candidate of candidates) {
    if (fs.existsSync(candidate)) {
      return candidate;
    }
  }

  // 打包版默认配置：无仓库时 rs start 不带参数也能直接跑（内存模式，零依赖）
  if (/^memory\.ya?ml$/i.test(path.basename(configFile))) {
    const target = path.resolve(CONFIG_DIR, 'memory.yaml');
    fs.mkdirSync(CONFIG_DIR, { recursive: true });
    fs.writeFileSync(target, DEFAULT_MEMORY_CONFIG, 'utf8');
    return target;
  }

  throw new Error(
    `Config file not found: tried ${candidates.join(' and ')}`
  );
}

/**
 * 取出内嵌的自包含引擎：pkg 快照里读不到时无法直接执行，所以复制到数据目录再用。
 * 首次运行会复制约 130 MB，之后按版本缓存复用。
 */
function ensureEngineBinary(): string {
  const cacheDir = path.join(DATA_ROOT, 'engine', ENGINE_CACHE_VERSION);
  const target = path.join(cacheDir, ENGINE_EXECUTABLE_NAME);
  if (fs.existsSync(target)) {
    ensureExecutable(target);
    return target;
  }

  const here = path.dirname(fileURLToPath(import.meta.url));
  const candidates = [
    path.join(here, '..', 'artifacts', 'engine', ENGINE_EXECUTABLE_NAME),
    path.join(here, 'artifacts', 'engine', ENGINE_EXECUTABLE_NAME),
    path.join(path.dirname(process.execPath), 'artifacts', 'engine', ENGINE_EXECUTABLE_NAME),
  ];

  fs.mkdirSync(cacheDir, { recursive: true });

  const source = candidates.find((candidate) => fs.existsSync(candidate));
  if (source) {
    fs.copyFileSync(source, target);
    ensureExecutable(target);
    return target;
  }

  // pkg 不打包二进制资源时，构建脚本会把引擎追加在 rs.exe 末尾：自己从自身文件解出来
  if (extractAppendedEngine(target)) {
    ensureExecutable(target);
    return target;
  }

  throw new Error('Bundled engine not found. Rebuild the CLI with npm run bundle.');
}

function ensureExecutable(filePath: string): void {
  if (process.platform === 'win32') {
    return;
  }
  try {
    fs.chmodSync(filePath, 0o755);
  } catch {
    // 文件系统不支持 chmod 时保持原权限
  }
}

const ENGINE_FOOTER_MAGIC = 'RSENGINE';
const ENGINE_FOOTER_SIZE = 16;

/**
 * 从 rs.exe 末尾解出追加的引擎二进制。
 * 布局：[engine bytes][8 字节 little-endian 长度][8 字节 magic "RSENGINE"]
 */
function extractAppendedEngine(target: string): boolean {
  try {
    const exePath = process.execPath;
    const size = fs.statSync(exePath).size;
    if (size < ENGINE_FOOTER_SIZE) {
      return false;
    }

    const fd = fs.openSync(exePath, 'r');
    try {
      const footer = Buffer.alloc(ENGINE_FOOTER_SIZE);
      fs.readSync(fd, footer, 0, ENGINE_FOOTER_SIZE, size - ENGINE_FOOTER_SIZE);

      const magic = footer.subarray(8, 16).toString('latin1');
      if (magic !== ENGINE_FOOTER_MAGIC) {
        return false;
      }

      const length = Number(footer.readBigUInt64LE(0));
      if (!Number.isFinite(length) || length <= 0 || length > size - ENGINE_FOOTER_SIZE) {
        return false;
      }

      const start = size - ENGINE_FOOTER_SIZE - length;
      const out = fs.openSync(target, 'w');
      try {
        const chunk = Buffer.alloc(4 * 1024 * 1024);
        let position = start;
        let remaining = length;
        while (remaining > 0) {
          const toRead = Math.min(chunk.length, remaining);
          const read = fs.readSync(fd, chunk, 0, toRead, position);
          if (read <= 0) {
            throw new Error('Unexpected end of embedded engine payload');
          }
          fs.writeSync(out, chunk, 0, read);
          position += read;
          remaining -= read;
        }
      } finally {
        fs.closeSync(out);
      }

      return true;
    } finally {
      fs.closeSync(fd);
    }
  } catch {
    return false;
  }
}

/**
 * 从配置文件解析节点名：优先 `cluster.node_id`，其次配置文件名（去掉 .yaml/.yml）。
 *
 * 节点名同时用于 pid/config 记录文件名、日志名与 CLI 的 `--node` 匹配，因此必须与引擎
 * 自报的 node_id 一致；用文件名代替会在 `rs start --config cluster.yaml` 这类场景里
 * 让节点显示成 "cluster"、并且 `--node node-01` 找不到它。
 */
export function resolveNodeIdFromConfig(configFile: string): string {
  const fallback = path.basename(configFile).replace(/\.ya?ml$/i, '');

  try {
    const content = fs.readFileSync(configFile, 'utf8');
    // 只认真正的 node_id 行（含可选的引号与行尾注释），注释掉的行不会命中
    const match = content.match(/^\s*node_id:\s*["']?([A-Za-z0-9_-]+)["']?\s*(?:#.*)?$/m);
    if (match) {
      return match[1];
    }
  } catch {
    // 配置读不到就按文件名兜底
  }

  return fallback;
}

export interface RunningNode {
  nodeId: string;
  configFile: string;
  port: number;
  adminPort: number;
  pid: number;
  logFile: string;
  errFile: string;
  process: ChildProcess;
}

/** startNode 的阶段回调：UI 据此更新进度（build 是异步的，不再卡住界面）。 */
export type StartPhase = 'building' | 'spawning' | 'waiting';

export interface DiscoveredNode {
  nodeId: string;
  pid: number;
  adminPort: number;
  /** 启动该节点时用的配置文件绝对路径（来自 <nodeId>.config 记录）。 */
  configFile?: string;
}

export class EngineService {
  private static nodes: Map<string, RunningNode> = new Map();

  /**
   * 源码里的最新修改时间（跳过 bin/obj/node_modules）。
   *
   * 用来判断"上次成功构建之后有没有人改过引擎代码"。
   */
  private static newestSourceMtime(): number {
    if (!REPO_ROOT) {
      return 0;
    }

    const skipDirs = new Set(['bin', 'obj', 'node_modules', '.git']);
    const stack: string[] = [];
    for (const name of ['RanScheduler.Core', 'RanScheduler.Console', 'RanScheduler.IJob', 'RanScheduler.SerilogProvider']) {
      stack.push(path.join(REPO_ROOT, name));
    }

    let newest = 0;
    try {
      newest = fs.statSync(path.join(REPO_ROOT, 'Directory.Build.props')).mtimeMs;
    } catch {
      // 没有这个文件就只比源码
    }

    while (stack.length > 0) {
      const dir = stack.pop() as string;
      let entries: fs.Dirent[];
      try {
        entries = fs.readdirSync(dir, { withFileTypes: true });
      } catch {
        continue;
      }

      for (const entry of entries) {
        const full = path.join(dir, entry.name);
        if (entry.isDirectory()) {
          if (!skipDirs.has(entry.name)) {
            stack.push(full);
          }
          continue;
        }
        if (!/\.(cs|csproj|props)$/i.test(entry.name)) {
          continue;
        }
        try {
          newest = Math.max(newest, fs.statSync(full).mtimeMs);
        } catch {
          // 文件刚被删/占用，忽略
        }
      }
    }

    return newest;
  }

  /** 上次成功构建时记录的"源码最新修改时间"。 */
  private static buildStampPath(): string {
    return path.join(LOG_DIR, '.build-stamp-' + engineFramework() + '.json');
  }

  /**
   * 宿主编译产物是否落后于源码。
   *
   * 只看 DLL 的 mtime 不行：Console 的 DLL 可能很久没变（只有 Core 改了），DLL 却比 Core 源旧，
   * 于是每次 start 都白跑一遍 `dotnet build`（即使全部已编译也要 3–4 秒）。
   * 改为记录"上次构建成功时的源码时间戳"，之后只比源码。
   */
  private static hostNeedsBuild(): boolean {
    if (!fs.existsSync(hostDllPath())) {
      return true;
    }

    const sources = this.newestSourceMtime();
    try {
      const stamp = JSON.parse(fs.readFileSync(this.buildStampPath(), 'utf8')) as { newestSource?: number };
      if (typeof stamp.newestSource === 'number' && sources <= stamp.newestSource + 1000) {
        return false;
      }
    } catch {
      // 没有 stamp：当成需要构建
    }

    return true;
  }

  private static async buildHostIfNeeded(): Promise<void> {
    if (!this.hostNeedsBuild()) {
      timing('host up to date (stamp), skip dotnet build');
      return;
    }

    const sources = this.newestSourceMtime();
    timing('dotnet build start');
    await this.buildHostAsync();
    try {
      fs.mkdirSync(LOG_DIR, { recursive: true });
      fs.writeFileSync(
        this.buildStampPath(),
        JSON.stringify({ newestSource: sources, builtAt: new Date().toISOString() })
      );
    } catch {
      // 写不了 stamp 只是下次多构建一次，不影响启动
    }
    timing('dotnet build done');
  }

  private static buildHostAsync(): Promise<void> {
    return new Promise((resolve, reject) => {
      const child = spawn(
        'dotnet',
        ['build', HOST_PROJECT, '--framework', engineFramework(), '-c', 'Debug', '--nologo', '-v', 'q'],
        { cwd: PROJECT_ROOT, windowsHide: true, stdio: 'ignore' }
      );

      child.once('error', reject);
      child.once('exit', (code, signal) => {
        if (code === 0) {
          resolve();
        } else {
          reject(new Error(`Failed to build engine host (dotnet build exited with ${code ?? 'signal ' + signal})`));
        }
      });
    });
  }

  static getLogDir(): string {
    if (!fs.existsSync(LOG_DIR)) {
      fs.mkdirSync(LOG_DIR, { recursive: true });
    }
    return LOG_DIR;
  }

  static async startNode(
    configFile: string,
    onProgress?: (phase: StartPhase) => void
  ): Promise<RunningNode> {
    const resolvedConfig = resolveConfigPath(configFile);
    const nodeId = this.extractNodeId(resolvedConfig);
    const port = this.extractPort(resolvedConfig);
    const adminPort = port + 1000;
    const logDir = this.getLogDir();
    const logFile = path.join(logDir, `${nodeId}.log`);
    const errFile = path.join(logDir, `${nodeId}.err`);
    const pidFile = path.join(logDir, `${nodeId}.pid`);
    const configRecordFile = path.join(logDir, `${nodeId}.config`);

    // Check if already running
    if (fs.existsSync(pidFile)) {
      try {
        const existingPid = parseInt(fs.readFileSync(pidFile, 'utf8').trim(), 10);
        process.kill(existingPid, 0);
        // Process is still alive — prevent duplicate start
        const existingNode: RunningNode = {
          nodeId,
          configFile: resolvedConfig,
          port,
          adminPort,
          pid: existingPid,
          logFile,
          errFile,
          process: null as any,
        };
        return Promise.resolve(existingNode);
      } catch {
        // Stale PID file — clean up
        try { fs.unlinkSync(pidFile); } catch {}
      }
    }

    // 引擎的输出直接落到文件描述符，而不是走父子进程之间的管道。
    //
    // 用管道有一处致命后果：CLI 自己退出时（rs start 打完结果就退），管道句柄被关掉，
    // 子进程随后写 stdout 会 EPIPE/被终止——现象是"引擎启动成功，几秒后自己没了"，
    // 查日志只能看到它正常启动过、没有任何退出原因。落文件既没有这个问题，也省掉了搬运数据。
    const outFd = fs.openSync(logFile, 'a');
    const errFd = fs.openSync(errFile, 'a');

    // cwd 取仓库根：引擎的配置里有 ./logs、./dll-store 这类相对路径，它们按进程工作目录解析，
    // 而 spawn 默认继承 CLI 的工作目录——从别处执行 rs 会让日志与 DLL 存储落到意料之外的位置。
    // 有仓库：构建宿主后用 dotnet <dll> 直启；打包版：用内嵌的自包含引擎 exe，不需要 .NET / 仓库。
    // 构建用异步 spawn（不是 spawnSync）：同步等待会卡住 Ink 的事件循环，界面看起来像死机。
    let command: string;
    let args: string[];

    onProgress?.('building');

    if (REPO_ROOT) {
      await this.buildHostIfNeeded();
      const hostDll = hostDllPath();
      if (!fs.existsSync(hostDll)) {
        throw new Error(`Engine host not found after build: ${hostDll}`);
      }
      command = 'dotnet';
      args = [hostDll, '--config', resolvedConfig];
    } else {
      const engineExe = ensureEngineBinary();
      command = engineExe;
      args = ['--config', resolvedConfig];
    }

    timing('spawn engine');
    onProgress?.('spawning');
    onProgress?.('waiting');
    const proc = spawn(command, args, {
      cwd: PROJECT_ROOT,
      windowsHide: true,
      // detached 是必须的：不分离时子进程留在 CLI 的进程组里，CLI 一退出引擎跟着没了——
      // 现象是"rs start 报告启动成功，紧接着 pid 文件就消失、任何命令都说没有节点在跑"。
      detached: true,
      stdio: ['ignore', outFd, errFd]
    });

    // 引擎要活得比 CLI 久：unref 之后 rs start 才能退出，而引擎继续跑
    proc.unref();
    fs.closeSync(outFd);
    fs.closeSync(errFd);

    return new Promise((resolve, reject) => {
      const timeout = setTimeout(() => {
        cleanup();
        const stdoutTail = this.readTail(logFile, 30);
        const stderrTail = this.readTail(errFile, 10);
        const tail = stdoutTail || stderrTail || '(no output captured)';
        reject(new Error(
          `Timeout starting ${nodeId} after 120s\n` +
          `--- Captured output ---\n${tail}\n` +
          `Stdout: ${logFile}\n` +
          `Stderr: ${errFile}`
        ));
      }, 120000);

      function cleanup() {
        clearTimeout(timeout);
      }

      // Wait 2 seconds for engine to initialize, then poll gRPC admin port
      const startGrpcCheck = () => {
        const client = new AdminGrpcClient({ host: 'localhost', port: adminPort });
        let attempts = 0;
        // 首轮 200ms、之后每 200ms 一次：引擎热启动时 admin 端口通常 <100ms 就绪，
        // 原来 2s 初始 + 1s 轮询等于每次 start 白等 2–3 秒
        const maxAttempts = 600; // ~120s 上限

        const tryConnect = () => {
          attempts++;
          client.getStatus()
            .then((status) => {
              client.close();
              cleanup();
              const node: RunningNode = {
                nodeId,
                configFile: resolvedConfig,
                port,
                adminPort,
                pid: proc.pid!,
                logFile,
                errFile,
                process: proc
              };
              fs.writeFileSync(pidFile, proc.pid!.toString());
              // 记下启动时用的真实配置路径：rs restart 与端口反查都用它，
              // 不再拿 <nodeId>.yaml 去猜（配置文件不叫这个名字、不在 config/ 下时猜不到）
              fs.writeFileSync(configRecordFile, resolvedConfig);
              this.nodes.set(nodeId, node);
              timing('admin gRPC ready');
              resolve(node);
            })
            .catch((err: any) => {
              if (attempts >= maxAttempts) {
                client.close();
                return;
              }
              setTimeout(tryConnect, 200);
            });
        };

        tryConnect();
      };

      proc.once('error', (err) => {
        cleanup();
        reject(err);
      });

      proc.once('exit', (code) => {
        if (code !== 0 && code !== null) {
          cleanup();
          const stdoutTail = this.readTail(logFile, 30);
          const stderrTail = this.readTail(errFile, 10);
          const tail = stdoutTail || stderrTail || '(no output captured)';
          const hint = code === 1
            ? 'Engine exited with code 1 — likely configuration error (check output below)'
            : `Engine crashed (exit code ${code})`;
          reject(new Error(
            `${hint}\n` +
            `--- Captured output ---\n${tail}\n` +
            `Stdout: ${logFile}\n` +
            `Stderr: ${errFile}`
          ));
        }
      });

      // 首轮只等 200ms：引擎未就绪时下面的轮询会补上
      setTimeout(startGrpcCheck, 200);
    });
  }

  /**
   * 前台启动：引擎与当前终端共用 stdio，日志直接刷在终端里，Ctrl+C 结束。
   *
   * 与 startNode 的区别只有两处：不 detach、不重定向输出（所以没有 logs/<node>.log）。
   * pid/config 记录照写，另一个终端仍然可以 rs status / rs logs / rs stop。
   */
  static async startNodeForeground(
    configFile: string,
    onProgress?: (phase: StartPhase) => void
  ): Promise<{ node: RunningNode; exit: Promise<number>; close: () => void }> {
    const resolvedConfig = resolveConfigPath(configFile);
    const nodeId = this.extractNodeId(resolvedConfig);
    const port = this.extractPort(resolvedConfig);
    const adminPort = port + 1000;
    const logDir = this.getLogDir();
    const pidFile = path.join(logDir, `${nodeId}.pid`);
    const configRecordFile = path.join(logDir, `${nodeId}.config`);

    if (fs.existsSync(pidFile)) {
      const existing = parseInt(fs.readFileSync(pidFile, 'utf8').trim(), 10);
      let alive = false;
      try {
        process.kill(existing, 0);
        alive = true;
      } catch (err: any) {
        // EPERM：进程在，只是没有权限发信号（Windows 上常见）
        if (err?.code === 'EPERM') alive = true;
      }
      if (alive) {
        throw new Error(
          `Node '${nodeId}' is already running (PID ${existing}). Stop it first: rs stop --node ${nodeId}`
        );
      }
      try { fs.unlinkSync(pidFile); } catch {}
    }

    onProgress?.('building');
    let command: string;
    let args: string[];

    if (REPO_ROOT) {
      await this.buildHostIfNeeded();
      const hostDll = hostDllPath();
      if (!fs.existsSync(hostDll)) {
        throw new Error(`Engine host not found after build: ${hostDll}`);
      }
      command = 'dotnet';
      args = [hostDll, '--config', resolvedConfig];
    } else {
      command = ensureEngineBinary();
      args = ['--config', resolvedConfig];
    }

    onProgress?.('spawning');
    // stdio: inherit —— 引擎的日志与颜色直接留在终端里，不经过 CLI 转发
    const proc = spawn(command, args, {
      cwd: PROJECT_ROOT,
      stdio: 'inherit',
      windowsHide: false
    });
    if (!proc.pid) {
      throw new Error('Failed to spawn engine process');
    }

    fs.writeFileSync(pidFile, String(proc.pid));
    fs.writeFileSync(configRecordFile, resolvedConfig);

    const node: RunningNode = {
      nodeId,
      configFile: resolvedConfig,
      port,
      adminPort,
      pid: proc.pid,
      logFile: '',
      errFile: '',
      process: proc
    };
    this.nodes.set(nodeId, node);

    const exit = new Promise<number>((resolve, reject) => {
      proc.once('error', reject);
      proc.once('exit', (code) => resolve(code ?? 0));
    });

    const close = () => this.forgetNode(nodeId);
    return { node, exit, close };
  }

  /** 清掉节点的 pid/config 记录（前台退出、异常退出后调用）。 */
  static forgetNode(nodeId: string): void {
    const logDir = this.getLogDir();
    try { fs.unlinkSync(path.join(logDir, `${nodeId}.pid`)); } catch {}
    try { fs.unlinkSync(path.join(logDir, `${nodeId}.config`)); } catch {}
    this.nodes.delete(nodeId);
  }

  static getDiscoveredNodes(): DiscoveredNode[] {
    const logDir = this.getLogDir();
    if (!fs.existsSync(logDir)) return [];

    const nodes: DiscoveredNode[] = [];
    const files = fs.readdirSync(logDir).filter((f) => f.endsWith('.pid'));

    for (const file of files) {
      const pidFile = path.join(logDir, file);
      const nodeId = file.replace('.pid', '');
      const pidStr = fs.readFileSync(pidFile, 'utf8').trim();
      const pid = parseInt(pidStr);

      if (isNaN(pid)) {
        try { fs.unlinkSync(pidFile); } catch {}
        continue;
      }

      try {
        process.kill(pid, 0);
        const configFile = this.readNodeConfigRecord(nodeId);
        const adminPort = this.extractPortFromNodeId(nodeId, configFile) + 1000;
        nodes.push({ nodeId, pid, adminPort, configFile });
      } catch {
        try { fs.unlinkSync(pidFile); } catch {}
      }
    }

    return nodes;
  }

  /**
   * 停止一个节点。
   *
   * 顺序：先请引擎自己停（Admin gRPC 的 StopEngine，引擎会走 StopAsync 并把进程收掉），
   * 等不到就杀进程树。
   *
   * 杀的是**进程树**而不是那个 pid：即便现在是 `dotnet <dll>` 直启，taskkill /T 也能兜住
   * 引擎自己派生的子进程，避免留下占着 Admin 端口的孤儿。
   */
  static async stopNode(nodeId: string, force: boolean = false, adminPort?: number): Promise<void> {
    const pidFile = path.join(this.getLogDir(), `${nodeId}.pid`);
    const configRecordFile = path.join(this.getLogDir(), `${nodeId}.config`);
    let pid: number | undefined;

    if (fs.existsSync(pidFile)) {
      const pidStr = fs.readFileSync(pidFile, 'utf8').trim();
      pid = parseInt(pidStr);
    }

    // Try gRPC graceful stop first
    if (adminPort) {
      try {
        const client = new AdminGrpcClient({ host: 'localhost', port: adminPort });
        await client.stopEngine(force);
        client.close();

        const exited = await this.waitForExit(pid, 15000);
        if (exited) {
          try { fs.unlinkSync(pidFile); } catch {}
          try { fs.unlinkSync(configRecordFile); } catch {}
          this.nodes.delete(nodeId);
          return;
        }
      } catch {
        // gRPC failed (engine already gone, or port not reachable), fall through to killing the tree
      }
    }

    // Fall back to killing the process tree
    if (!pid) {
      const inMemoryNode = this.nodes.get(nodeId);
      if (inMemoryNode) {
        pid = inMemoryNode.pid;
      }
    }

    if (pid) {
      this.killProcessTree(pid, force);
      let exited = await this.waitForExit(pid, 5000);
      if (!exited) {
        this.killProcessTree(pid, true);
        await this.waitForExit(pid, 2000);
      }
    }

    try { fs.unlinkSync(pidFile); } catch {}
    try { fs.unlinkSync(configRecordFile); } catch {}
    this.nodes.delete(nodeId);
  }

  /**
   * 结束一个进程及其子进程。
   *
   * Windows 用 taskkill /T（只 kill 父进程会留下子进程）；Linux/macOS 优先给
   * 进程组发信号（后台启动时 detached 会建立新进程组），失败再退回直接杀 pid。
   * 先 SIGTERM，超时后由调用方再 SIGKILL。
   */
  private static killProcessTree(pid: number, force: boolean = false): void {
    if (process.platform === 'win32') {
      spawnSync('taskkill', ['/PID', String(pid), '/T', '/F'], { stdio: 'ignore' });
      return;
    }

    const signal = force ? 'SIGKILL' : 'SIGTERM';
    try {
      process.kill(-pid, signal);
      return;
    } catch {
      // 进程不是组 leader（例如前台模式）时，退回按 pid 结束。
    }

    try {
      process.kill(pid, signal);
    } catch {
      // Already gone
    }
  }

  /**
   * 等进程退出。
   *
   * @param pid 进程 id；未提供时视为已退出
   * @param timeoutMs 最长等待时间
   * @returns 进程确实退出了为 true
   */
  private static async waitForExit(pid: number | undefined, timeoutMs: number): Promise<boolean> {
    if (!pid) return true;

    const deadline = Date.now() + timeoutMs;
    while (Date.now() < deadline) {
      if (!this.isProcessAlive(pid)) {
        return true;
      }
      await new Promise((r) => setTimeout(r, 250));
    }

    return !this.isProcessAlive(pid);
  }

  private static isProcessAlive(pid: number): boolean {
    try {
      process.kill(pid, 0);
      return true;
    } catch {
      return false;
    }
  }

  static async stopAll(force: boolean = false): Promise<void> {
    const nodes = this.getDiscoveredNodes();
    for (const node of nodes) {
      await this.stopNode(node.nodeId, force, node.adminPort);
    }
  }

  static getRunningNodes(): RunningNode[] {
    return Array.from(this.nodes.values());
  }

  static isNodeRunning(nodeId: string): boolean {
    return this.nodes.has(nodeId);
  }

  /**
   * 节点名。
   *
   * 以前直接取配置文件名（`cluster.yaml` → `cluster`），于是 `rs monitor` / `rs status`
   * 把节点显示成文件名，而引擎自报的 `cluster.node_id`（如 node-01）根本不出现；
   * `rs stop --node node-01` 也会因为发现列表里没有这个 id 而失败。
   * 现在优先读配置里的 `cluster.node_id`，没有才退回文件名。
   */
  private static extractNodeId(configFile: string): string {
    return resolveNodeIdFromConfig(configFile);
  }

  /**
   * 节点端口。
   *
   * 先读配置里的 cluster.node_address（引擎就是按它定端口、并据此 +1000 开 Admin 端口的），
   * 读不到再按 nodeN.yaml 的文件名推算——单机与内存模式的样例配置不带 node_address，
   * 引擎自己会退到 5001。
   */
  private static extractPort(configFile: string): number {
    const fromConfig = this.readNodeAddressPort(configFile);
    if (fromConfig) {
      return fromConfig;
    }

    const match = path.basename(configFile).match(/node[-_]?(\d+)/i);
    if (match) {
      return 5000 + parseInt(match[1], 10);
    }
    return 5001;
  }

  private static readNodeAddressPort(configFile: string): number | null {
    try {
      const content = fs.readFileSync(configFile, 'utf8');
      const match = content.match(/node_address:\s*["']?[^:"'\s]+:(\d+)/);
      if (match) {
        const port = parseInt(match[1], 10);
        return Number.isFinite(port) && port > 0 ? port : null;
      }
    } catch {
      // 配置文件读不到就按文件名推算
    }

    return null;
  }

  /** 读 <nodeId>.config：启动时录下的配置文件绝对路径，文件已被删掉则视为没有。 */
  private static readNodeConfigRecord(nodeId: string): string | undefined {
    const record = path.join(this.getLogDir(), `${nodeId}.config`);
    try {
      const value = fs.readFileSync(record, 'utf8').trim();
      return value && fs.existsSync(value) ? value : undefined;
    } catch {
      return undefined;
    }
  }

  private static extractPortFromNodeId(nodeId: string, configFile?: string): number {
    // 发现节点时有录下的配置就先按它读端口；否则先用 id 里的 nodeN，再用该节点的配置文件名反查
    if (configFile) {
      return this.extractPort(configFile);
    }

    const match = nodeId.match(/node[-_]?(\d+)/i);
    if (match) {
      return 5000 + parseInt(match[1], 10);
    }

    for (const candidate of [`${nodeId}.yaml`, `${nodeId}.yml`]) {
      const configPath = path.resolve(CONFIG_DIR, candidate);
      if (fs.existsSync(configPath)) {
        return this.extractPort(configPath);
      }
    }

    return 5001;
  }

  private static findLatestSerilogLog(): string | null {
    const candidates = [
      LOG_DIR,
      path.resolve(PROJECT_ROOT, 'RanScheduler.Console', 'logs'),
    ];

    const allFiles: { path: string; mtime: number }[] = [];

    for (const dir of candidates) {
      try {
        if (!fs.existsSync(dir)) continue;
        const files = fs.readdirSync(dir)
          .filter((f) => f.startsWith('ranscheduler-') && f.endsWith('.log'))
          .map((f) => {
            const p = path.join(dir, f);
            return { path: p, mtime: fs.statSync(p).mtime.getTime() };
          });
        allFiles.push(...files);
      } catch {}
    }

    if (allFiles.length === 0) return null;
    allFiles.sort((a, b) => b.mtime - a.mtime);
    return allFiles[0].path;
  }

  private static readTail(filePath: string, lines: number): string {
    try {
      if (!fs.existsSync(filePath)) return '';
      const content = fs.readFileSync(filePath, 'utf8');
      if (!content) return '';
      return content.split('\n').slice(-lines).join('\n');
    } catch {
      return '';
    }
  }
}
