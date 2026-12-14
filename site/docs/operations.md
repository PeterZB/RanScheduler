# 日常运维

这篇讲的是“已经启动之后，怎么确认它一直在正常工作”。

## 每天先看什么

```powershell
rs status
rs task list
rs doctor
```

`rs status` 的 `Active` 是当前活跃任务数，`Ran` 是进程启动以来执行过的不同任务数。看到 `Active: 2, Ran: 3` 不代表有三个任务，删除过的任务仍会计入 `Ran`，直到进程重启。

如果 `rs status` 很慢，通常不是 CLI 的问题，而是引擎连不上数据库。CLI 单次调用最多等 8 秒，引擎的 MySQL 连接也设了超时；先检查数据库。

## 启动和停止

```powershell
# 启动
rs start --config config\single.yaml

# 确认
rs status

# 停止单个节点
rs stop --node node-01

# 停止所有节点
rs stop --all

# 重启指定节点（使用启动时记录的配置）
rs restart --node node-02
```

引擎会尽量排空正在执行的触发再退出。停止后检查 `logs/<nodeId>.pid` 是否被删除，避免下次启动被误判为“已经在运行”。

## 日志

日志分两层：

- 引擎进程日志：`logs/<nodeId>.log`，包含 System / Job 类型；
- CLI 实时日志：通过 Admin gRPC 的 `StreamLogs` 获取。

常用命令：

```powershell
rs logs --plain --seconds 10
rs logs --type job --plain --seconds 10
rs logs --job <jobId> --all --plain --seconds 10
```

日志行带毫秒时间，任务日志可以按 `--job` 过滤。`--plain` 是脚本模式，纯文本输出；交互式视图需要真实终端。

日志中值得关注的行：

```text
[Schema] applied migration ...
[Retention] removed ...
[Leader] No nodes available
Job ... failed after N attempt(s)
External job artifact not found
```

## 监控面板

```powershell
rs monitor
```

面板包含：

- Nodes：节点状态、角色、运行时能力、执行计数；
- Jobs：活跃任务、状态、下次触发；
- Logs：聚合所有节点的任务日志；
- System：CPU、内存、线程数、执行总数。

`monitor` 只在真实终端可用。在 CI 或重定向输出时用 `rs status` / `rs logs --plain`。

## 任务历史

```powershell
rs task history <jobId> --limit 20
```

能看到每次执行的时间、状态、节点和错误摘要。配合 `trigger --wait` 可以快速验证一条任务是否能正常完成：

```powershell
rs trigger --job <jobId> --wait
```

返回 `Completed` 表示本次执行成功，`Failed` 会带错误摘要。

## 重试和超时

- `--retry 2` 表示首次执行 + 2 次重试，共 3 次尝试；
- 重试间隔来自 `job.retry.delay`，默认 10 秒；
- `--timeout` 是单次执行超时，超时后进程被杀，任务记为失败；
- `--concurrency forbid` 只允许一条触发在途，上一轮没结束就跳过新一轮。

如果重试链比 Cron 周期还长，会看到多轮尝试交替出现。这不是重试失效，而是每次触发各自独立重试。调试时把 Cron 调稀，或者先让任务成功。

## 数据保留

数据库模式下有两类会持续增长的数据：

| 表 | 默认保留 |
|---|---|
| `job_assignments` | 30 天（只删除终态记录） |
| `scheduler_logs` | 30 天（开启写库时） |

清理由 Leader 执行，间隔和批量大小在 `job` 配置里：

```yaml
job:
  assignment_retention_days: 30
  log_retention_days: 30
  cleanup_interval_hours: 6
  cleanup_batch_size: 1000
```

PENDING / EXECUTING 的记录无论多旧都会保留，避免把还在执行的分配清掉。

## 备份

需要备份三样：

1. 数据库（任务、分配历史、日志）；
2. DLL 存储目录；
3. 配置文件。

数据库示例：

```bash
mysqldump -uroot -p --single-transaction ranscheduler > ranscheduler-$(date +%F).sql
```

DLL 存储按实际配置路径打包即可。配置文件通常包含连接串，放在受控位置，不要提交到仓库。

## 升级和回滚

升级前先备份。启动新版本后：

```powershell
rs status
rs task list
rs trigger --job <jobId> --wait
rs logs --plain --seconds 10
```

确认节点 Running、任务能触发、日志无 `[ERR]`。数据库迁移随启动自动执行，没有自动回滚脚本；回滚需要恢复旧二进制和旧数据库备份。

## 常见故障

| 现象 | 先检查 | 处理 |
|---|---|---|
| `No nodes running` | 引擎进程、pid 文件、数据目录 | 用 `rs.exe start` / `rs start` 启动，确认端口一致 |
| 某个任务不触发 | `Next trigger`、`AllowedNodes`、节点运行时 | 改 Cron 或节点限制；看 `rs task list` |
| 分配一直 Pending | Worker 是否在线、Leader 是否正常 | 看 `rs status` 和 `cluster_nodes` 心跳 |
| Java 任务被拒绝 | 节点是否有 Java | 安装 JDK 或把任务限制到有 Java 的节点 |
| 外部任务找不到文件 | 脚本/二进制/JAR 是否在目标节点 | 修正路径或复制文件 |
| `rs status` 很慢 | MySQL 连接 | 先修数据库，CLI 有 8 秒调用上限 |
| 日志视图报 raw mode | 当前不是 TTY | 改用 `--plain` |
| 端口被占用 | 5001/6001 是否被其他程序使用 | 换配置端口或停掉占用进程 |

## 值班检查清单

每天：

- `rs status` 所有节点 Running；
- `rs doctor` 没有 FAIL；
- 日志无持续 `[ERR]`；
- 磁盘和日志量没有异常上涨。

每周：

- 备份可恢复性抽查；
- 检查 `schema_migrations` 与发布版本一致；
- 检查失败任务和重试次数趋势。

发布后：

- 冒烟 `status`、`task list`、手动触发；
- 观察 30 分钟错误率和延迟；
- 确认迁移日志只出现一次。
