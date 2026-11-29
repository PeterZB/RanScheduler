# 本机单机 3 节点集群测试方案（Windows）

> 适用场景：只有一台 Windows 机器，想在本机把 RanScheduler 的分布式模式完整跑一遍。
> 相关文档：[CLUSTER_TESTING.md](./CLUSTER_TESTING.md)（集群原理与手工步骤）、
> [CLI_TESTING.md](./CLI_TESTING.md)（不依赖 MySQL 的 mock 集群测试）。

---

## 0. 本机基线（2026-11-28）

| 项 | 现状 | 对测试的影响 |
|---|---|---|
| CPU | Intel Xeon E5-2676 v3，12 核 / 24 逻辑核 | 足够跑 3 个引擎 |
| 内存 | 15.8 GB 总，约 2.3 GB 空闲 | 偏紧：3 节点 + MySQL 可能不够，先停掉无关程序 |
| C: | **仅 0.5 GB 空闲**（MySQL datadir 在 C:） | **风险最高**：MySQL 可能因磁盘满再次崩溃/起不来 |
| D: | 62 GB 空闲（仓库、日志、dll-store 都在 D:） | 集群产生的日志/程序集放这里 |
| MySQL | 服务 `MySQL80` **已崩溃停止**，3306 无监听 | 所有 DB 相关测试的前置条件 |
| 现有引擎 | `node-01`（PID 29360）仍在跑，连不上 DB、持续报错 | 必须先停掉，否则端口 5001/6001 冲突 |

> 结论：方案分两段——**先恢复基础环境**，再跑单机 3 节点集群。

---

## 1. 单机集群能验证什么、不能验证什么

**能验证：**

- 选主与任期（epoch）、故障转移、fencing（旧 Leader 不能继续写）；
- 任务分发（LeastTasks/轮询/一致性哈希）、Worker 执行、台账（job_assignments）；
- Http / Dll 任务的完整执行链路（含 Dll 从 Leader 传给 Worker）；
- CLI 的多节点能力：`status`、`task list --node`、`trigger --node`、`stop --node/--all`、`logs`；
- 节点重启/重新加入（配合 `start-cluster.ps1`）。

**不能验证：**

- 真实网络分区、跨机时钟偏差、跨机延迟/丢包（单机只能杀进程模拟故障）；
- MySQL 高可用（本机 MySQL 是单点，挂了整个集群不可用）；
- 多机资源隔离/真实网卡问题。

这些边界要在测试结论里写明，避免把"单机通过"当成"多机生产就绪"。

---

## 2. 阶段 0：恢复基础环境（必须先做）

### 2.1 启动 MySQL（需要管理员）

```powershell
# 管理员 PowerShell
Start-Service MySQL80
Set-Service MySQL80 -StartupType Automatic   # 避免下次重启又忘记启动
Get-Service MySQL80
```

验证连接（口令用 `cluster.yaml` 里的，不要写进脚本/仓库）：

```powershell
& 'C:\Program Files\MySQL\MySQL Server 8.0\bin\mysql.exe' -h 127.0.0.1 -P 3306 -u root -p -e "SELECT VERSION();"
```

若启动失败，先看错误日志（管理员）：

```powershell
Get-Content 'C:\ProgramData\MySQL\MySQL Server 8.0\Data\*.err' -Tail 80
```

### 2.2 腾出 C: 空间（至少 3 GB）

MySQL 数据目录在 C:，0.5 GB 空闲非常危险。优先级：

1. `cleanmgr`（磁盘清理）；
2. 清理 `%TEMP%`、浏览器/更新缓存、旧安装包；
3. 长期方案：把 MySQL `datadir` 迁到 D:/E:（管理员操作，迁移前停服务并完整备份）。

### 2.3 停掉现有单节点，释放端口

```powershell
cd D:\code\Product\RanScheduler\RanScheduler.Cli
node dist/cli.js stop            # 或 .\bin\rs.exe stop
# 兜底：确认没有 RanScheduler 引擎残留
Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" |
  Where-Object { $_.CommandLine -match 'RanScheduler' } |
  Select-Object ProcessId, CommandLine
```

确认 5001–5003、6001–6003 没有监听，且 `logs/*.pid` 已清理。

### 2.4 口令与备份

```powershell
$env:RANSCHEDULER_DB_PASSWORD = '<MySQL root 口令>'   # 只放当前会话环境变量
# 建议先备份 ran 库（含旧测试台账）
& 'C:\Program Files\MySQL\MySQL Server 8.0\bin\mysqldump.exe' -u root -p ran > D:\backup\ran-before-cluster.sql
```

`script/start-cluster.ps1` 会把口令注入 `logs/run-config/` 下的临时配置，不写回仓库文件；
`stop-cluster.ps1` 会删掉这个目录，注意别把它提交/打包。

---

## 3. 数据库方案：先复用 `ran`，再考虑专用库

### 方案 A（本次推荐，最快）

直接使用现有 `ran` 库。它已经初始化过全部表；为避免历史数据干扰，先备份后清空**测试表**：

```sql
-- 确认 ran 只用于测试后再执行
DELETE FROM job_assignments;
DELETE FROM RanTimeJob;
DELETE FROM http_job_configs;
DELETE FROM http_job_auths;
DELETE FROM cluster_nodes;
DELETE FROM cluster_leader_lock;
```

> 引擎的 `SchemaMigrator` 会在启动时补齐表结构（baseline + 增量迁移），清表不等于删表，
> 下次启动会重新建缺失的表/索引。

### 方案 B（可重复的专用库，后续再做）

新建 `ran_cluster_test`，让引擎启动时自动迁移建表。**但当前 `start-cluster.ps1` 固定读
`config/node1-3.yaml`、`test-failover.ps1` 也不支持 `-Database`**，要做专用库需要先改造这两处
（给 `start-cluster.ps1` 加 `-Database`/配置目录参数，给 `test-failover.ps1` 透传 `-Database`）。
在改造完成前，方案 A 更省事。

---

## 4. 配置与测试素材

### 4.1 节点配置（仓库已有，不用改）

`config/node1.yaml` / `node2.yaml` / `node3.yaml`：

- `mode: 2`，`node_id: node-01/02/03`，`node_address: localhost:5001/5002/5003`；
- 同一个 MySQL `ran`，口令是占位符（由启动脚本注入）；
- `dll_storage.path` 分别是 `./dll-store/node1/2/3`（相对引擎工作目录=仓库根）。

启动前确认 `dll_storage` 目录可用；`node1` 是 Leader 的 DLL 源目录。

### 4.2 Dll 任务素材

```powershell
cd D:\code\Product\RanScheduler
dotnet build RanScheduler.TestJobs/RanScheduler.TestJobs.csproj -c Debug --framework net8.0
$store = 'D:\code\Product\RanScheduler\dll-store\node1\RanScheduler.TestJobs'
New-Item -ItemType Directory -Force $store | Out-Null
Copy-Item 'RanScheduler.TestJobs\bin\Debug\net8.0\RanScheduler.TestJobs.dll' $store -Force
Copy-Item 'RanScheduler.TestJobs\bin\Debug\net8.0\RanScheduler.Job.dll' $store -Force -ErrorAction SilentlyContinue
```

> 存储按 `<path>/<assemblyName>/` 扫描，文件名不要求是哈希；AddJob 会校验 assembly 是否存在。

### 4.3 Http 任务素材（本机轻量 HTTP 服务）

另开一个终端（Node 已安装，无需管理员）：

```powershell
node -e "require('http').createServer((req,res)=>{res.writeHead(200,{'Content-Type':'text/plain'});res.end('ok '+new Date().toISOString())}).listen(18080,'127.0.0.1',()=>console.log('local http on 18080'))"
```

### 4.4 任务策略

建议 `start-cluster.ps1 -NoSeedDemo`，不要用内置演示任务（旧的 9001/9002/9003 台账会产生干扰）；
所有任务通过 `rs task add` 显式创建，便于对 ID/名称做断言。

---

## 5. 启动集群

```powershell
cd D:\code\Product\RanScheduler
$env:RANSCHEDULER_DB_PASSWORD = '<MySQL root 口令>'

# 首次跑可加 -Build；平时不需要（dotnet run 会自动构建）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/start-cluster.ps1 -Clean -NoSeedDemo
```

脚本会：

1. 清理旧进程/日志/pid/run-config；
2. 注入口令生成 `logs/run-config/node1-3.yaml`；
3. 依次启动 node-01（Leader）→ node-02/03（Worker），最多等 30 秒 Leader 就绪；
4. 写 `logs/node1-3.pid`（引擎进程 PID）。

启动后快速检查：

```powershell
cd RanScheduler.Cli
node dist/cli.js status
node dist/cli.js logs --plain --seconds 5
```

期望：

- `status` 显示 3 行，恰好 1 个 `Leader` + 2 个 `Worker`，全部 `Running`；
- `logs` 出现 `became LEADER` / `Node registered in cluster` / `WorkerExecutor started`，没有 `No nodes available`；
- `logs/node1-3.pid` 与进程 PID 对应；5001–5003 / 6001–6003 均有监听。

> 用 `node dist/cli.js`（源码构建产物）或重新打包的 `bin/rs.exe`；旧 exe 可能不含最新修复。

---

## 6. 测试场景（按顺序执行）

| # | 场景 | 操作 | 期望 / 证据 |
|---|---|---|---|
| S1 | 稳态与角色 | `rs status`；DB 查 `cluster_leader_lock` / `cluster_nodes` | 3 节点在线；唯一 Leader；其余 Worker；epoch 与锁一致 |
| S2 | Http 定时调度 | 起 4.3 的本地 HTTP；`rs task add --name local-http --cron "0/10 * * * * ?" --type http --url http://127.0.0.1:18080/ --method GET` | 日志出现 `Assigned Job ...`、`Worker Executing job local-http`、`Execute True`；DB 有 Completed 台账 |
| S3 | 手工触发 | `rs trigger --job <id> --node node-01` | 响应里是真实 job id（不是 0）；多一次执行记录 |
| S4 | Dll 执行 | 按 4.2 放 DLL；`rs task add --name local-dll --cron "0/10 * * * * ?" --type dll --assembly RanScheduler.TestJobs --handler RanScheduler.TestJobs.Jobs.HelloWorldJob::ExecuteJob` | 日志出现 `[HelloWorldJob] ...`；`test-cluster-regression.ps1 -Action dll` 通过 |
| S5 | 多节点 CLI | `rs task list --node node-02`；`rs stop --node node-03`；`rs status` | 只对目标节点生效；node-03 消失、node-01/02 仍在；`--all` 能清全部 |
| S6 | 故障转移 | `powershell -File scripts/test-failover.ps1 -MySqlPassword '<pwd>'` | 新 Leader 以 epoch+1 接管；旧节点 Offline/消失；`-Action failover` 的 fencing/台账断言通过 |
| S7 | 重启恢复 | `stop-cluster.ps1` → 重新 `start-cluster.ps1 -Clean -NoSeedDemo` | 集群恢复 3 节点；`test-cluster-regression.ps1 -Action verify` 仍通过 |
| S8 | 回归复核 | `test-cluster-regression.ps1 -MySqlPassword '<pwd>' -Action verify`（有 Dll 任务时加 `-Action dll`） | 唯一在线 Leader、无其它自称 Leader、台账按 firing 记账、无旧任期待处理行 |

常用 CLI（在 `RanScheduler.Cli` 目录）：

```powershell
node dist/cli.js status
node dist/cli.js task list
node dist/cli.js task list --node node-02
node dist/cli.js trigger --job <jobId> --node node-01
node dist/cli.js logs --plain --seconds 10
node dist/cli.js stop --node node-03
node dist/cli.js stop --all
```

---

## 7. 数据库判定（不要只看日志）

```sql
-- 唯一 Leader / 任期
SELECT leader_node_id, epoch FROM cluster_leader_lock;
-- 在线节点与角色
SELECT node_id, node_role, status, last_heartbeat FROM cluster_nodes ORDER BY node_id;
-- 每个 firing 一行、Completed/Failed 分布
SELECT job_id, status, COUNT(*) FROM job_assignments GROUP BY job_id, status;
-- 旧任期待处理行（应为 0）
SELECT COUNT(*) FROM job_assignments WHERE status IN (0,1) AND epoch < (SELECT epoch FROM cluster_leader_lock);
```

故障转移后重点看：`epoch` 是否 +1、旧节点是否不再 Online、旧 epoch 的待处理行是否清空。

---

## 8. 停止与清理

```powershell
cd D:\code\Product\RanScheduler
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/stop-cluster.ps1
# 确认无残留
Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" |
  Where-Object { $_.CommandLine -match 'RanScheduler' } | Select-Object ProcessId
# 口令临时配置必须删除
Remove-Item logs\run-config -Recurse -Force -ErrorAction SilentlyContinue
```

需要重复跑时：重复 §3 的备份/清表 + §5 启动即可。`logs/` 体积增长较快，D: 空间足够时保留，
排查完可清理旧日志。

---

## 9. 单机限制与替代方案

- **网络分区**：单机无法真实模拟。最多用"杀进程"模拟节点崩溃；如需验证分区，需要第二台机器/虚拟机 + 防火墙规则（风险高，不放进常规回归）。
- **资源竞争**：3 个引擎 + MySQL 共享 CPU/磁盘，选举/心跳时序会比多机慢，故障转移预留 60–90 秒。
- **MySQL 单点**：本机 MySQL 挂了整个集群不可用；这属于环境故障，不是分布式逻辑缺陷。
- **日常 CI**：优先跑 `RanScheduler.Cli` 的 mock 3 节点测试（`npm run test:e2e`），
  不依赖 MySQL，能覆盖 CLI 的多节点状态/路由/stop 守卫；本方案是发版前的真机补充。
- **内存不够时的降级**：先只启动 node-01 + node-02（2 节点最小集群）跑 S1/S2/S3/S6，
  再决定是否加 node-03；或者降低 `job.max_concurrency`、停掉 IDE/浏览器释放内存。

---

## 10. 本机执行清单

- [ ] 管理员启动 `MySQL80`，设为 Automatic，`SELECT VERSION()` 通过
- [ ] C: 空闲 ≥ 3 GB（不够先清磁盘/迁 datadir）
- [ ] 停掉现有 `node-01`（PID 29360）与所有 RanScheduler 进程，端口 5001–5003/6001–6003 空闲
- [ ] 备份 `ran` 库，按 §3 清空测试表
- [ ] 构建 `RanScheduler.TestJobs` 并放入 `dll-store/node1/RanScheduler.TestJobs`
- [ ] 启动本机 HTTP 服务（18080）
- [ ] `start-cluster.ps1 -Clean -NoSeedDemo`，确认 3 节点 1 Leader + 2 Worker
- [ ] 按 §6 跑 S1–S8，记录 CLI 输出 + DB 证据
- [ ] `stop-cluster.ps1`，删除 `logs/run-config`，确认无残留进程

---

## 11. 常见问题（本机特有）

| 现象 | 原因 | 处理 |
|---|---|---|
| 启动即报 `Unable to connect to any of the specified MySQL hosts` | MySQL80 停止/崩溃 | 管理员启动服务；看 `Data\*.err`；检查 C: 空间 |
| `DLL storage init failed` / `No nodes available` | `cluster.dll_storage.path` 指向不可达共享目录 | 改成真实本地目录（如 `./dll-store/node1`）或删除该段；新版会降级启动，不再拖死 Leader |
| `rs status` 看不到节点 | CLI 与引擎不在同一数据目录 / 没有 pid 文件 | 用同一个仓库根启动引擎；检查 `logs/nodeN.pid`、`logs/nodeN.config` |
| 节点名不是 `node-01` | 旧版 CLI 用配置文件名当节点名 | 重开 `rs monitor`/重新构建 CLI；启动时以 `cluster.node_id` 为准 |
| 日志刷屏（DB 断线时每秒完整堆栈） | 引擎对 DB 故障重试没有节流 | 先修数据库；后续可加错误节流/`rs logs --level` 过滤 |
| 故障转移脚本杀错/杀不到进程 | 进程命令行里没有匹配的配置文件名 | 用 `start-cluster.ps1` 启动（run-config 文件名固定）；或手动 `Stop-Process -Id` |
| `job_assignments` 出现 `Job xxx 已不存在` | 删除任务后的历史台账 | 当前版本 `rs task rm` 会收尾，健康检查会一次性批量清理；重启新版本即可 |

---

## 12. 预计耗时

| 阶段 | 首次 | 后续重复 |
|---|---|---|
| 环境恢复（MySQL/磁盘/停进程） | 15–30 分钟（视 C: 清理） | 2 分钟 |
| 数据库备份/清表 | 2 分钟 | 1 分钟 |
| 启动 + 冒烟 | 2–3 分钟 | 2 分钟 |
| S1–S8 全套 | 10–15 分钟（故障转移等 60–90s） | 8–12 分钟 |
| 停止/清理 | 1 分钟 | 1 分钟 |
