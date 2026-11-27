[English](README.md) | **简体中文**

# RanScheduler

RanScheduler 是一个 .NET 分布式任务调度器：支持 Cron 调度、内存 / 单机 / 分布式三种运行模式、Leader 选举与任务分发，并提供通过 Admin gRPC 管理引擎的终端 CLI（`rs`）。

[![License: LGPL-3.0-or-later](https://img.shields.io/badge/license-LGPL--3.0--or--later-blue.svg)](LICENSE)
[![.NET 8 | 9 | 10](https://img.shields.io/badge/.NET-8%20%7C%209%20%7C%2010-512BD4.svg)](https://dotnet.microsoft.com)
[![Node.js >= 18](https://img.shields.io/badge/Node.js-%3E%3D18-339933.svg)](https://nodejs.org)

**版本 0.2.0** · Windows 优先，可在 Linux 与 macOS 运行 · [LGPL-3.0-or-later](LICENSE)

## 目录
- [功能特性](#功能特性)
- [仓库结构](#仓库结构)
- [环境要求](#环境要求)
- [快速开始](#快速开始)
- [CLI 参考](#cli-参考)
- [配置说明](#配置说明)
- [任务类型](#任务类型)
- [运维](#运维)
- [开发与测试](#开发与测试)
- [故障排查](#故障排查)
- [许可证与社区](#许可证与社区)

## 功能特性
| 能力 | 说明 |
|---|---|
| Cron 调度 | 6 段 Cron（`秒 分 时 日 月 周`），精确到秒。 |
| 三种运行模式 | `0` 内存（无需数据库）、`1` 单机（单进程 + 数据库）、`2` 分布式（Leader/Worker 集群）。 |
| Leader 选举与分发 | Leader 通过共享数据库的乐观锁选出；任务按 `RoundRobin`、`LeastTasks`、`ConsistentHash` 或 `Random` 分发。 |
| 任务类型 | 进程内 **memory** 任务、远程 **HTTP** 调用，以及从共享存储加载的 **DLL** 入口。 |
| Admin gRPC | 每个引擎在 `节点端口 + 1000` 上暴露管理服务，用于状态查询、日志流、任务管理与停机。 |
| `rs` CLI | Ink/TypeScript 终端界面：`start`、`monitor`、`status`、`stop`、`logs`、`task`、`trigger`，另有交互式 REPL。 |
| 日志 | Serilog 提供程序（控制台 + 滚动文件 + 可选 MySQL sink），并为 `rs logs` 维护 1000 条环形缓冲。 |

## 仓库结构
| 路径 | 说明 |
|---|---|
| `RanScheduler.Core/` | 引擎：调度、执行、集群、Admin gRPC、配置。 |
| `RanScheduler.IJob/` | 自定义任务所需的接口契约（`RanScheduler.Job.dll`）。 |
| `RanScheduler.SerilogProvider/` | Serilog 日志提供程序与 sink。 |
| `RanScheduler.Console/` | CLI 启动的控制台宿主（程序集名为 `RanScheduler.Test`）。 |
| `RanScheduler.Starter/` | 另一种启动器宿主，不是主要入口。 |
| `RanScheduler.TestJobs/` | 示例任务，以及把它们发布到 `dll-store/` 的 `build.ps1`。 |
| `RanScheduler.Core.Tests/` | 引擎的 xUnit 测试集。 |
| `RanScheduler.Cli/` | `rs` CLI（Node.js/TypeScript + Ink）。 |
| `config/` / `deploy/` / `scripts/` | 可直接使用的 YAML 配置、Docker 资产、CI 与回归脚本。 |

## 环境要求
| 依赖 | 版本 | 用途 |
|---|---|---|
| .NET SDK | 8、9 或 10 | 从源码构建/运行引擎、`scripts/ci.ps1`、打包 `rs.exe`。 |
| Node.js | >= 18 | 构建与运行 `rs` CLI。CLI 测试集需要 >= 22.15（`node:test` 的 glob 与 `module.registerHooks`）。 |
| MySQL | 8（模式 `1` 也可用 SQL Server / PostgreSQL / SQLite / Oracle） | 仅模式 `1` 和 `2` 需要；内存模式不需要数据库。 |
| Docker + Compose | 任意较新版本 | 可选的 Docker 部署方式。 |

以下示例均为在仓库根目录执行的 PowerShell。bash 中请把 `$env:NAME = "value"` 换成 `export NAME=value`，路径使用正斜杠。

## 快速开始

### 1. 构建并安装 CLI
```powershell
cd RanScheduler.Cli
npm ci
npm run build      # tsup -> dist/cli.js（admin.proto 已内联）
npm link           # 等价于 npm run link，把 `rs` 放进 PATH
cd ..
rs status
```
只执行 `npm run build` **不会**把 `rs` 放进 PATH。如果仍提示找不到 `rs`，请确认 npm 全局前缀（Windows 通常是 `%APPDATA%\npm`）在 PATH 中，并重开终端。不想全局安装时，可用 `npm run dev -- status`（通过 tsx 直接运行 TypeScript 源码）或 `npm run rs -- status`（运行构建产物 `dist/cli.js`）。

### 2. 内存模式（无需数据库）
```powershell
rs start config/memory.yaml
rs status
rs task add --name hello --cron "0/10 * * * * ?" --type memory
rs task list
rs logs --plain --seconds 5
rs stop
```
在仓库检出中，`rs start` 不带配置会进入交互式配置向导；脚本里请显式传入配置文件。内存任务只存在于引擎进程内，重启即丢。`rs task add` 创建的任务经 Admin gRPC 提交，引擎当场开始调度，无需重启。

### 3. 单机数据库模式（MySQL）
先创建数据库（`mysql -u root -p -e "CREATE DATABASE IF NOT EXISTS ran CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;"`），引擎启动时会自动建表并执行迁移。把 `db.conn_str` 写进 `config/single.yaml`（仓库里该字段为空）：
```yaml
mode: 1
db:
  log_enabled: false
  type: MySql
  conn_str: "Server=localhost;Port=3306;Database=ran;Uid=root;Pwd=<password>;"
```
```powershell
rs start config/single.yaml
rs status
rs task add --name demo --type http --url https://example.com/hook --cron "0/10 * * * * ?"
rs logs --plain --seconds 5
rs stop
```
schema 迁移会自动执行，日志中可见 `[Schema] applied migration ...`。

### 4. 三节点分布式集群
三个节点必须连同一个 MySQL 库。`config/node1.yaml`–`config/node3.yaml` 里的 `Pwd=your_password` 是占位符；可以自行修改，也可以让集群脚本注入临时副本：
```powershell
powershell -ExecutionPolicy Bypass -File scripts/start-cluster.ps1 -MySqlPassword "<db-password>" -NoSeedDemo
rs status
rs monitor
powershell -ExecutionPolicy Bypass -File scripts/stop-cluster.ps1
```
也可以逐个启动：先 `rs start config/node1.yaml`，再在其他终端分别启动 `node2.yaml`、`node3.yaml`；全部停止用 `rs stop --all`。
- 端口：节点 `5001`/`5002`/`5003`，Admin `6001`/`6002`/`6003`。
- 每个节点都运行自己的时间轮来处理本地内存任务；只有 Leader 调度并分发 DLL/HTTP 任务，Worker 负责执行分到的任务。
- 各节点的 `cluster.nodes` 必须完全一致，且每个 `node_address` 都要能被其他节点访问。
- `-NoSeedDemo` 以空调度器启动；去掉它则会播种三个内置演示任务。

### 5. 可选：单文件 `rs.exe` 与 Docker
构建内嵌引擎的 Windows x64 自包含 `rs.exe`（约 189 MB）：
```powershell
cd RanScheduler.Cli
npm run bundle      # 需要 .NET SDK；pkg 还需要 PATH 中有 patch（随 Git 提供）
.\bin\rs.exe start  # 首次启动会把引擎解压到 %USERPROFILE%\.ranscheduler
.\bin\rs.exe status
.\bin\rs.exe stop
```
目标机不需要 .NET SDK、运行时或仓库检出。首次启动会解压约 137 MB、耗时约 13 秒；之后复用缓存，约 4 秒。`npm run pkg` 生成更小的（约 60 MB）纯 CLI exe，其 `start` 仍需要仓库检出与 .NET SDK。

Docker 会拉起 MySQL 8 与一个单机数据库模式引擎：
```powershell
$env:MYSQL_ROOT_PASSWORD = "<strong-password>"
docker compose -f deploy/docker-compose.yml up -d --build
docker compose -f deploy/docker-compose.yml logs -f engine
docker compose -f deploy/docker-compose.yml down
```
compose 会发布 MySQL `3306` 与引擎 Admin gRPC `6000`（节点端口 `5000` + 1000）；引擎配置由 `deploy/config/engine.template.yaml` 渲染。备份、恢复与升级见 [deploy/README.md](deploy/README.md)。

## CLI 参考

### 命令一览
| 命令 | 作用 | 主要参数 |
|---|---|---|
| `rs start [CONFIG]` | 后台（detached）启动引擎。 | `--config FILE`、`-c FILE`；`--foreground` / `--attach` / `-f` 让引擎留在当前终端 |
| `rs restart [CONFIG]` | 重启指定节点。 | `--config FILE`、`-c FILE` |
| `rs status` | 一次性列出本机运行中的节点（角色、状态、运行时长、任务数、PID）。 | — |
| `rs monitor` | 全屏面板：节点、任务、日志、系统指标。 | 按键 `1`–`4`，`Q` 退出 |
| `rs stop` | 停止一个运行中的节点；多节点时必须明确指定。 | `--node NODE`、`--all`、`--force` |
| `rs logs` | 流式查看引擎日志（Admin gRPC 缓冲）。 | `--node`/`-n NODE`、`--plain`、`--seconds N` |
| `rs task add` | 通过 Admin gRPC 新增任务，引擎立即开始调度。 | `--name`/`-n`、`--cron`/`-c`、`--type`/`-t`、`--description`/`-d`、`--nodes`、`--retry`、`--node`；HTTP/DLL 参数见下文 |
| `rs task list` | 列出引擎当前会调度的任务。 | `--node NODE` |
| `rs task rm` | 删除任务及其 HTTP 配置行。 | `--id`/`-j JOBID`、`--node NODE` |
| `rs trigger` | 立即手工触发一次任务。 | `--job`/`-j ID`、`--node`/`-n NODE` |
| `rs` | 交互式 REPL（输入 `help` 查看内置命令）。 | — |

`--config` 与位置参数等价（`rs start config/single.yaml` 等同于 `rs start --config config/single.yaml`）；裸文件名依次在 `config/`、仓库根、当前目录下解析。`-c` 在 `start`/`restart` 中表示 config，在 `task add` 中表示 cron。多节点运行时 `rs stop` 不会瞎猜：请用 `--node` 或 `--all`。

### 常用示例
```powershell
rs start config/single.yaml
rs start config/single.yaml --foreground
rs status
rs monitor
rs logs --node node-01
rs logs --plain --seconds 30 > node01.log
rs task list --node node-01
rs task add --name hello --cron "0/10 * * * * ?" --type memory
rs trigger --job 179103898639743
rs restart --config config/node1.yaml
rs stop --node node-02
rs stop --all --force
```

### Admin gRPC 端口约定
Admin 服务监听**节点端口 + 1000**：

| 节点端口 | Admin gRPC |
|---|---|
| 5000 | 6000 |
| 5001 | 6001 |
| 5002 | 6002 |
| 5003 | 6003 |

`rs status`、`rs monitor`、`rs logs`、`rs task`、`rs trigger` 与 `rs stop` 都通过该端口通信。服务端绑定 `0.0.0.0` 且使用非加密凭据，请只在可信网络内暴露，或置于防火墙之后。

## 配置说明

### 顶层配置段
| 配置段 | 用途 |
|---|---|
| `mode` | 引擎模式：`0` 内存、`1` 单机、`2` 分布式。 |
| `job` | 执行策略：并发、超时、死锁检测、重试、数据保留、失败 Webhook。 |
| `db` | 数据库类型与连接串（模式 `1`/`2`）。 |
| `cluster` | 节点标识、节点列表、选举与分发调优、DLL 存储。 |

### `job`、`db` 与 `cluster` 字段
| 键 | 默认值 | 含义 |
|---|---|---|
| `job.max_concurrency` | `20` | 最大并发执行数。 |
| `job.time_out` | `300` | 单次执行超时，秒。 |
| `job.dead_lock_detection` | `600` | 死锁判定阈值，秒；`0` 表示关闭。 |
| `job.retry` | `3` 次 / 间隔 `10` 秒 / 默认指数退避 | 重试次数、间隔与指数退避（`retries`、`delay`、`exponential_backoff`）。 |
| `job.failure_webhook_url` | 空 | 任务最终失败时 POST 的地址；为空表示不通知。 |
| `job.assignment_retention_days` / `log_retention_days` | `30` | 执行台账与 `scheduler_logs` 的保留天数；`0` 表示永久保留。 |
| `job.cleanup_interval_hours` / `cleanup_batch_size` | `6` / `1000` | 清理循环间隔与单批删除行数。 |
| `db.type` | `MySql` | `MySql`、`SqlServer`、`PostgreSQL`、`Sqlite` 或 `Oracle`；SQLite 仅模式 `1` 支持。 |
| `db.log_enabled` | `false` | 在支持时启用数据库日志处理。 |
| `db.conn_str` | 空 | 连接串；模式 `1` 和 `2` 必填。 |
| `cluster.node_id` | — | 节点唯一标识（字母、数字、`_`、`-`）；模式 `2` 必填。 |
| `cluster.node_address` | — | 本节点地址，格式 `host:port`；同时决定 Admin 端口（`+1000`）。 |
| `cluster.nodes` | — | 所有集群成员的 `host:port` 列表；模式 `2` 必填。 |
| `cluster.heartbeat_interval` | `5` | 心跳间隔，秒。 |
| `cluster.election_timeout` | `30` | Leader 锁有效期，秒；必须大于心跳间隔。 |
| `cluster.distribution_strategy` | `LeastTasks` | `RoundRobin`、`LeastTasks`、`ConsistentHash` 或 `Random`。 |
| `cluster.dll_storage.type` | — | 只实现了 `SharedFolder`。 |
| `cluster.dll_storage.config.path` | — | 存放 `<assembly>/<hash>.dll` 的共享目录；样例中为 `./dll-store/node1`。 |

其他可选键：`node_offline_seconds`（15）、`assignment_lease_seconds`（300）、`max_assignment_retries`（3）、`assignment_misfire_grace_seconds`（300）、`grpc_call_timeout_seconds`（10）、`dll_download_timeout_seconds`（300）、`dll_versions_to_keep`（5）。

### 精简示例
```yaml
mode: 2                  # 0 = 内存, 1 = 单机数据库, 2 = 分布式
job:
  max_concurrency: 100
  time_out: 300
  dead_lock_detection: 600
  retry:
    retries: 3
    delay: 10
    exponential_backoff: false
db:
  log_enabled: false
  type: MySql
  conn_str: "Server=localhost;Port=3306;Database=ran;Uid=root;Pwd=your_password;"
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
```
内存模式用 `mode: 0` 并省略 `db`/`cluster`；单机数据库模式用 `mode: 1` 并保留 `db`。现成文件：[config/memory.yaml](config/memory.yaml)、[config/single.yaml](config/single.yaml)、[config/node1.yaml](config/node1.yaml)–[config/node3.yaml](config/node3.yaml)，以及带完整注释的 [config/schedule.example.yaml](config/schedule.example.yaml)。

### 任务不写在 YAML 里
配置只包含上面四个配置段。**任务不在 YAML 中定义**：用 `rs task add` 通过 Admin gRPC 创建，或直接向 `RanTimeJob` 表插入行。HTTP 请求配置与任务一起存储；DLL 任务引用的是已经放进 DLL 存储的程序集。

## 任务类型
HTTP 与 DLL 任务面向数据库模式（`1`/`2`）；内存模式只运行进程内任务。
- **memory** — 进程内委托，不持久化：`rs task add --name hello --cron "0/10 * * * * ?" --type memory`。
- **http** — 远程调用，方法默认 `GET`：`rs task add --name ping --cron "0/30 * * * * ?" --type http --url https://example.com/health --method GET`（可加 `--headers`、`--body`，或 `--auth basic|bearer|apikey --auth-user ... --auth-secret ...`；带认证的凭据需要引擎侧配置 `RANSCHEDULER_HTTP_AUTH_KEYS`）。
- **dll** — 程序集入口：`rs task add --name dlljob --cron "0/0 * * * * ?" --type dll --assembly RanScheduler.TestJobs --handler RanScheduler.TestJobs.Jobs.HelloWorldJob::ExecuteJob`；该程序集必须已存在于配置的 DLL 存储中（见 `RanScheduler.TestJobs/build.ps1` 与 [dll-store/README.md](dll-store/README.md)）。

## 运维
| 项目 | 位置 |
|---|---|
| 配置与日志（仓库检出） | `<repo>/config`、`<repo>/logs`（`<nodeId>.log`、`.err`、`.pid`、`.config`）。 |
| 数据目录（打包版 `rs.exe`，无仓库） | `%USERPROFILE%\.ranscheduler`；可用 `RANSCHEDULER_DATA_DIR` 覆盖。内嵌引擎解压到 `engine/0.2.0/`。 |
| CLI 日志流 | Admin gRPC 环形缓冲（最近 1000 条）；脚本里用 `rs logs --plain --seconds N`。 |
| 引擎文件日志 | Serilog 按天滚动文件 `logs/ranscheduler-YYYYMMDD.log`，保留 7 个文件。 |
| 启动慢的诊断 | `RANSCHEDULER_TIMING=1` 会把 `[timing]` 各阶段耗时打到 stderr（PowerShell 用 `$env:RANSCHEDULER_TIMING = "1"`，bash 用 `export RANSCHEDULER_TIMING=1`）。 |

**停止顺序：**先停 CLI/监控（`Ctrl+C` 或 `Q`），再停引擎（`rs stop`、`rs stop --all` 或 `rs stop --node NODE`），最后停 MySQL 或执行 `docker compose down`。`rs stop` 会先请求引擎优雅停机，最多等 15 秒，然后杀掉整个进程树，避免孤儿进程占着 Admin 端口。

数据库备份/恢复与升级请按 [deploy/README.md](deploy/README.md) 中的命令操作（上面的 Docker 一节同样适用：`up -d --build` 会在启动时重新应用 schema 迁移）。

## 开发与测试
一条命令跑完与 CI 相同的门禁——脚本编码与版本号检查、解决方案还原/编译、引擎单元测试，然后编译 CLI 并跑 CLI 测试：
```powershell
powershell -ExecutionPolicy Bypass -File scripts/ci.ps1
```
也可以直接跑 CLI 测试；测试集需要 Node.js >= 22.15：
```powershell
cd RanScheduler.Cli
npm ci
npm run build
npm test        # node --import tsx --test "test/unit/**/*.test.ts" "test/e2e/**/*.test.ts"
```
等价的 PowerShell 入口是 `powershell -ExecutionPolicy Bypass -File scripts/test-cli.ps1`（`-UnitOnly`、`-E2EOnly`、`-RealEngine`）。包脚本有 `test`、`test:unit`、`test:e2e` 与 `test:real`，最后一个会调用 `scripts/test-cli-engine.ps1` 做真引擎回归。

## 故障排查
| 现象 | 可能原因 / 处理 |
|---|---|
| 启动时报 `EADDRINUSE` / “address already in use” | 节点端口或 Admin 端口被占用。用 `netstat -ano` 查占用（例如配合 `findstr :6001`）；停掉旧节点（`rs status`、`rs stop --all`）或修改 `cluster.node_address`。 |
| `Config file not found` | 路径/文件名不对。裸文件名在 `config/` 下解析；打包版使用数据目录。确认 `.yaml` 扩展名，含空格的路径要加引号。 |
| `No nodes running` | CLI 只认本机的 `logs/*.pid`。先启动引擎，或确保 CLI 与引擎使用同一数据目录。 |
| MySQL `Connection refused` / 拒绝访问 | 检查 `Get-Service MySQL80`、`db.conn_str` 中的主机/端口/口令、库是否存在，以及防火墙规则。 |
| `rs status` 很慢 | 多半是引擎连不上 MySQL。Admin 调用有 8 秒上限并会明确报错；该修的是数据库，不是 CLI。 |
| 启动 `rs.exe` 时报 `admin.proto not found` | 旧版 pkg 产物。用 `npm run pkg` 或 `npm run bundle` 重新打包；现在 proto 已内联进 bundle。 |
| REPL/向导里粘贴没反应 | `dist/cli.js` 过旧。执行 `npm run build` 后重试；并确认终端没有拦截 bracketed paste。 |
| `rs logs` 报 “Raw mode is not supported” | 该模式需要 TTY。改用 `rs logs --plain --seconds 30`。 |
| DLL 任务被拒：`Assembly '...' is not in the DLL store` | 引擎会到 `cluster.dll_storage.config.path/<assemblyName>/<hash>.dll` 查找。把路径指向真实的共享目录，或用 `RanScheduler.TestJobs/build.ps1` 发布程序集。 |

## 许可证与社区
RanScheduler 以 **LGPL-3.0-or-later** 发布；0.1.0 版本曾以 MIT 发布，该授权不可撤销。
- 许可证文本：[LICENSE](LICENSE)、[LICENSE.GPL-3.0](LICENSE.GPL-3.0)；第三方代码与依赖：[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)
- 变更记录：[CHANGELOG.md](CHANGELOG.md)
- 贡献指南：[CONTRIBUTING.md](CONTRIBUTING.md) 与 [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)
- 安全：请按 [SECURITY.md](SECURITY.md) 中的方式私下报告漏洞，不要开公开 issue。
