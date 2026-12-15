# 更新日志

本项目遵循 [语义化版本](https://semver.org/lang/zh-CN/)；仓库尚处 0.x，接口可能调整。

## [0.2.2] - 2026-12-14

### 新增

- Web 宿主集成：`builder.Services.AddRanScheduler()` 注册引擎和 `IRanScheduler`，随 ASP.NET Core 宿主自动启停。
- 支持通过 `IRanScheduler.AddJobAsync(...)` 用代码创建进程内任务，也支持宿主启动前登记、启动后自动补写。
- 新增 `examples/webapi/` ASP.NET Core 示例。
- 新增 `RanSchedulerOptions`，支持模式、数据库、YAML 配置、自动迁移、Admin gRPC 开关等配置。
- CLI 新增 Linux 单文件构建：`npm run bundle:linux`，发布包为 `RanScheduler-0.2.2-linux-x64.tar.gz`。
- `rs.env` 支持 Linux 的 `TMPDIR`，自动解压的引擎会补执行权限；Linux 进程停止支持 SIGTERM/SIGKILL。
- NuGet 包 `RanScheduler.Core` / `RanScheduler.Job` / `RanScheduler.SerilogProvider` 发布 `0.2.2`。

### 修复

- `AdminServiceHost.StopAsync` 后再 `Dispose` 不再重复关闭 gRPC Server。

## [0.2.1] - 2026-12-13

### 新增

- 新增 `examples/` 目录，包含 Memory、HTTP、DLL/C#、Python、Go、Java 六种任务的完整示例和运行说明。
- Release 压缩包现在包含 `examples/`，解压后可以直接查看和运行示例。

### 变更

- 项目、引擎和 CLI 版本号更新为 `0.2.1`。
- Windows 单文件发布包更新到 `RanScheduler-0.2.1-win-x64.zip`。

### 修复

- `rs.exe` 启动时自动加载同目录的 `rs.env`，不再需要 `rs.cmd` / `start.cmd` / `status.cmd` / `stop.cmd` 四个包装脚本。
- Release 包保留一个 `rs.env` 管理数据目录和临时目录，移除重复的环境设置脚本。
- 单机配置 `single.example.yaml` 改名为 `single.yaml`；新增三节点集群默认配置 `config/cluster.yaml`。
- Release 包不再附带 `THIRD-PARTY-NOTICES.md`。

## [0.2.0] - 2026-11-13

### 变更

- 开源许可证由 MIT 变更为 **LGPL-3.0-or-later**：自本版本起，引擎、宿主与 CLI 按 LGPL-3.0-or-later
  发布；0.1.0 及更早版本以 MIT 发布，其授权不可撤销。第三方代码仍遵循原许可证
  （见 `THIRD-PARTY-NOTICES.md`）。许可证全文见 `LICENSE`。
- CLI 命令延迟优化：引擎的 MySQL 连接超时在未显式配置时压到 5 秒（MySQL 默认 15 秒，
  数据库不可用时每次查询都干等，`rs status` 实测 8 秒才返回）；CLI 的 admin gRPC 调用加 8 秒
  截止并给出明确错误；`rs start` 用构建戳跳过无谓的 `dotnet build`（热启动 8.8s → 3.0s），
  就绪轮询从 2s/1s 改成 0.2s/0.2s，启动失败的面板停留 6s → 3s；新增
  `RANSCHEDULER_TIMING=1` 输出启动各阶段耗时。
- CLI 新增**前台模式**：`rs start <config> --foreground`（别名 `--attach` / `-f`）让引擎进程与
  当前终端共享 stdio——日志直接刷屏、Ctrl+C 停止；pid/config 照写，另一个终端仍可
  `rs status` / `rs stop`。默认仍是后台（detached）。
- 引擎 `StopEngine`（admin gRPC）现在会让宿主进程真正退出：此前只停调度循环，
  `rs stop` 只能等 15 秒超时后杀进程树，前台模式下表现为"日志说已停止、退出码却是 1"。
  改成宿主等待 `EngineShutdown` 信号后走完 `StopAsync` 并返回 0，`rs stop` 也变快（实测约 2 秒）。
- 单机模式登记节点并心跳：`cluster_nodes` 原先只有分布式模式在写，单机引擎从不登记，于是
  "集群管理"里只剩历史行、仪表盘的"在线节点"恒为 0（哪怕节点正在跑任务）。现在 SingleDb 启动时
  把本节点按 Leader 写入 `cluster_nodes`，每 10 秒刷新心跳与运行任务数，停止时置为 Offline。
- 修复"执行历史永远停在 Running"：`job_assignments.execution_result` / `assignment_error` 是
  CodeFirst 生成的 `varchar(255)`，而任务输出和异常栈远超这个长度，写回终态时 MySQL 报
  `Data too long for column 'execution_result'`，整次 firing 停在 `Executing`。新增 schema 迁移 v3
  `assignment-result-columns`，按数据库类型放宽为 LONGTEXT / NVARCHAR(MAX) / text（SQLite 不限长，
  跳过）；老库里已经卡住的记录需要一次性修复（本次现场把 10 分钟以前的 1233 行标成失败并写明了原因）。
- 时间显示统一按本机时区：接口层把已知是 UTC 的时刻（任务的下次/最后执行、执行历史、
  调度日志、节点心跳）序列化成带 `Z` 的 ISO 字符串，前端 `new Date()`
  因此折回本地时间；CLI 的 `task list` / `monitor` 把引擎给的 `next_trigger` 也按本地时区
  渲染（旧引擎给的 `+00:00` 字符串同样能转），不再出现"比本地慢 8 小时"。
- 引擎 `NextReadableTriggerTime` 改为本地时区的固定格式（`yyyy-MM-dd HH:mm:ss`），不再写出
  `2026/10/31 6:52:10 +00:00` 这种带 UTC 偏移的展示串；admin gRPC 的心跳/执行历史 epoch
  也补了 Kind 标注——MySQL `DATETIME` 读回来是 `Unspecified`，直接 `new DateTimeOffset(...)`
  会按本地时区解释，整体偏一个时区。

- 工程化收尾：删除三个死脚手架项目（`RanScheduler.IDataBaseProvider` /
  `RanScheduler.ILogProvider` / `RanScheduler.Serilog`）；仓库级构建元数据集中到
  `Directory.Build.props`（版本 / 作者 / 许可证 / 打包标签），三个库补上
  `PackageId` 与 `Description`；`LICENSE` 补全版权行；`dll-store` 下的二进制退出
  版本控制（由 `RanScheduler.TestJobs/build.ps1` 按内容哈希重新生成）；`config/node1-3.yaml`
  里的真实数据库口令改为占位符。
- 新增 `CONTRIBUTING.md` / `SECURITY.md` / 本文件。
- 新增 `scripts/release.ps1`（工作树校验 → CI 门禁 → `dotnet pack` 三个库 → 可选本地打标签），
  并补 `RepositoryUrl`；`dotnet pack` 产物与 `lib/net8.0/*.dll` 内容已验证。
- 安全与可观测性收口：refresh token 重用宽限窗口、上传签名密钥新旧双 key、任务生命周期审计、
  `/healthz` 与 `/readyz`、版本清单引用计数改为一次 `GROUP BY`。
- CLI `rs start` 不再经过 `dotnet run`：先 `dotnet build` 再 `dotnet <dll>` 直启，
  后台运行时不会额外弹出 cmd 窗口，PID 文件也改为记录引擎进程本身；
  启动面板与纯文本输出都补了后续命令提示（`rs status` / `logs` / `task list`）。
- 修复 `rs.exe` 从任意目录/双击启动时报 "admin.proto not found"：proto 文本由 esbuild
  `.proto=text` 内联进 bundle，运行时写临时文件再交给 proto-loader，不再依赖 `dist/admin.proto`；
  实测 exe 从 `RanScheduler.Cli/bin` 启动可正常执行 start / status / stop。
- 单文件全功能版：`npm run bundle` 产出约 189 MB 的 `bin/rs.exe`（CLI 末尾追加自包含引擎，
  pkg 不支持的二进制资源改为自家 footer 协议解包）。首次 `rs start` 解压引擎到
  `~/.ranscheduler/engine/0.1.0`（可用 `RANSCHEDULER_DATA_DIR` 覆盖），目标机不需要 .NET、SDK
  或仓库；不带 `--config` 时自动生成 memory 配置。实测首次启动 12.8 秒、缓存命中 4.0 秒。
- CLI 安装路径补了 `npm run link` 与 `npm run rs -- <命令>` 两个脚本：
  构建本身不会把 `rs` 装进 PATH，README 已明确"构建 + link"两步。
- `rs start` 的进度可见性：宿主构建改为异步 `spawn`（原来 `spawnSync` 阻塞事件循环，
  spinner 停住、界面像卡死），面板新增 `Building engine host` 阶段；实测 8.5 秒完成且各阶段逐项打勾。
- monitor 的 Jobs 计数：Jobs 面板标题显示 `Active Jobs (N)`，底部状态栏常驻
  `Jobs: N · Running: M`，节点卡片也用同一种"总数 + 运行数"写法。
- 修复 `rs` 交互界面无法粘贴：REPL 之前只在 `char.length === 1` 时插入字符，
  终端整段粘贴（含 bracketed-paste 标记）会被丢弃；新增 `sanitizePastedText` 统一清洗后插入，
  向导里的连接串/端口输入也走同一处理。
- 修复 `rs monitor` 的 Jobs 页为空 / 状态 Jobs 数不对：
  Admin `GetStatus` 原来把 TaskSupervisor 的系统循环数（2/2）当成任务数，现改为
  DB + 内存去重后的真实任务数；`JobPanel` 改用 `getDiscoveredNodes()`（monitor 是独立进程，
  内存节点表为空）并按 proto 的 snake_case 取字段。
- 修复 10 秒级 cron 的执行抖动：扫描循环预读到"即将到期"的任务时仍按 5 秒空闲间隔睡，
  会睡过触发点（实测 10 秒任务晚 0.2–4 秒且节奏不规则）。现在按最早到期时刻精确入睡，
  实测间隔 9.92 / 9.94 / 10.14 秒并落在整 10 秒边界；monitor 汇总的 Total Jobs 同时改读
  `total_jobs`（之前只读 camelCase，显示成 0）。
  monitor 的显示也从 `running/total` 改成 `Jobs: N · Running: M`（状态表头 `Jobs run/all`），
  避免把"0 个正在执行、共 1 个任务"误读成"1 个任务丢了"；新增单测固化了
  执行期间 RunningJobs=1、结束后=0 的语义。
- 任务级执行策略（`RanTimeJob`）：`JobRetry` 重试次数、`JobTimeoutSeconds` 单次执行超时
  （0 表示用全局 `job.time_out`）、`JobMisfirePolicy` 错过触发的处理（0 跳过 / 1 补跑一次）、
  `JobConcurrencyPolicy` 并发策略（0 允许重叠 / 1 禁止重叠）；接口层的 DTO、命令与校验、
  表单同步，执行器按任务覆盖全局配置，超时到点取消并记 Failed，最终失败时按
  `job.failure_webhook_url` POST 通知（地址不写日志）。
- schema 迁移 v2 `job-execution-policies`：老库启动时自动给 `RanTimeJob` 补上三列（CodeFirst 只建新表、
  不给已有表加列），不必再手工 `ALTER TABLE`；迁移测试改为按 `SchemaMigrator.Migrations` 断言，
  并校验列真的补上了。
- 修复 `rs start` 忽略位置参数配置：`rs start config/single.yaml`（不带 `--config`）
  时参数被静默丢弃，打包版于是回落到默认 `memory.yaml`，现象是"给了 single.yaml 却以内存模式启动"。
  现在位置参数与 `--config`/`-c` 等价，`rs restart` 与 REPL 内的 `start` / `restart` 同样生效；
  用法字符串与 README 一并更新。

## [0.1.0] - 2026-10

首个可运行版本：内存 / 单机（DB）/ 分布式三种运行模式、Cron 调度、DLL 与 HTTP 任务、
基于 MySQL 台账与 gRPC 的集群选主 / 派单 / 认领 / 回收、Serilog 日志（含 MySQL sink）、
开源 CLI（`rs`）与 Admin gRPC。

每个缺陷的修法与验证证据都写进了对应的提交说明与单元测试（多节点行为另有回归脚本覆盖）。