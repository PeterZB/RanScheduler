# RanScheduler CLI 使用说明

> **版本**: v0.2.0（随仓库）  
> **日期**: 2026-10-23  
> **范围**: `RanScheduler.Cli` — 命令行交互式管理终端（`rs`）

---

## 1. 概述

RanScheduler CLI (`rs`) 是一个基于 **Ink 4 + React 18 + TypeScript** 构建的终端交互式管理工具，用于：

- 一键启动/停止调度引擎（Single / Memory / Distributed 模式）
- 实时查看集群节点状态、任务列表与运行计数
- 流式查看引擎日志
- 通过 gRPC AdminService 与引擎通信
- 打包成单文件 exe（可选内嵌自包含引擎，目标机不需要 .NET）

---

## 2. 环境要求

| 依赖 | 版本 | 说明 |
|------|------|------|
| Node.js | >= 18.x | CLI 运行时 |
| .NET SDK | 8 / 9 / 10 | 从源码启动引擎时需要；单文件全功能版不需要 |
| Windows | 10/11 | 当前主要支持平台 |

---

## 3. 安装与构建

### 3.1 安装依赖

```bash
cd RanScheduler.Cli
npm ci            # 有 package-lock 时优先用 ci，保证依赖一致
```

### 3.2 开发模式运行

```bash
npm run dev -- start --config test-node1.yaml
```

开发模式下没有全局 `rs` 时，`npm run dev -- <命令>` 等价于 `rs <命令>`：

```bash
npm run dev -- status          # 等价于 rs status
npm run dev -- task list
npm run dev -- stop
```

想直接敲 `rs`，在 `RanScheduler.Cli` 下执行一次 `npm link` 即可。

### 3.3 构建生产包

```bash
npm run build
```

构建产物为 `dist/cli.js`（~2.5 MB，单文件 ESM）与同目录的 `dist/admin.proto`（构建时从引擎复制）。
**构建不会把 `rs` 装进 PATH**，还需要在 `RanScheduler.Cli` 下执行一次：

```bash
npm link        # 或 npm run link；把 rs 链接到全局 npm bin
rs status       # 新开终端后生效
```

如果提示找不到 `rs`：确认 `npm config get prefix`（Windows 通常是
`%APPDATA%\npm`）在 PATH 中，并重开终端。不想装全局时，可以用
`npm run rs -- status`（等价于 `node dist/cli.js status`）。

### 3.4 打包可执行文件（可选）

```bash
npm run pkg
```

生成 `bin/rs.exe`（约 60 MB，内嵌 Node 22 运行时），可脱离 Node.js 环境运行。

- gRPC 契约 `admin.proto` 已由 esbuild 以文本内联进 bundle，运行时落到临时文件——
  **exe 不再依赖 `dist/admin.proto`**，从任意目录（包括双击）启动都不会报 "admin.proto not found"；
- `rs start` 仍会调用 `dotnet build` 构建 `RanScheduler.Console`，所以 exe 所在机器需要有仓库检出与 .NET SDK；
  `status / logs / task / stop / monitor` 这类 Admin 命令则只依赖网络与运行中的引擎。
- 想把引擎也打进同一个 exe（目标机什么都不用装），见下一节 §3.5。

**前置条件**：pkg-fetch 解包基座时要调用 `patch`。Windows 上它随 Git 提供
（`<git>\usr\bin\patch.exe`，例如 `E:\Git\usr\bin`），通常不在 PATH 里：

```powershell
$env:PATH = 'E:\Git\usr\bin;' + $env:PATH
npm run pkg
```

**它是怎么做到能跑的**（2026-10-21）：`dist/cli.js` 把依赖全部内联（tsup `noExternal`），
并用 esbuild `banner` 注入 `createRequire(import.meta.url)`，兜住 CJS 包里的动态 `require`；
`yoga.wasm` 以 base64 内联，由 `src/shims/yoga-wasm-inline.ts` 解码后交给 `initYoga(bytes)`。
依赖因此固定在 **ink 4**（ESM，配套 `ink-spinner` 5 / `ink-select-input` 5 / `ink-text-input` 5
也都是 ESM）；升级到 ink 5 之前要先确认 pkg 能处理它的 ESM 资源。

### 3.5 全功能单文件（内嵌引擎）

```bash
npm run bundle
```

产物 `bin/rs.exe` 约 **189 MB**：pkg 打包 CLI 后，把自包含的单文件引擎追加在 exe 末尾。
它面向“只有一个 exe”的分发场景：

- 首次 `rs start` 会把引擎解压到 `%USERPROFILE%\.ranscheduler\engine\0.2.0`（约 137 MB），之后复用缓存；
- 目标机**不需要** .NET SDK/运行时，也不需要仓库检出；
- `rs start` 不带 `--config` 时自动生成 `memory.yaml` 并启动（零依赖内存模式）；
- 数据目录可用 `RANSCHEDULER_DATA_DIR` 覆盖（配置、日志、引擎缓存都在里面）；
- 实测：首次启动约 13 秒（含解压），缓存命中后约 4 秒。

---

## 4. 命令速查表

```
rs <command> [options]
```

| 命令 | 说明 | 常用示例 |
|------|------|----------|
| `start` | 有仓库时进入向导；打包版默认内存模式 | `rs start` |
| `start FILE` | 使用指定配置启动引擎（位置参数与 `--config` 等价） | `rs start config/single.yaml` |
| `start --config FILE` | 同上，显式旗标写法 | `rs start --config node1.yaml` |
| `start --foreground FILE` | 前台运行，引擎日志留在终端，Ctrl+C 停止 | `rs start config/single.yaml --foreground` |
| `restart FILE` / `restart --config FILE` | 重启指定节点 | `rs restart --config node1.yaml` |
| `monitor` | 打开实时监控面板 | `rs monitor` |
| `status` | 查看所有节点状态（非交互式） | `rs status` |
| `stop` | 停止节点（只跑着一个时不需要 `--all`） | `rs stop` |
| `stop --all` | 停止所有运行中的节点 | `rs stop --all` |
| `stop --node NODE` | 只停指定节点 | `rs stop --node node-02` |
| `stop --all --force` | 强制停止所有节点 | `rs stop --all --force` |
| `logs --node NODE` | 实时跟踪指定节点日志 | `rs logs --node node-01` |
| `logs --all` | 聚合所有节点日志（每行带 `[node-id]` 前缀） | `rs logs --all --plain --seconds 10` |
| `logs --plain --seconds N` | 纯文本日志（管道/CI 用） | `rs logs --plain --seconds 30` |
| `trigger --job ID` | 手工触发一次任务 | `rs trigger --job 179103898639743` |
| `task list` | 列出引擎当前会调度的任务 | `rs task list` |
| `task add` | 新增任务（memory / http / dll） | `rs task add --name hello --cron "0/10 * * * * ?"` |
| `task rm --id JOBID` | 删除任务（连同它的 HTTP 配置行） | `rs task rm --id 179103898639743` |
| *(无命令)* | 进入交互式 REPL（输入 `help` 看命令） | `rs` |

配置文件既可以用 `--config`（或 `-c`）指定，也可以直接写成第一个位置参数（`rs start config/single.yaml`）——
两种写法等价，位置参数只是更接近 `dotnet` / `npm` / `docker` 的习惯。**只写位置参数而不写旗标时不会被忽略**：
早先的实现只认 `--config`，位置参数被静默丢弃，打包版于是回落到默认 `memory.yaml`，看上去像是
"明明给了 single.yaml 却启动成内存模式"。

路径支持：绝对路径、相对仓库根（`config/node1.yaml`）、`config/` 下的裸文件名（`node1.yaml`），
以及打包版数据目录下的裸文件名。有仓库时引擎工作目录是仓库根，配置里的 `./logs`、
`./dll-store` 落在仓库内；打包版（无仓库）则用数据目录 `~/.ranscheduler`（可用 `RANSCHEDULER_DATA_DIR` 覆盖）。

`rs stop` 只跑着一个节点时不需要 `--all`；有多个节点时必须显式 `--node` 或 `--all`（批量停掉别人的
集群不该是一次手滑的默认行为）。停止先请引擎自己走 `StopAsync`，等不到再杀**进程树**，避免留下
占着 Admin 端口的孤儿进程。

### 4.1 任务命令

`task add` 通过 Admin gRPC 让引擎自己写库，因此建出来的任务引擎**当场就会调度**，
不是"写进库等重启"：

```bash
# 进程内任务：执行体只写一条日志，重启即消失（适合验证链路）
rs task add --name hello --cron "0/10 * * * * ?"

# 远程调用：引擎另写一份请求配置，按 cron 发 HTTP 请求
rs task add --name ping --cron "0/30 * * * * ?" --type http \
  --url "https://example.com/health" --method GET

# 程序集入口：需要存储里已有该程序集（rs task list 之外的 Dll 任务走引擎的分发路径）
rs task add --name dlljob --cron "0/0 * * * * ?" --type dll \
  --assembly RanScheduler.TestJobs --handler RanScheduler.TestJobs.Jobs.HelloWorldJob::ExecuteJob
```

| 旗标 | 说明 |
|---|---|
| `--name` | 任务名（必填） |
| `--cron` | 6 段 cron（`秒 分 时 日 月 周`，必填）。**要加引号**：`"0/10 * * * * ?"` |
| `--type` | `memory`（默认）/ `http` / `dll` |
| `--url` `--method` `--headers` `--body` | HTTP 任务（`--method` 默认 GET） |
| `--auth` `--auth-user` `--auth-secret` | HTTP 认证：`basic` / `bearer` / `apikey`。引擎侧需要 `RANSCHEDULER_HTTP_AUTH_KEYS`，没配会明确拒绝（不落明文） |
| `--assembly` `--handler` | DLL 任务：程序集名与 `Namespace.Type::Method` |
| `--retry` `--nodes` `--description` | 重试次数、限定节点、描述 |

---

## 5. 命令详解

### 5.1 `rs start` — 启动引擎

#### 交互式向导

直接运行 `rs start` 会进入交互式配置向导：

```
┌─────────────────────────────────────────┐
│      RanScheduler Setup Wizard          │
├─────────────────────────────────────────┤
│  Select mode:                           │
│  > Single Node                          │
│    Memory Only                          │
│    Distributed Cluster                  │
└─────────────────────────────────────────┘
```

向导步骤：

1. **选择模式**
   - `Single Node` — 单节点模式，支持数据库持久化
   - `Memory Only` — 纯内存模式，无需数据库
   - `Distributed Cluster` — 分布式集群模式

2. **配置节点**（仅 Distributed 模式）
   - 节点数量（默认 3）
   - 基础端口（默认 5001，节点依次为 5001, 5002, 5003）
   - MySQL 连接字符串

3. **配置数据库**（Single / Distributed 模式）
   - MySQL 连接字符串

4. **确认并启动**
   - 按 `S` 确认生成配置并启动引擎

#### 非交互式启动

```bash
# 使用已有配置文件启动（三种写法等价）
rs start config/single.yaml
rs start --config test-node1.yaml
rs start -c test-node1.yaml
```

配置文件路径相对于 `config/` 目录（打包版是数据目录下的 `config/`），支持 `.yaml` 和 `.yml`。

#### 后台还是前台

默认是**后台**：CLI 起完引擎就退出，引擎以 detached 进程继续跑，日志写 `logs/<nodeId>.log`，
之后用 `rs logs` 或 `rs stop` 操作。

需要把引擎"按在终端里"时加 `--foreground`（别名 `--attach` / `-f`）：

```bash
rs start config/single.yaml --foreground
rs start --foreground config/single.yaml   # 旗标位置随意
rs start -f config/single.yaml
```

- 引擎进程与当前终端共享 stdin/stdout/stderr，日志直接刷屏，不走 `logs/<nodeId>.log`；
- **Ctrl+C** 停止引擎，CLI 等它退完再退出（最多 15 秒，超时强杀）；
- pid/config 记录照写，所以**另一个终端**仍然可以 `rs status` / `rs stop --node <id>`；
- 退出码沿用引擎进程：正常停止是 0；
- 交互式 REPL 里不能用前台模式（终端被 Ink 占用），会提示改用 `rs start <config> --foreground`。

启动过程会显示 4 个阶段，构建是异步的，界面不会假死：

```
✓ Preparing engine (build from source or extract bundled)
✓ Spawning engine process
✓ Waiting for gRPC admin service
✓ Health check
```

启动成功后：
- 引擎进程以 `detached` 模式运行，CLI 退出后引擎继续存活；
- 有仓库时：先 `dotnet build` 宿主，再 `dotnet <dll>` 直接启动——不经过 `dotnet run`，
  因此不会额外弹出一个 cmd 控制台窗口；
- 打包版（`npm run bundle`）：直接启动内嵌的自包含引擎，首次会先解压到数据目录；
- PID 文件（`logs/<nodeId>.pid`）记录的是**引擎进程本身**，不是包装进程，
  `rs stop` 杀的就是它（以及它的进程树）；
- 引擎日志写入 `logs/<nodeId>.log`；
- 内存模式下 `rs start` 不带 `--config` 会自动生成 `memory.yaml` 并启动（打包版没有向导）。

启动之后直接在同一个终端继续用 `rs`（开发模式用 `npm run dev --`）：

```bash
rs status                     # 节点与任务概要
rs logs --plain --seconds 5   # 最近 5 秒日志
rs task list                  # 任务列表
rs monitor                    # 实时面板
rs stop                       # 停止
```

---

### 5.2 `rs monitor` — 实时监控面板

打开全屏终端仪表盘，实时显示集群状态：

```
┌───────────────────────────────┬──────────────────────────────────────────────┐
│ Nodes (1/1)                   │ Node Overview                                │
│ Active Jobs: 1 (cluster-wide) │ ● test-node1   Single                        │
│                               │ Port: 5001  Admin: 6001  PID: 19280          │
│ ● test-node1                  │ Ran: 1 · Executions: 240                     │
│   Single                      │                                              │
│   Ran: 1 · Executions: 240    │                                              │
└───────────────────────────────┴──────────────────────────────────────────────┘
 [1] Nodes [2] Jobs [3] Logs [4] System [Q] Quit | Active Jobs: 1 · Ran: 1 · Executions: 240 | Updated: 21:20:17
```

**快捷键：**

| 按键 | 功能 |
|------|------|
| `1` | 切换至节点面板 |
| `2` | 切换至任务面板 |
| `3` | 切换至日志面板 |
| `4` | 切换至系统指标面板 |
| `Q` | 退出监控 |

**各面板说明：**

- **Nodes**: 顶部只显示一次 `Active Jobs: N (cluster-wide)`；每个节点只显示自己的
  `Ran: 已运行过的不同任务数 · Executions: 累计执行次数`（绿色=Running，红色=Offline）；
  这样不会让未执行过任务的节点看起来也有 N 个任务在跑；
- **Jobs**: 标题为 `Active Jobs (N)`，列出 JobId、名称、类型、状态、下次触发、重试次数；
  数据来自 Admin `GetJobs`（DB 任务 + 内存任务合并去重），不是调度器内部循环数；
- **Logs**: 实时流式显示**所有节点的任务日志**（通过 gRPC `StreamLogs`，只订阅 `Job` 类型），
  每行带 `[node-01]` 前缀；系统日志请用 `rs logs --type system` 查看；
- **System**: 资源指标面板，数据来自当前第一个被发现节点的 Admin `GetSystemMetrics`：
  `Node`、CPU 使用率、内存（MB + 占比）、线程数、累计执行次数；进入面板立即拉一次，之后每 2 秒刷新。
  字段名是 proto 的 snake_case（`cpu_percent` / `memory_mb` / `thread_count` / `total_executions`），
  由 `src/services/systemMetrics.ts` 统一转换；没有节点时会提示先启动引擎。
  `Total Executions` 是**该节点引擎进程自启动以来的累计执行次数**（每次进入执行管线计 1；
  重启清零；分布式下各节点独立计数，面板只显示第一个节点）。需要跨重启/集群合计时见
  [CLI 测试指南的说明](./CLI_TESTING.md)；
- 底部状态栏常驻 `Active Jobs: N · Ran: M · Executions: K`，切到任何面板都能看到。

> `Ran` 是**本节点进程已经执行过的不同任务数**（按 JobId 去重，重启归零），
> `Executions` 是**累计执行次数**（同一个任务跑 100 次就计 100 次）；
> `Active Jobs` 是集群活跃任务总数，只显示在面板顶部/底部，不按节点重复显示。

---

### 5.3 `rs status` — 查看节点状态

非交互式命令，快速查看所有运行中节点的状态：

```text
Node            Role      State       Uptime      Jobs ran/all  PID
test-node1      Single    ● Running   8s          1/1           19280
```

`Jobs ran/all` 是 **本进程自启动以来执行过的不同任务数 / 当前活跃任务总数**：
- 任务执行过一次后 `ran` 至少为 1，不会永远显示 0；重启引擎后归零；
- `all` 只统计 `JobStatus=0` 的活跃任务；暂停/已完成的 Once 任务不计入；
- 如果加了任务但 `all` 没变，先用 `rs task list` 确认任务存在且处于 Active，
  或检查任务是否因为 Once 执行完被置为不可用。
节点无响应时该行会显示错误（连接拒绝等），不会静默消失。

如果节点无响应，显示：

```
node1 | pid=12345 | ERROR: 14 UNAVAILABLE: Connection refused
```

---

### 5.4 `rs stop` — 停止节点

```bash
# 停止所有节点（优雅关闭）
rs stop --all

# 强制停止（直接 kill 进程）
rs stop --all --force
```

**停止流程：**

1. 扫描 `logs/*.pid` 发现所有运行中的节点；
2. 对每个节点：
   - 先通过 gRPC `StopEngine` 请求优雅关闭，最多等 15 秒；
   - 进程仍未退出时执行 `taskkill /T /F`（Windows）或先 SIGTERM 再 SIGKILL（其它平台），
     杀的是进程树，避免留下占着 Admin 端口的孤儿；
3. 清理 PID 与 `<nodeId>.config` 记录。

---

### 5.5 `rs logs` — 查看日志

实时跟踪指定节点的日志输出：

```bash
# 交互式视图（需要真实终端）
rs logs --node node1

# 短参数
rs logs -n node1

# 纯文本模式：管道、CI、重定向到文件时用它
rs logs --plain --seconds 30 > node1.log

# 只看任务日志 / 只看系统日志
rs logs --plain --seconds 10 --type job
rs logs --plain --seconds 10 --type system

# 聚合所有节点（每行带 [node-id] 前缀）
rs logs --all --plain --seconds 10
rs logs --all --plain --seconds 10 --type system
```

日志来源是引擎的 **Admin gRPC 日志流**（`StreamLogs`）：引擎维护一个最近 1000 条的缓冲区，
按自增序号推给订阅方，因此与"引擎跑在哪台机器上"无关。

每条日志都带类型标识和**毫秒级**时间（`HH:mm:ss.SSS`，本机时区）：

- 系统日志：`[System] ...`；
- 任务日志：`[Job] ...`（DLL 插件内部 `Console.WriteLine` 的输出为 `[JobOutput] ...`）。
- 引擎文件日志同样是 `HH:mm:ss.fff`。

| 参数 | 说明 |
|---|---|
| `--node` / `-n` | 目标节点；留空取第一个在跑的 |
| `--all` / `-a` | 聚合所有本地节点，每行加 `[node-id]` 前缀；与 `--node` 同时给时 `--all` 优先 |
| `--type` / `-t` | 日志类型：`all`（默认，系统+任务）/ `system` / `job` |
| `--plain` | 纯文本输出（不打 TUI）。管道 / CI / `> file` 场景必须加 |
| `--seconds N` | 只跟 N 秒后退出（隐含 `--plain`）。脚本里必须给，否则会一直跟下去 |

交互式视图按 `Q` 退出；`--plain` 模式按 `Ctrl+C`，或等 `--seconds` 到点。找不到在跑的节点时
`--plain` 以退出码 1 结束。

> 交互式视图需要终端的 raw mode，在管道与非 TTY 环境里会报 `Raw mode is not supported`——
> 那种场合请加 `--plain`。

---

## 6. 配置文件说明

配置文件位于 `config/` 目录（打包版是 `~/.ranscheduler/config/`），YAML 格式。

### 6.1 Memory 模式配置示例

```yaml
# config/memory.yaml
mode: 0
job:
  max_concurrency: 100
  time_out: 300
  dead_lock_detection: 600
  retry:
    retries: 3
    delay: 10
    exponential_backoff: false
```

### 6.2 SingleDb 模式配置示例

```yaml
# config/single.yaml
mode: 1
db:
  log_enabled: false
  type: MySql
  conn_str: "Server=localhost;Port=3306;Database=ranscheduler;Uid=root;Pwd=password;"
job:
  max_concurrency: 100
  time_out: 300
  dead_lock_detection: 600
  retry:
    retries: 3
    delay: 10
    exponential_backoff: false
```

### 6.3 Distributed 模式配置示例

```yaml
# config/node1.yaml
mode: 2
cluster:
  node_id: "node-01"
  node_address: "localhost:5001"
  nodes:
    - "localhost:5001"
    - "localhost:5002"
    - "localhost:5003"
  heartbeat_interval: 5
  election_timeout: 30
  distribution_strategy: "LeastTasks"
  dll_storage:
    type: "SharedFolder"
    config:
      path: "./dll-store/node1"
db:
  log_enabled: false
  type: MySql
  conn_str: "Server=localhost;Port=3306;Database=ranscheduler;Uid=root;Pwd=password;"
```

**配置字段说明：**

| 字段 | 类型 | 说明 |
|------|------|------|
| `mode` | int | `0`=Memory, `1`=SingleDb, `2`=Distributed |
| `cluster.node_id` | string | 节点唯一标识 |
| `cluster.node_address` | string | 节点监听地址，格式 `host:port` |
| `cluster.nodes` | string[] | 集群所有节点地址列表 |
| `cluster.heartbeat_interval` | int | 心跳间隔（秒） |
| `cluster.election_timeout` | int | Leader 选举超时（秒） |
| `cluster.distribution_strategy` | string | 任务分配策略：`RoundRobin` / `LeastTasks` / `ConsistentHash` / `Random` |
| `cluster.dll_storage` | object | DLL 文件存储配置，`type` 只支持 `SharedFolder` |
| `db.type` | string | 数据库类型：`MySql` / `SqlServer` / `PostgreSQL` |
| `db.conn_str` | string | 数据库连接字符串 |

---

## 7. Admin gRPC 端口约定

Admin gRPC 服务端口 = NodePort + 1000：

| 节点端口 | Admin 端口 |
|----------|-----------|
| 5001 | 6001 |
| 5002 | 6002 |
| 5003 | 6003 |

CLI 通过此端口与引擎通信，执行状态查询、停止引擎、日志流等操作。

---

## 8. 典型工作流

### 8.1 快速启动 Memory 模式

```bash
# 有仓库：进入向导选择 Memory Only；打包版则直接默认内存模式
cd RanScheduler.Cli
npm run dev -- start

# 或直接使用已有配置
npm run dev -- start --config memory.yaml

# 查看状态 / 停止
npm run dev -- status
npm run dev -- stop --all
```

装过 `npm link` 之后把 `npm run dev --` 换成 `rs` 即可。

### 8.2 启动分布式集群

```bash
# 启动 3 节点集群
cd RanScheduler.Cli

# 节点 1
npm run dev -- start --config node1.yaml

# 节点 2（新开终端）
npm run dev -- start --config node2.yaml

# 节点 3（新开终端）
npm run dev -- start --config node3.yaml

# 查看集群状态
npm run dev -- status

# 打开监控面板
npm run dev -- monitor

# 停止整个集群
npm run dev -- stop --all
```

### 8.3 日志排查

```bash
# 查看所有节点状态
rs status

# 跟踪问题节点日志
rs logs --node node-01

# 强制重启问题节点
rs stop --all --force
rs start --config node1.yaml
```

---

## 9. 故障排查

### 9.1 `rs start` 超时

- 检查 `.NET SDK` 是否安装：`dotnet --version`
- 检查 `RanScheduler.Console` 项目是否能独立构建：`dotnet build RanScheduler.Console`
- 查看 `logs/<nodeId>.err` 错误日志

### 9.2 `rs status` 显示 `ERROR: Connection refused`

- 确认引擎进程仍在运行：`tasklist \| findstr dotnet`
- 检查 PID 文件是否与实际进程匹配
- 确认 Admin gRPC 端口未被占用：`netstat -ano \| findstr 6001`

### 9.3 `rs monitor` 面板无数据

- 确认至少有一个引擎节点正在运行
- 检查 Dashboard 左侧面板是否显示节点列表
- 按 `1` 确保当前在 Nodes 面板
- 只有 **System** 面板为空（CPU 0.0%、内存 `undefined MB`、Threads/Total Executions 空白）：
  这是旧版 CLI 的字段名 bug——线上返回 snake_case（`cpu_percent`、`memory_mb`…），旧代码按 camelCase
  读取导致全部 undefined。运行 `cd RanScheduler.Cli; npm run build` 更新 `dist/cli.js` 后重开 `rs monitor`。
  另外 `Total Executions` 在旧引擎里被硬编码为 0，需要重启引擎（引擎会用新宿主编译产物）才会累计计数。

### 9.4 粘贴没有反应

已在 2026-10-21 修复：REPL 与向导都支持整段粘贴（包括 Windows Terminal 的 bracketed-paste
标记），连接串这类长文本可以直接粘贴。若仍异常，确认终端没有额外的粘贴拦截，并重跑
`npm run build` 更新 `dist/cli.js`。

### 9.5 构建失败

```bash
# 清除依赖重新安装
rm -rf node_modules package-lock.json
npm ci

# 确保 Node.js 版本 >= 18
node --version
```

### 9.6 `rs start` 卡住、没有任何输出

旧版本用 `spawnSync` 构建宿主，会阻塞 Ink 事件循环，界面看起来像死机。当前版本构建是异步的，
启动面板会依次显示 Preparing / Spawning / Waiting / Health 四个阶段；如果仍卡住，先确认
`rs` 是最新构建（`npm run build` 或重新 `npm run bundle`）。

### 9.7 `rs monitor` 的 Jobs 显示 `0/1`

这是“0 个正在执行 / 共 1 个任务”，不是任务丢失；执行中的瞬间会出现 `1/1`。
Jobs 面板标题与底部状态栏都会显示 `Active Jobs: N · Ran: M · Executions: K`。若显示 `No engine discovered`，
说明 CLI 没发现 `logs/*.pid`，先确认引擎在跑、且 CLI 与引擎使用同一个数据目录。

### 9.8 双击 exe 报 `admin.proto not found`

旧版本依赖 `dist/admin.proto`；当前版本已把 proto 内联进 bundle。重新 `npm run pkg` 或
`npm run bundle` 即可修复。

### 9.9 单文件版首次启动慢 / 占磁盘

首次 `rs start` 会解压约 137 MB 的引擎到 `~/.ranscheduler/engine/0.2.0`（可用
`RANSCHEDULER_DATA_DIR` 改位置），所以第一次约 13 秒、之后约 4 秒。旧版本缓存不会自动清理，
磁盘紧张时手动删掉 `~/.ranscheduler/engine/<旧版本>`。

### 9.10 提示符前面有个方块

旧版本提示符是 `⚡ rs>`，字体缺 `⚡`（U+26A1）字形时会显示成方块；当前版本已改为纯 ASCII 的 `rs>`。

### 9.11 命令执行很慢

先分清是**引擎慢**还是**CLI 慢**：

```powershell
# 1) 看启动各阶段耗时（构建 / spawn / 等 admin gRPC）
$env:RANSCHEDULER_TIMING = "1"
rs start config/single.yaml
Remove-Item Env:RANSCHEDULER_TIMING
```

- `host up to date (stamp), skip dotnet build`：命中构建缓存，不再白跑 `dotnet build`；
  缓存戳在 `logs/.build-stamp-<tfm>.json`，删掉它即可强制重新构建。
- 只看到 `spawn` 之后长时间没有 `admin gRPC ready`：引擎进程起不来，去 `logs/<nodeId>.log` 看原因。

`rs status` / `rs task list` 慢，通常不是 CLI 的问题，而是**引擎连不上数据库**：
单次 admin gRPC 调用有 8 秒上限，超时会明确报
"引擎在 8 秒内没有响应：数据库可能不可用，或引擎卡住了"。
引擎侧 MySQL 连接超时默认压到 5 秒（连接串里显式写了 `Connection Timeout` 的除外），
所以数据库挂掉时最多等约 5 秒，而不是 MySQL 默认的 15 秒。

排查顺序：`Get-Service MySQL80` → 在跑引擎的机器上确认 3306 可连 →
`rs status` 是否恢复；数据库确实不可用时先修数据库，CLI 此时无论怎么优化都只能尽快报错。

### 9.12 `rs task add --type dll` 报 `Assembly '...' is not in the DLL store (SharedFolder)`

`rs task add` 阶段就会校验 DLL 是否存在，扫描的目录是
`cluster.dll_storage.config.path` + `/<assemblyName>/`（path 是相对引擎进程工作目录解析的；
**即使 mode=1 单机模式也会做这次校验**）。例如配置写的是
`D:/code/Product/RanScheduler/dll-store`，就会找
`D:\code\Product\RanScheduler\dll-store\RanScheduler.TestJobs\`；
而仓库里实际存放任务程序集的是 `...\dll-store\node1\RanScheduler.TestJobs\`（`config/node1.yaml` 的写法）。

修法二选一，改完重启引擎：

1. 把 `dll_storage.config.path` 指向实际目录（推荐，与 `config/node1.yaml` 一致）：
   `D:/code/Product/RanScheduler/dll-store/node1`；
2. 或把 `RanScheduler.TestJobs` 目录（含哈希命名的 `*.dll`）复制/上传到配置路径
   `...\dll-store\RanScheduler.TestJobs\` 下。

真正执行时（mode 0/1）不读 `dll_storage`，而是由 `AssemblyJobExecutor` 按固定顺序找：

```
<引擎 BaseDirectory>\dll-store\node1\<assemblyName>\*.dll
<引擎工作目录>\dll-store\node1\<assemblyName>\*.dll      # CLI 启动的引擎 = 仓库根，通常命中这条
<引擎 BaseDirectory>\dll-store\<assemblyName>\*.dll
<引擎 BaseDirectory>\<assemblyName>.dll
```

mode 2 分布式：Worker 通过 gRPC 从 Leader 的共享存储下载
`<dll_storage.path>/<assemblyName>/<hash>.dll`，缓存到
`<引擎 BaseDirectory>\dll-cache\<nodeId>\<assemblyName>\<hash>.dll` 后再执行；
因此 Leader 的 `dll_storage.path` 必须指向真实存放程序集的根目录。

另外 `--cron "0/0 * * * * ?"` 是合法表达式，但语义是"每分钟第 0 秒"；要每秒触发用
`0/1 * * * * ?`，要立即执行一次用 `rs trigger --job <id>`。

### 9.13 `rs monitor` / `rs status` 把节点显示成配置文件名（如 `cluster`），而不是 `node-01`

旧版 `rs start` 用**配置文件名**当节点名：`--config config/cluster.yaml` 启动后，
pid 记录是 `logs/cluster.pid`，monitor 侧栏显示 "cluster"，配置里真正的
`cluster.node_id: node-01` 不出现，`rs stop --node node-01` / `rs task list --node node-01`
也会报 "not found"。同时 Node Overview 的 `Port:` 为空（发现记录里只有 Admin 端口）。

当前版本已修复：
- 节点名优先读配置里的 `cluster.node_id`（没有才退回文件名），
  并以它写 `<nodeId>.pid` / `<nodeId>.config` / `<nodeId>.log`；
- monitor 展示一律采用引擎 `GetStatus` 自报的 `node_id`，端口按 `adminPort - 1000` 反推。

升级后需要**重启一次节点**让 pid 记录换成新名字：

```powershell
cd RanScheduler.Cli
node dist/cli.js stop      # 旧记录名（如 cluster）也能停，只有一个节点时无需 --node
node dist/cli.js start --config config/cluster.yaml
node dist/cli.js monitor   # 侧栏应显示 node-01，Port 5001 / Admin 6001
```

如果你平时用的是 `RanScheduler.Cli/bin/rs.exe`，它是打包产物，旧 exe 不包含源码修复；
需要重新 `npm run build` + `npm run bundle` 生成新的 `bin/rs.exe`（或临时改用
`node dist/cli.js` / `npm run dev -- ...`）。

注意：monitor 的 Nodes 列表来自**本机 `logs/*.pid`**，只包含本机启动的节点；
集群配置里列出但未在本机启动的 node-02/node-03 不会出现在这里（`GetNodes` 里它们是 Offline）。

### 9.14 分布式模式：`Error in TryBecomeLeader` / `[Leader] No nodes available`

如果集群日志出现：

```
[ERR] Error in TryBecomeLeader
System.IO.DirectoryNotFoundException: Could not find a part of the path '\\file-server\dll-store'
    at SharedFolderDllStore..ctor(...)
    at ClusterEngine.StartGrpcServer()
```

说明配置里的 `cluster.dll_storage.config.path` 指向了**当前机器不可达的共享目录**
（示例配置里的 `\\file-server\dll-store` 常常是占位符）。旧版会让 `StartGrpcServer()` 直接抛错，
导致 Leader 只完成一半初始化：集群 gRPC 服务与 Leader 自己的 `WorkerExecutor` 都没启动，
于是本节点心跳停止，约 30 秒后 `GetAvailableNodesAsync()` 返回空，所有派单都报
`[Leader] No nodes available for Job ...`（第一次派单可能成功，因为注册后的心跳还没过期）。

现在的行为：DLL 存储初始化失败会记一条明确的 ERROR 并**降级为"无 DLL 存储"启动**，
Leader 的 gRPC 与 WorkerExecutor 正常起来，Http / Memory 任务照常调度；只有 Dll 型任务
会因取不到程序集而失败。要恢复 Dll 任务，把路径改成真实存在、且集群各节点都能访问的目录，例如：

```yaml
cluster:
  dll_storage:
    type: "SharedFolder"
    config:
      path: "D:/code/Product/RanScheduler/dll-store/node1"   # 按实际共享目录调整
```

不需要 Dll 任务时也可以整段删掉 `dll_storage`。改完重启节点：

```powershell
cd RanScheduler.Cli
.\bin\rs.exe stop
.\bin\rs.exe start --config bin\config\cluster.yaml
```

启动日志里应看到 `DLL storage init failed ... Leader continues WITHOUT DLL storage`（若仍不可达）
或不再出现该错误（若路径已修好），并且随后出现
`gRPC server ready`、`WorkerExecutor started`、`Assigned Job ...`；不应再出现 `No nodes available`。

### 9.15 删除任务后日志刷 `Job xxx 已不存在，firing ... 的分配置为 Failed`

`rs task rm` 删的是 `RanTimeJob` 里的任务定义；`job_assignments` 是**执行台账**，历史行会保留。
旧版本只删任务定义，未处理台账里 `Assigned`/`Executing` 的行，健康检查（每 5 秒）会反复把它们
标成 `Failed`：由于每次只改 `completed_at`、不推进 `RetryCount`，恢复策略下一轮又认为
"Failed 但还有重试预算"，于是**重复写库 + 每个 firing 一条警告**，长期运行会刷出上万行日志。

当前版本已修复：

- `rs task rm`（Admin RemoveJob）删除任务时，把该任务未完成的台账行一次性置为 Failed 并耗尽重试预算；
- Leader 的健康检查在启动后的第一轮会把"任务已删除"的历史遗留行**批量**收尾，只打印一条汇总，例如：
  `清理 22252 条孤儿台账（任务已删除：9001,9002,9003），置为 Failed 并耗尽重试预算`；
- `RecoverAssignmentsAsync` 不再加载"重试预算已耗尽"的 Failed 行，也不再逐行查询 Job 是否存在。

升级后重启一次节点即可清掉历史积压（一次性，之后不再出现）。
`Completed` 行作为审计历史保留，由 `job.assignment_retention_days`（默认 30 天）的保留策略清理。



---

## 10. 文件结构

```
RanScheduler.Cli/
├── package.json              # 依赖与脚本（build / dev / pkg / bundle / link）
├── tsconfig.json
├── tsup.config.ts            # 打包配置（含 .proto 文本内联、wasm base64）
├── scripts/
│   └── build-bundle.ps1      # 发布自包含引擎 → pkg → 追加 payload
├── src/
│   ├── cli.tsx               # 入口：有子命令走 App，无子命令进 REPL
│   ├── app.tsx               # 非交互命令路由
│   ├── services/
│   │   ├── engineService.ts  # 引擎生命周期（构建/解压、启动、发现、停止）
│   │   ├── grpcClient.ts     # Admin gRPC 客户端
│   │   ├── CommandExecutor.ts# 命令实现
│   │   ├── paste.ts          # 粘贴内容清洗
│   │   └── configService.ts  # 向导配置生成
│   ├── components/
│   │   ├── ReplShell.tsx     # 交互式 REPL
│   │   ├── Dashboard.tsx     # 监控面板（Nodes/Jobs/Logs/System）
│   │   ├── StartPanel.tsx    # 启动进度与结果
│   │   ├── Wizard.tsx        # 有仓库时的启动向导
│   │   ├── NodePanel.tsx / JobPanel.tsx / LogStream.tsx
│   │   └── ...
│   └── types/
│       ├── admin.ts / config.ts
│       └── proto.d.ts        # *.proto 文本导入声明
├── dist/cli.js               # 构建产物（tsup）
└── bin/rs.exe                # pkg 产物（bundle 时追加引擎）
```

---

## 11. 测试

CLI 的自动化测试分三层：不依赖外部服务的**单元测试**、用进程内 mock Admin gRPC 跑真实构建产物的
**E2E**、以及需要 .NET 引擎的**真机回归**。分层说明、覆盖矩阵、E2E 隔离机制与新增测试的约定见
[CLI 测试指南](./CLI_TESTING.md)。

日常最常用的一条命令：

```bash
cd RanScheduler.Cli; npm test        # 单元 + E2E，不依赖 dotnet / MySQL
```

`npm test` 依赖已构建的 `dist/cli.js`，改过 `src/` 后先 `npm run build`。想连真引擎跑
`rs start` / `rs restart` 这类路径时用 `npm run test:real`（或
`scripts/test-cli.ps1 -RealEngine`）。

---

## 12. 相关文档

- [CLI 测试指南](./CLI_TESTING.md)
- [系统架构设计](./architecture/system-architecture.md)
- [分布式调度架构](./architecture/distributed-design.md)
- [任务执行流程](./architecture/job-execution-flow.md)
- [数据库结构](./architecture/database-schema.md)
- [运维手册](./operations/runbook.md)
