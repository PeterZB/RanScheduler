# RanScheduler CLI 测试指南

> **范围**: `RanScheduler.Cli/test/` 的自动化测试与 `scripts/` 里的执行入口  
> **相关**: [CLI 使用说明](./cli-usage.md)

CLI 是开源框架的操作入口（`rs` 命令），它的回归分三层：不依赖任何外部服务的**单元测试**、
用**进程内假 Admin gRPC** 跑真实构建产物的 **E2E**、以及需要真引擎的**真机回归**。
本文说明每层测什么、怎么跑、E2E 的隔离机制，以及新增测试时的约定。

---

## 1. 测试分层

| 层级 | 位置 | 断言对象 | 外部依赖 | 入口 |
|---|---|---|---|---|
| 单元测试 | `test/unit/` | 纯函数返回值、抛错、生成的配置文本 | 无（不联网 / 不需要 dotnet / 不需要 MySQL） | `npm run test:unit` |
| mock-gRPC E2E | `test/e2e/` | 真实 `dist/cli.js` 的 stdout 与退出码；假引擎收到的 **gRPC 请求字段** | Node.js >= 22.15 + 构建产物 | `npm run test:e2e` |
| mock 分布式集群 | `test/e2e/cli-cluster.test.ts` | 3 个节点（各自 Admin 端口）下的状态展示、`--node` 路由、多节点 stop、Leader 失联视图 | 无（同上；只多起几个进程内假引擎） | 含在 `npm run test:e2e` |
| 真引擎回归 | `scripts/test-cli-engine.ps1` | `rs` 输出、pid 文件、引擎进程是否清干净 | dotnet + 可跑的配置（`memory.yaml` 免数据库） | `npm run test:real` |
| 真集群回归 | `scripts/start-cluster.ps1`、`scripts/test-cluster-regression.ps1`、`scripts/test-failover.ps1` | 数据库证据（唯一 Leader/任期/fencing/台账）+ `rs` 视图 | MySQL + 3 个引擎进程 | 见 [CLUSTER_TESTING.md](./CLUSTER_TESTING.md) |

分层的理由：

- **单元测试**覆盖"从代码里看得出来的逻辑"（参数解析、时间格式化、配置生成、补全等），
  秒级完成、完全确定，是提交前最常跑的一层；
- **E2E** 覆盖"CLI 与引擎之间的契约"：真实的 gRPC 编解码、真实的节点发现、真实的进程退出码。
  引擎用桩代替，换取不依赖 dotnet / MySQL 的稳定性；其中 `cli-cluster.test.ts` 把桩扩成
  "3 个节点、3 个 Admin 端口"，覆盖分布式场景下 CLI 的多节点视图与路由；
- **真引擎回归**只覆盖 E2E 无法模拟的部分：真正把引擎拉起来（`rs start`）、pid 文件与进程清理、
  重启（`rs restart`）、时钟/日志等真实时序。它慢且依赖环境，不进默认测试；
- **真集群回归**覆盖 E2E 永远无法模拟的部分：选主、任期、fencing、任务台账。
  这类判定的证据在 MySQL 里，不在 CLI 输出里，因此由 `scripts/test-cluster-regression.ps1`
  直接查库；CLI 只负责"把引擎报出来的角色/状态正确展示、把命令路由到正确节点"。

---

## 2. 运行方式

### 2.1 前置条件

| 依赖 | 要求 | 说明 |
|---|---|---|
| Node.js | **>= 22.15** | `node --test` 的 glob 参数从 21 开始支持；单测用内置的 `module.registerHooks`（Node >= 22.15）把 tsup 的 `.proto: text` loader 桥接给 tsx。当前在 Node 24 上验证 |
| npm | 随 Node 安装 | 依赖已锁在 `package.json` / `package-lock.json` |
| 构建产物 | E2E 需要 `RanScheduler.Cli/dist/cli.js` 与 `dist/admin.proto` | `npm run build` 产出；E2E 测的就是这份产物 |
| .NET SDK | 仅真引擎回归需要 | `scripts/test-cli-engine.ps1` 会启动 `RanScheduler.Console` 引擎 |
| PowerShell | Windows PowerShell 5.1 或 PowerShell 7 | 脚本按 5.1 兼容编写，命令用 `powershell -File ...` 即可 |

`npm test` **不会自动构建**：E2E 依赖 `dist/`。首次克隆或改过 `src/` 后先 `npm run build`，
否则 E2E 会明确报"找不到 CLI 构建产物"。

### 2.2 统一入口：`scripts/test-cli.ps1`

日常以及 CI 都推荐走这个脚本，它把"检查环境 → 装依赖（按需）→ 构建 → 跑测试"串起来，
每一步打印耗时与 `PASS`/`FAIL`，任一步失败以非 0 退出：

```powershell
# 完整：构建 + 单元测试 + E2E
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-cli.ps1

# 只跑单元测试（不需要构建，不需要 dotnet）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-cli.ps1 -UnitOnly

# 只跑 E2E（需要 dist，跳过重复构建时加 -SkipBuild）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-cli.ps1 -E2EOnly

# 额外跑真引擎回归（需要 dotnet；-Config 默认 memory.yaml）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-cli.ps1 -RealEngine -Config memory.yaml
```

| 参数 | 作用 |
|---|---|
| `-SkipBuild` | 跳过 `npm run build`；已有 `dist/` 时用。若产物缺失且要跑 E2E，脚本会在预检阶段直接报错 |
| `-UnitOnly` | 只跑 `test/unit/**`（与 `-E2EOnly` 互斥） |
| `-E2EOnly` | 只跑 `test/e2e/**`（与 `-UnitOnly` 互斥） |
| `-RealEngine` | 在测试之后追加 `scripts/test-cli-engine.ps1 -Config <配置>` |
| `-Config` | 真引擎回归用的配置文件名（相对 `config/`）或绝对路径，默认 `memory.yaml` |

脚本自身的行为：

- 校验 `node` / `npm` 存在，Node 版本低于 22.15 时给出明确报错（`node:test` 的 glob 需要 >= 21；
  单测的 `.proto` 文本 loader 需要 `module.registerHooks`，Node >= 22.15）；
- `RanScheduler.Cli/node_modules` 不存在时自动 `npm ci --no-audit --no-fund`；
- 默认先 `npm run build`（tsup），`-SkipBuild` 跳过；
- 按开关跑 `npm test` / `test:unit` / `test:e2e`；
- `Push-Location` / `Pop-Location` + `try/finally`，不改变调用方工作目录；
- 最后汇总每一步的 `PASS`/`FAIL` 与耗时，失败进程退出码非 0。

### 2.3 直接用 npm 脚本

`RanScheduler.Cli/package.json` 里已有固定脚本，测试名不要改：

| 脚本 | 命令 | 用途 |
|---|---|---|
| `npm test` | `node --import tsx --test "test/unit/**/*.test.ts" "test/e2e/**/*.test.ts"` | 单元 + E2E |
| `npm run test:unit` | 只取 `test/unit/**` | 纯逻辑，最快 |
| `npm run test:e2e` | 只取 `test/e2e/**` | 需要先 `npm run build` |
| `npm run test:real` | `powershell ... -File ../scripts/test-cli-engine.ps1` | 真引擎回归 |

```bash
cd RanScheduler.Cli
npm run build      # E2E 必须先构建
npm test           # 单元 + E2E
```

`package.json` 的 `test:real` 调用的是已有的真引擎回归脚本；**不要**在 `package.json` 里新增
测试依赖或改脚本名，测试框架只用 Node 内置的 `node:test` + `node:assert/strict`（tsx 已在
devDependencies 里负责加载 TypeScript）。

---

## 3. 测试文件结构

```
RanScheduler.Cli/
├── test/
│   ├── unit/                        # 纯逻辑单元测试
│   │   ├── command-parser.test.ts   # parseArgv / parseCommand / resolveConfigFile
│   │   ├── time-format.test.ts      # formatLocalDateTime
│   │   ├── tab-completion.test.ts   # getCompletions（命令表与旗标补全）
│   │   ├── paste.test.ts            # sanitizePastedText
│   │   ├── config-service.test.ts   # generateMemory/Single/ClusterConfig
│   │   ├── engine-service.test.ts   # resolveConfigPath
│   │   └── system-metrics.test.ts   # SystemMetrics snake_case 映射 / barChart（monitor 的 System 面板）
│   ├── e2e/                         # mock Admin gRPC 的端到端测试
│   │   ├── cli-commands.test.ts     # 单节点正常路径：status / task / trigger / logs / stop
│   │   ├── cli-errors.test.ts       # 错误路径：无引擎、参数校验、未知节点、多节点守卫、start/logs 退出码、help
│   │   └── cli-cluster.test.ts      # 3 节点分布式：多节点状态/角色、--node 路由、单停/全停、Leader 失联视图
│   └── helpers/
│       ├── mock-admin.ts            # 进程内假 AdminService + 请求录制
│       ├── cli-workspace.ts         # 临时工作区 / 占位引擎进程 / pid+config 夹具 / 子进程跑 CLI
│       └── output.ts                # ANSI 清洗与断言辅助
└── scripts/                         # 与 CLI 一起维护的脚本（build-bundle.ps1 等）
```

测试文件命名统一为 `*.test.ts`，由 `node --test` 的 glob 收集；测试标题用英文 ASCII、注释用中文，
与仓库其它文档/注释的语言约定一致。

---

## 4. 覆盖矩阵

图例：`—` 表示该层不覆盖；括号里是测试所在文件或真机回归脚本的步骤号。

| 命令 / 能力 | 单元测试 | mock-gRPC E2E | 真引擎回归 | 说明 |
|---|---|---|---|---|
| `rs status`（有在跑节点） | — | `cli-commands.test.ts`：Running、角色、`Jobs run/all`、`GetStatus` 被调用 | `test-cli-engine.ps1` [2] | 状态来自 gRPC，不是"pid 文件在就算活着" |
| `rs status`（多节点集群） | — | `cli-cluster.test.ts`：3 个节点全部列出、恰好 1 个 `Leader` + 2 个 `Worker`、3 行 `Running`、每个节点的 `GetStatus` 都被调用 | — | 分布式稳态视图；角色来自各节点 Admin 的 `node_role` |
| `rs task list/add/trigger --node`（多节点路由） | — | `cli-cluster.test.ts`：`--node` 只向目标节点的 Admin 发请求（其余节点调用数不变），返回的是该节点的任务/触发结果 | — | 路由错会"看起来成功但操作了别的节点" |
| `rs stop`（3 节点：守卫 / 单停 / 全停） | — | `cli-cluster.test.ts`：无 `--node`/`--all` 时拒绝且不调用任何 `StopEngine`；`--node` 只停目标节点、其余 pid 保留；`--all` 清掉全部 pid 记录 | `test-cli-engine.ps1` [7] | 真实的跨节点停机 |
| Leader 失联后的视图 | — | `cli-cluster.test.ts`：陈旧 pid 被清理、旧节点不可再 `--node` 定位、新 Leader 的角色正确显示、其余节点仍 `Running` 且命令可用 | `test-cluster-regression.ps1 -Action failover` | 选举/任期本身由 `RanScheduler.Core.Tests`（LeaderResolution/AssignmentRecovery）与真集群回归验证，CLI 只验证呈现与降级 |
| `rs status`（无引擎 / 端口不可达） | — | `cli-errors.test.ts`：无引擎时 `No nodes running`；有 pid 但 Admin 端口没人监听时以 `UNAVAILABLE` 错误行呈现，命令本身仍成功 | — | 一个节点连不上不能拖垮其它节点的展示 |
| `rs start`（失败路径） | `engine-service.test.ts`：`resolveConfigPath` 对不存在/空配置抛错 | `cli-errors.test.ts`：`start --config missing.yaml`（Ink 面板 Start Failed）、`start --foreground` 无配置（退出码 2）、`start --foreground missing.yaml`（退出码 1） | — | 见 §6 已知限制：Ink 一次性面板错误可能仍以 0 退出 |
| `rs start`（成功路径） | — | — | `test-cli-engine.ps1` [1] | E2E 的临时工作区里没有 .NET 宿主/内嵌引擎，无法真正起引擎 |
| `rs stop` | — | `cli-commands.test.ts`：优雅停止、清 pid/config、`StopEngine` 的 `force=false`；`cli-errors.test.ts`：无节点、未知节点 | `test-cli-engine.ps1` [7] | |
| `rs stop --all` / 多节点守卫 | — | `cli-errors.test.ts`：多节点且未带 `--node`/`--all` 时拒绝执行；`--all` 停掉所有节点并清 pid | — | `--force` 未单独覆盖（复用同一条 `stopNode` 路径） |
| `rs restart` | — | `cli-errors.test.ts`：无引擎时 `No running nodes to restart` | `test-cli-engine.ps1` [8] | 重启/新起引擎的成功路径只能在真机回归里测 |
| `rs logs --plain --seconds` | — | `cli-commands.test.ts`：`StreamLogs` 推送日志、`--seconds` 到期退出、非 TTY 不落 raw mode；`cli-errors.test.ts`：无节点/未知节点时退出码 1 | `test-cli-engine.ps1` [5] | 交互式 `rs logs` 视图不自动化 |
| `rs task add`（memory） | `command-parser.test.ts`：带空格的 cron 保持完整 | `cli-commands.test.ts`：`job_type`/`name`/`cron`/`description`/`allowed_nodes`/`max_retry` 等 snake_case 字段；`cli-errors.test.ts`：缺 `--name`/`--cron` 的校验 | `test-cli-engine.ps1` [3] | cron 的空格曾因重新拼字符串被切断 |
| `rs task add`（http / dll） | — | `cli-commands.test.ts`：`http_url`/`http_method`/`http_headers`/`http_body`/`http_auth_*` 与 `assembly_name`/`handler_name`；`cli-errors.test.ts`：缺 `--url`/`--assembly` 与未知认证类型 | — | 含 `basic` 认证枚举映射 |
| `rs task list` | — | `cli-commands.test.ts`：类型/名称/本地时间渲染、`--node` 定向、不出现 `undefined`；`cli-errors.test.ts`：无引擎与未知 `--node` 的提示 | `test-cli-engine.ps1` [4] | 字段名是 snake_case（`keepCase: true`） |
| `rs task rm` | — | `cli-commands.test.ts`：发送 `job_id` 并报告 removed；`cli-errors.test.ts`：缺 `--id` 与无引擎提示 | `test-cli-engine.ps1` [6] | |
| `rs trigger` | — | `cli-commands.test.ts`：`job_id` 是真实 id（不是 0）、`--job` 与 `-j` 等价；`cli-errors.test.ts`：缺 `--job`、未知 `--node` | `test-cli-engine.ps1` [5] | camelCase 漂移会让 job id 静默变成 0 |
| `rs --help` / 未知命令 / help 文本 | `tab-completion.test.ts`：命令表补全包含 `help`/`clear`/`exit` 等 | `cli-errors.test.ts`：未知命令与 `--help` 都落到 HelpText，断言 logo、`Usage: rs <command> [options]` 与 `Commands:` | — | CLI 没有独立的 help 分支，所有未知命令都落到 HelpText |
| `rs task <未知子命令>` | — | `cli-errors.test.ts`：`task bogus` 报 `Unknown task action` | — | 子命令路由的参数校验 |
| `rs monitor` / 交互式 TUI / REPL | 仅纯函数：`parseCommand`、`getCompletions`、`sanitizePastedText` 等 | — | — | 需要真实 TTY 的 raw mode，不自动化（见 §6） |
| 参数解析与引号保护 | `command-parser.test.ts`：`--config=value`、`-c value`、布尔旗标、位置参数、引号不拆词 | `cli-commands.test.ts` 的 `task add` 用真实 argv 传带空格 cron；`cli-errors.test.ts` 覆盖缺参错误 | `test-cli-engine.ps1` 的 `task add` | 这是 CLI 与引擎之间最容易回归的一层 |
| 时间格式化 | `time-format.test.ts`：空值、非法值、ISO/UTC 转本地 | `cli-commands.test.ts` 的 `task list` 断言本地时间、不出现 `+00:00` | — | 避免依赖测试机时区 |
| `rs monitor` → System 面板（`GetSystemMetrics`） | `system-metrics.test.ts`：线上 **snake_case** 字段映射（`cpu_percent`/`memory_mb`/…）、int64 字符串、缺失字段回落 0、百分比夹取、进度条宽度边界 | —（面板需要 TTY，`useInput` 在管道下不可用；数据映射已抽成纯函数覆盖） | — | 线上字段是 snake_case（`keepCase: true`）；曾按 camelCase 读取，整块面板显示 0/undefined |
| 配置生成（向导） | `config-service.test.ts`：memory/single/cluster 的 mode、端口、节点、dll_storage、连接串 | — | — | 纯函数，不读写磁盘 |
| 粘贴内容清洗 | `paste.test.ts`：bracketed paste 标记、控制字符、`\r\n\t` | — | — | |

---

## 5. E2E 隔离机制

E2E 要同时满足两个看似矛盾的要求：**跑真实构建产物**、**不污染开发机**。做法是给每个测试文件
造一个临时"数据目录"，让 CLI 以为自己是脱离仓库的打包版。

### 5.1 临时工作区（`test/helpers/cli-workspace.ts`）

1. 在 `os.tmpdir()` 下建 `rs-cli-e2e-<随机>` 目录；
2. 把 `RanScheduler.Cli/dist/cli.js` 与 `dist/admin.proto` 复制进去，
   并建好 `<tmp>/data/logs`、`<tmp>/data/config`；
3. 以 `<tmp>` 为 `cwd`、设 `RANSCHEDULER_DATA_DIR=<tmp>/data` 启动子进程
   `node <tmp>/cli.js <args...>`（同时设 `NO_COLOR=1`）；
4. 收集 stdout / stderr（测试侧统一剥 ANSI）与退出码；单条命令默认 30 秒超时，
   超时视为失败信号而不是静默挂住。

**为什么这样就能隔离**：`EngineService` 的 `resolveRepoRoot()` 先按 `import.meta.url` 向上找
`RanScheduler.Console`，再按 `process.cwd()` 向上找；`cli.js` 已被复制到系统临时目录，
两条路径都找不到仓库，于是 `REPO_ROOT = null`，CLI 走"无仓库/打包版"分支：
`LOG_DIR = RANSCHEDULER_DATA_DIR/logs`、`CONFIG_DIR = RANSCHEDULER_DATA_DIR/config`。
因此测试节点全部落在临时目录里，既不会和开发机上真在跑的引擎互相干扰，也不会污染仓库 `logs/`。

### 5.2 节点夹具：pid + config + 配置

`CliWorkspace.addNode(nodeId, { adminPort })` 模拟"有一个引擎正在跑"：

- 起一个**真实存活的占位子进程**（`node -e "setInterval(...)"`），让 `process.kill(pid, 0)` 能探测到；
- 写 `<data>/logs/<nodeId>.pid`（进程号），CLI 靠扫描 `logs/*.pid` 发现节点；
- 写 `<data>/logs/<nodeId>.config`（启动时配置文件的**绝对路径**记录）；
- 配置只写最小内容：`mode: 0` + `cluster.node_address: localhost:<nodePort>`，
  其中 `nodePort = adminPort - 1000`。

CLI 的发现链路因此被完整走通：`logs/*.pid` → 进程存活 → 读 `.config` 找到配置 → 从
`cluster.node_address` 解析节点端口 → **Admin 端口 = 节点端口 + 1000** → 连假引擎。
这也顺带回归了"`.config` 记录真实路径"的修复：配置文件可以放在任意临时路径，
不再要求必须叫 `<nodeId>.yaml` 或位于 `config/` 下。

### 5.3 mock Admin gRPC（`test/helpers/mock-admin.ts`)

- 按 `dist/admin.proto`（与 `dist/cli.js` 一起发布的那份契约）加载服务定义，`keepCase: true`；
- 在测试进程内起 `grpc.Server`，绑定 `127.0.0.1:0` 由系统分配空闲端口，
  测试再据此反推 `node_address` 的端口；
- 覆盖 CLI 用到的 Admin 方法：`GetStatus` / `GetJobs` / `AddJob` / `RemoveJob` / `TriggerJob` /
  `StopEngine` / `StreamLogs` 等，返回值可通过 `server.state` 按用例修改；
- **录制每次调用的方法名与请求对象**（`server.calls`），并提供 `lastCall(method)` /
  `callCount(method)` 供断言；
- `StopEngine` 触发 `onStopEngine` 回调，测试里用它杀掉占位进程，模拟真实引擎"收到停止请求后
  自己退出"的时序，从而让 `rs stop` 的等待逻辑也被覆盖；
- `StreamLogs` 是服务端流：先推预置日志条目，然后保持打开，由 CLI 在 `--seconds` 到期后取消。

### 5.4 断言两侧：输出 + 请求

E2E 不只断言 CLI 打印了什么，还断言 CLI **真正发出去的请求**：

- **stdout**：真实 `dist/cli.js` 的输出，先剥 ANSI 再断言（`expectContains` /
  `expectNotContains`，失败时打印完整输出）；One-shot 命令同时断言退出码；
- **请求字段**：从假引擎录制里取，字段名统一是 **snake_case**（`job_id`、`job_type`、
  `http_url`、`assembly_name`、`allowed_nodes`、`max_retry` …）。proto-loader 配置了
  `keepCase: true`，若 CLI 误用 camelCase，字段会被静默忽略（服务端读到默认值），
  这类问题只在请求侧显形；
- **调用次数**：例如 `status` 必须调用过 `GetStatus`、`logs` 必须订阅 `StreamLogs`，
  防止"输出看起来对、其实没走 gRPC"。

### 5.5 ANSI 清洗与生命周期

Ink 会把颜色、光标移动、清行等控制序列直接写进 stdout。`test/helpers/output.ts` 用正则统一剥掉
（`NO_COLOR=1` 只是减少输出噪音，断言前仍会清洗），并封装两个断言辅助输出完整上下文。

每个测试文件在 `before` 里起 mock 与 workspace、`after` 里关闭 server、杀掉占位进程、删除临时目录
（Windows 上文件句柄可能晚释放，删除带重试）；临时目录删不掉不影响判定，系统最终会清理。

---

## 6. 已知限制

1. **Ink 一次性面板的错误不映射退出码**：`rs start` 失败（配置不存在等）会渲染 Start Failed 面板，
   但进程仍以 0 退出。E2E 对这类场景以**输出文本**为准，不能只看退出码；
   只有 `--foreground` 路径有明确的退出码（无配置 2、启动失败 1），`rs logs --plain` 在无节点时退出 1。
   `cli-errors.test.ts` 里用一个 `{ todo }` 用例把这个限制显式钉住，等 CLI 改成非 0 退出时它会提醒更新断言。
2. **交互式 TUI 不自动化**：`rs monitor`、交互式 `rs logs`、`rs start` 向导、REPL 都依赖真实终端
   的 raw mode，CI/管道里无法可靠驱动；只通过其纯函数（parser、补全、粘贴清洗、时间格式化、
   配置生成、SystemMetrics 映射）做单元测试。
3. **`rs start` 成功路径只由真引擎回归覆盖**：E2E 的临时工作区没有 .NET 宿主或内嵌引擎，
   无法真正启动引擎；成功路径看 `scripts/test-cli-engine.ps1`（`-RealEngine` / `npm run test:real`）。
4. **mock 不是真引擎**：E2E 保证的是 CLI 侧的 gRPC 契约与输出，不验证 .NET 引擎实现；
   `admin.proto` 增删方法后，需要同步更新 `mock-admin.ts` 的服务实现。
5. **没有覆盖率统计**：`node:test` 只报通过/失败；覆盖率不强制。
6. **`npm test` 不自动构建**：E2E 依赖 `dist/`，改过 `src/` 后先 `npm run build`（或走
   `scripts/test-cli.ps1`）。
7. **Linux CI 未接入 CLI 测试**：`.gitcode/workflows/ci.yml` 调的是 `scripts/ci.sh`，运行器是
   .NET SDK 容器，只跑 .NET 编译与单元测试；CLI 测试目前挂在 Windows 的 `scripts/ci.ps1` 上。
8. **REPL 的 `parseCommand` 不支持 `--flag="带空格的值"`**：实测
   `start --config="config/my config.yaml"` 会得到 `flags.config='"config/my'`，并把
   `config.yaml"` 当成位置参数；而 `--config "config/my config.yaml"`（引号包住整个值）正常。
   根因是 tokenizer 只在 token 起始位置处理引号，这是既有缺陷；本套测试刻意没有把错误行为
   写成断言，后续修 tokenizer 时再补回归用例。
9. **mock 多节点不验证选举与数据一致性**：`cli-cluster.test.ts` 只是把"节点已经报出的
   角色/状态"喂给 CLI，验证多节点**呈现与路由**；选主、任期/fencing、任务台账、Dll 执行结果
   必须以 MySQL 证据为准，见 §10 与 [CLUSTER_TESTING.md](./CLUSTER_TESTING.md)。

---

## 7. CI 集成

判定逻辑统一在 `scripts/ci.ps1`（本地 Windows 与任意 CI 平台共用同一份）：

```
编码/语法门禁（check-script-encoding.ps1）
  → 版本号一致性（CLI package.json vs Directory.Build.props）
  → dotnet restore / build 主解决方案
  → dotnet test RanScheduler.Core.Tests
  → WebAPI 编译与测试（目录存在时）
  → CLI：npm ci（按需）→ npm run build（tsup）
  → scripts/test-cli.ps1 -SkipBuild（单元 + mock-gRPC E2E）
```

要点：

- CLI 测试**编译之后**跑，调用 `scripts/test-cli.ps1 -SkipBuild` 复用刚构建的 `dist/`；
- 失败语义沿用 `ci.ps1` 的 `Invoke-Step`：测试脚本非 0 退出即整条 CI 失败；
- `-SkipCli`：整段跳过 CLI 编译与测试（没装 Node 的机器上绕过）；
- `-SkipCliTests`：只跳过 CLI 测试、仍编译 CLI（快速验证"能构建"时用）；
- 第一步永远是脚本编码门禁：`scripts/*.ps1` 含中文时必须存为 **UTF-8 with BOM**，
  否则 Windows PowerShell 按 ANSI 解码会让脚本在解析期整体失效。

Linux 运行器（`.gitcode/workflows/ci.yml` → `scripts/ci.sh`）目前只覆盖 .NET 部分，
尚未接入 Node / PowerShell，因此 CLI 测试不在这条流水线里（见 §6 第 7 条）。

---

## 8. 常见故障

| 现象 | 原因 | 处理 |
|---|---|---|
| `找不到 CLI 构建产物 ...dist/cli.js` | 没有构建，或 `-SkipBuild` 但产物缺失 | `cd RanScheduler.Cli; npm run build`；`test-cli.ps1 -SkipBuild` 在预检阶段也会直接提示 |
| `找不到 ...dist/admin.proto` | 构建未完成或 `dist/` 被清理 | 重新 `npm run build`（tsup 的 onSuccess 会复制 proto） |
| Node 版本过低 / glob 报错 | Node < 22.15（`node:test` 的 glob 需要 >= 21；单测的 `.proto` 文本 loader 需要 `module.registerHooks`，Node >= 22.15） | 升级 Node（推荐当前 LTS），`node --version` 确认 >= 22.15 |
| `Cannot find module 'tsx'` / 依赖缺失 | `node_modules` 缺失或未按 lock 安装 | `cd RanScheduler.Cli; npm ci --no-audit --no-fund`（`test-cli.ps1` 会自动做） |
| E2E 某条命令长时间不返回 | 假引擎/占位进程异常，或 `--seconds` 未生效 | 看该用例 stderr；单条命令 30 秒超时，`timedOut` 会出现在断言上下文里 |
| 临时目录 `%TEMP%\rs-cli-e2e-*` 残留 | 测试被强制中断，`after` 没来得及清理 | 手动清理：`Get-ChildItem $env:TEMP -Filter 'rs-cli-e2e-*' -Directory \| Remove-Item -Recurse -Force`；残留的占位 `node` 进程一并结束 |
| `rs stop` 后测试仍报节点在跑 | 占位进程没被杀掉（`onStopEngine` 未接好） | 检查用例是否设置了 `server.state.onStopEngine = () => workspace.killEngineProcesses()` |
| 真引擎回归失败 | 没装 dotnet、配置不可用、端口被占 | `dotnet --version`；确认 `config/<Config>` 存在；`memory.yaml` 不依赖数据库；检查 5001/6001 是否被占 |
| 脚本乱码 / 解析期语法错误 | `scripts/*.ps1` 丢了 UTF-8 BOM | 运行 `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/check-script-encoding.ps1`（会自动补 BOM 并校验） |
| 提示 `pwsh` 不存在 | 本机只有 Windows PowerShell 5.1 | 用 `powershell -NoProfile -ExecutionPolicy Bypass -File ...`，脚本兼容 5.1 |
| `npm test` 很快失败且没有测试输出 | E2E 在加载阶段就抛"找不到构建产物" | 先 `npm run build`，或改用 `scripts/test-cli.ps1` |

---

## 9. 如何新增测试

### 9.1 单元测试（`test/unit/`）

- 用 `node:test` + `node:assert/strict`；通过相对路径 `../../src/services/xxx` 导入 TypeScript 源码
  （`tsx` 负责即时转译，不需要编译）；
- 只测纯逻辑：不联网、不起进程、不读仓库 `logs/`、不依赖 dotnet / MySQL / gRPC；
- 需要临时文件时用 `fs.mkdtempSync(path.join(os.tmpdir(), ...))` 并在 `after` 里清理；
- 时间相关断言用本地分量/正则，不要写死时区；
- 测试标题用英文 ASCII、注释用中文；断言消息写清楚"期望什么、实际什么"。

### 9.2 E2E 测试（`test/e2e/`）

新文件沿用现有 helpers，骨架大致是：

```ts
import { after, before, describe, it } from 'node:test';
import assert from 'node:assert/strict';
import { CliWorkspace } from '../helpers/cli-workspace';
import { MockAdminServer } from '../helpers/mock-admin';
import { expectContains } from '../helpers/output';

describe('rs <命令>', () => {
  let server: MockAdminServer;
  let workspace: CliWorkspace;

  before(async () => {
    server = new MockAdminServer();
    const adminPort = await server.start();       // 假引擎的 Admin 端口
    workspace = new CliWorkspace(adminPort);      // 临时工作区 + 复制 dist 产物
    workspace.addNode('e2e-node');                // pid + config 夹具
  });

  after(async () => {
    await server.close();
    await workspace.cleanup();                    // 杀占位进程 + 删临时目录
  });

  it('describes the expected behaviour', async () => {
    const result = await workspace.run(['status']);
    assert.equal(result.code, 0, result.stderr);
    expectContains(result.stdout, 'Running');
    assert.ok(server.callCount('getStatus') >= 1);
  });
});
```

约定：

- 一条用例只验证一个行为；正常路径放 `cli-commands.test.ts`，错误/边界放 `cli-errors.test.ts`
  （或按功能另开文件，但保持"一个文件一套 mock/workspace"的隔离）；
- 分布式场景放 `cli-cluster.test.ts`：给每个节点起独立 `MockAdminServer`（不同 Admin 端口），
  用 `workspace.addNode(id, { adminPort, mode: 2, nodeIdInConfig: id, clusterNodes })` 造出多节点，
  用 `workspace.killNode(id)` 模拟 Leader 进程崩溃；断言"请求只发给目标节点"时用
  `server.callCount()` 的前后差值，不要只看输出；
- 断言 CLI **stdout（已剥 ANSI）与退出码**，同时尽量断言假引擎收到的 **snake_case 请求字段**；
- 错误路径优先断言输出文本，再考虑退出码（Ink 面板错误可能仍为 0，见 §6）；
- 不要写仓库的 `logs/`、不要启动真引擎、不要依赖本机端口；需要"连不上"的场景用 `getFreePort()`；
- 服务端流 / 有等待的用例给足 `timeout`（`it(..., { timeout: 20000 })`），并确保 `after` 能收敛；
- 改过 `src/` 后先 `npm run build`，E2E 跑的是 `dist/` 里的真实产物。

### 9.3 真引擎回归（`scripts/test-cli-engine.ps1`）

只有在"必须有真引擎"时才往这里加断言（例如 `rs start` 成功、`rs restart`、进程/日志清理）：

- 脚本按步骤 `[1]…[n]` 组织，用 `Assert-True` 累计失败数，末尾统一判定并以非 0 退出；
- 每条 `rs` 输出落到内存字符串再断言（Ink 整屏重绘，不能当管道用）；
- 起过的引擎在 `finally` 里停掉，pid 文件与临时目录都清干净，保证可重复跑；
- 新增参数时同步更新 `package.json` 的 `test:real` 与本文档。

### 9.4 提交前检查清单

- [ ] `cd RanScheduler.Cli; npm run build`（若改过 `src/`）
- [ ] `npm run test:unit` 全绿
- [ ] `npm run test:e2e` 全绿（含 `cli-cluster.test.ts` 的 3 节点用例）
- [ ] 或一条命令：`powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-cli.ps1`
- [ ] 改过 `scripts/*.ps1`：`powershell -NoProfile -ExecutionPolicy Bypass -File scripts/check-script-encoding.ps1` 通过（UTF-8 BOM）
- [ ] 没有新增 npm 依赖、没有改 `package.json` 里的测试脚本名、没有往仓库 `logs/` 写文件
- [ ] 改了分布式相关逻辑：在上面的基础上，有 MySQL 环境时再跑一遍真集群回归（见 §10）

---

## 10. 分布式（集群）测试怎么处理

分布式测试的证据分散在三层，任何单独一层都不足以判定"分布式是好的"。按下面的顺序使用：

| 层面 | 验证什么 | 入口 | 依赖 |
|---|---|---|---|
| 引擎逻辑单测 | 选主解析、任期栅栏、任务恢复/重派策略、一致性哈希、`AllowedNodes` 资格 | `dotnet test RanScheduler.Core.Tests --filter "FullyQualifiedName~LeaderResolution\|FullyQualifiedName~ClusterAssignmentRecovery\|FullyQualifiedName~DistributedContext\|FullyQualifiedName~ConsistentHash\|FullyQualifiedName~JobNodeEligibility"` | .NET SDK（测试用 SQLite，不连 MySQL） |
| CLI 多节点契约 | 3 节点状态/角色展示、`--node` 路由、多节点 stop 守卫、Leader 失联后的降级 | `npm run test:e2e`（`test/e2e/cli-cluster.test.ts`） | Node >= 22.15 + `dist/` |
| 真集群回归 | 唯一在线 Leader、epoch 递增、fencing 清空旧任期、台账按 firing 记账、Dll 结果与 `AllowedNodes` 约束 | `start-cluster.ps1` → `test-cluster-regression.ps1` / `test-failover.ps1` → `stop-cluster.ps1` | MySQL + dotnet + 3 个引擎进程 |

### 10.1 真集群跑法（Windows，仓库脚本为准）

```powershell
# 1) 准备数据库：MySQL 可连，库名/连接串以 config/node*.yaml 为准（当前仓库是 ran），
#    并已执行 scripts/db-migration-cluster.sql 建好 cluster_nodes / cluster_leader_lock / job_assignments。
#    口令用 -MySqlPassword 或环境变量 RANSCHEDULER_DB_PASSWORD：脚本会注入到 logs/run-config/ 的
#    临时配置里，不写回仓库文件。

# 2) 起 3 节点集群（-Clean 清理残留进程/日志/临时配置；默认带 --seed-demo 播测试任务）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/start-cluster.ps1 -Clean -Build -MySqlPassword "<pwd>"

# 3) CLI 侧冒烟（logs/node1-3.pid 在，rs 能发现三个节点）
cd RanScheduler.Cli
node dist/cli.js status                     # 期望：3 行，1 个 Leader + 2 个 Worker，全部 Running
node dist/cli.js task list --node node-02  # 定向到 worker 的 Admin
node dist/cli.js trigger --job <JobId> --node node-01

# 4) 数据库不变量（判定以 DB 证据为准，不看日志文本）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-cluster-regression.ps1 -MySqlPassword "<pwd>" -Action verify
#    有 Dll 型任务时再跑：
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-cluster-regression.ps1 -MySqlPassword "<pwd>" -Action dll

# 5) 故障转移：杀掉当前 Leader，等新 Leader 以 epoch+1 接管，再复核 fencing
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-failover.ps1 -MySqlPassword "<pwd>"
cd RanScheduler.Cli; node dist/cli.js status   # 只剩存活节点，角色已更新，旧节点 pid 记录被清理

# 6) 收尾：停掉所有节点，确认没有 dotnet 引擎残留
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/stop-cluster.ps1
```

### 10.2 CLI 能验证什么、不能验证什么

- **能**：多节点发现（`logs/*.pid` + `<nodeId>.config`）、角色/状态/任务数展示、`--node` 路由、
  `stop --node/--all` 的边界、陈旧 pid 清理、单点故障下的降级（其余节点仍可用）。
- **不能**：选举结果、epoch/任期、fencing、任务台账一致性、Dll 执行结果。这些只能看数据库，
  不要拿 `rs status` 的输出充当分布式正确性的证据。
- 真集群脚本按 Windows PowerShell 5.1 兼容编写，Linux 运行器跑不了；因此 CI 里实际能跑的
  分布式回归是第二层（mock 3 节点），第三层需在有 MySQL 的 Windows 机器上手动/夜间执行。


