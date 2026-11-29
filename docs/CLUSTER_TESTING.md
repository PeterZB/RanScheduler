# RanScheduler 分布式模式多节点测试指南

## 0. 自动化测试：先看这里

> 下面的 §1 起是早期的手工搭建步骤；**实际判定与执行入口以仓库里的 `scripts/` 为准**
> （库名、编译方式、种子任务等可能与手工步骤有出入）。自动化怎么分层、CLI 测试怎么跑，
> 见 [CLI_TESTING.md §10](./CLI_TESTING.md#10-分布式集群测试怎么处理)。
> 只有一台 Windows 机器、想在本机跑 3 节点集群时，直接看
> [LOCAL_CLUSTER_TEST.md](./LOCAL_CLUSTER_TEST.md)（含磁盘/MySQL/内存受限时的步骤与判定清单）。
> 想评估"不依赖数据库做分布式协调"的替代方案（etcd/NATS/Redis/K8s 等）与演进路线，见
> [DISTRIBUTED_COORDINATION_RESEARCH.md](./DISTRIBUTED_COORDINATION_RESEARCH.md)。

分布式正确性的证据分三层，缺一不可：

| 层面 | 验证什么 | 入口 |
|---|---|---|
| 引擎逻辑单测 | 选主解析、任期栅栏、任务恢复/重派、一致性哈希、`AllowedNodes` 资格 | `dotnet test RanScheduler.Core.Tests --filter "FullyQualifiedName~LeaderResolution\|FullyQualifiedName~ClusterAssignmentRecovery\|FullyQualifiedName~DistributedContext\|FullyQualifiedName~ConsistentHash\|FullyQualifiedName~JobNodeEligibility"` |
| CLI 多节点契约（无 MySQL，CI 可跑） | 3 节点状态/角色展示、`--node` 路由、多节点 stop 守卫、Leader 失联后的降级 | `cd RanScheduler.Cli; npm test`（`test/e2e/cli-cluster.test.ts`） |
| 真集群回归（MySQL + 3 进程） | 唯一在线 Leader、epoch 递增、fencing、台账按 firing 记账、Dll 结果与 `AllowedNodes` | `start-cluster.ps1` → `test-cluster-regression.ps1` / `test-failover.ps1` → `stop-cluster.ps1` |

真集群的标准流程（Windows，口令通过 `-MySqlPassword` 或 `RANSCHEDULER_DB_PASSWORD` 传入，
脚本把它注入 `logs/run-config/` 的临时配置，不写回仓库）：

```powershell
# 起集群（-Clean 清残留；默认带 --seed-demo 播测试任务，需要干净库时加 -NoSeedDemo）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/start-cluster.ps1 -Clean -Build -MySqlPassword "<pwd>"

# CLI 冒烟：rs 通过 logs/nodeN.pid 发现节点
cd RanScheduler.Cli
node dist/cli.js status                     # 3 行，1 Leader + 2 Worker，全 Running
node dist/cli.js task list --node node-02   # --node 定向到指定节点的 Admin
node dist/cli.js trigger --job <JobId> --node node-01

# 数据库不变量（唯一 Leader/任期/fencing/台账），这才是分布式判定的主证据
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-cluster-regression.ps1 -MySqlPassword "<pwd>" -Action verify
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-cluster-regression.ps1 -MySqlPassword "<pwd>" -Action dll   # 有 Dll 任务时

# 故障转移：杀 Leader → 等新 Leader 以 epoch+1 接管 → 复核 fencing
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-failover.ps1 -MySqlPassword "<pwd>"
cd RanScheduler.Cli; node dist/cli.js status   # 只剩存活节点、角色已更新、陈旧 pid 被清理

# 收尾
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/stop-cluster.ps1
```

**CLI 能验证什么、不能验证什么**：

- 能：多节点发现、角色/状态/任务数展示、`--node` 路由、`stop --node/--all` 边界、
  陈旧 pid 清理、单点故障下其余节点仍可用；
- 不能：选举结果、epoch/任期、fencing、任务台账一致性、Dll 执行结果。这些只以数据库为准，
  不要让 `rs status` 的输出冒充分布式正确性证据。

CI 现状：真集群脚本依赖 MySQL 与 Windows PowerShell，Linux 运行器（`scripts/ci.sh`）不跑；
CI 里能执行的分布式回归是上表第二层（mock 3 节点，随 `npm test` 一起跑）。

---

## 1. 前提条件

### 1.1 数据库准备

首先运行数据库迁移脚本：

```bash
# 连接到 MySQL
mysql -u root -p

# 创建数据库（如果不存在）
CREATE DATABASE IF NOT EXISTS ran_scheduler_test CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
USE ran_scheduler_test;

# 运行迁移脚本
source scripts/db-migration-cluster.sql
```

验证表创建成功：
```sql
SHOW TABLES;
-- 应该看到: cluster_nodes, cluster_leader_lock, job_assignments
```

### 1.2 编译项目

```bash
dotnet build RanScheduler.sln --configuration Release
```

## 2. 配置多个节点

创建 3 个配置文件（模拟 3 节点集群）：

### Node 1 (Leader 候选)

创建 `config/node1.yaml`:

```yaml
mode: 2  # 分布式模式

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

db:
  log_enabled: false
  type: MySql
  conn_str: "Server=localhost;Port=3306;Database=ran_scheduler_test;Uid=root;Pwd=your_password;Pooling=true;Min Pool Size=1;Max Pool Size=100;"

job:
  max_concurrency: 100
  time_out: 300
  dead_lock_detection: 600
  retry: 
    retries: 3
    delay: 10
    exponential_backoff: false
```

### Node 2 (Worker)

创建 `config/node2.yaml`:

```yaml
mode: 2

cluster:
  node_id: "node-02"
  node_address: "localhost:5002"
  nodes:
    - "localhost:5001"
    - "localhost:5002"
    - "localhost:5003"
  heartbeat_interval: 5
  election_timeout: 30
  distribution_strategy: "LeastTasks"

db:
  log_enabled: false
  type: MySql
  conn_str: "Server=localhost;Port=3306;Database=ran_scheduler_test;Uid=root;Pwd=your_password;Pooling=true;Min Pool Size=1;Max Pool Size=100;"

job:
  max_concurrency: 100
  time_out: 300
  dead_lock_detection: 600
  retry: 
    retries: 3
    delay: 10
    exponential_backoff: false
```

### Node 3 (Worker)

创建 `config/node3.yaml`:

```yaml
mode: 2

cluster:
  node_id: "node-03"
  node_address: "localhost:5003"
  nodes:
    - "localhost:5001"
    - "localhost:5002"
    - "localhost:5003"
  heartbeat_interval: 5
  election_timeout: 30
  distribution_strategy: "LeastTasks"

db:
  log_enabled: false
  type: MySql
  conn_str: "Server=localhost;Port=3306;Database=ran_scheduler_test;Uid=root;Pwd=your_password;Pooling=true;Min Pool Size=1;Max Pool Size=100;"

job:
  max_concurrency: 100
  time_out: 300
  dead_lock_detection: 600
  retry: 
    retries: 3
    delay: 10
    exponential_backoff: false
```

## 3. 启动集群

### 方法 1：使用多个终端窗口

打开 3 个终端窗口，分别执行：

**终端 1 (Node 1):**
```bash
cd RanScheduler.Console
dotnet run --framework net8.0 -- --config ../config/node1.yaml
```

**终端 2 (Node 2):**
```bash
cd RanScheduler.Console
dotnet run --framework net8.0 -- --config ../config/node2.yaml
```

**终端 3 (Node 3):**
```bash
cd RanScheduler.Console
dotnet run --framework net8.0 -- --config ../config/node3.yaml
```

### 方法 2：使用后台进程（Linux/macOS）

```bash
# 启动 Node 1
dotnet RanScheduler.Console/bin/Release/net8.0/RanScheduler.Console.dll --config config/node1.yaml > logs/node1.log 2>&1 &
echo $! > logs/node1.pid

# 等待 5 秒让 Node 1 成为 Leader
sleep 5

# 启动 Node 2
dotnet RanScheduler.Console/bin/Release/net8.0/RanScheduler.Console.dll --config config/node2.yaml > logs/node2.log 2>&1 &
echo $! > logs/node2.pid

# 启动 Node 3
dotnet RanScheduler.Console/bin/Release/net8.0/RanScheduler.Console.dll --config config/node3.yaml > logs/node3.log 2>&1 &
echo $! > logs/node3.pid
```

### 方法 3：使用 PowerShell（Windows）

```powershell
# 创建日志目录
New-Item -ItemType Directory -Force -Path logs

# 启动 Node 1
$node1 = Start-Process dotnet -ArgumentList "RanScheduler.Console/bin/Release/net8.0/RanScheduler.Console.dll", "--config", "config/node1.yaml" -RedirectStandardOutput logs/node1.log -RedirectStandardError logs/node1.err -PassThru
$node1.Id | Out-File logs/node1.pid

Start-Sleep -Seconds 5

# 启动 Node 2
$node2 = Start-Process dotnet -ArgumentList "RanScheduler.Console/bin/Release/net8.0/RanScheduler.Console.dll", "--config", "config/node2.yaml" -RedirectStandardOutput logs/node2.log -RedirectStandardError logs/node2.err -PassThru
$node2.Id | Out-File logs/node2.pid

# 启动 Node 3
$node3 = Start-Process dotnet -ArgumentList "RanScheduler.Console/bin/Release/net8.0/RanScheduler.Console.dll", "--config", "config/node3.yaml" -RedirectStandardOutput logs/node3.log -RedirectStandardError logs/node3.err -PassThru
$node3.Id | Out-File logs/node3.pid
```

## 4. 验证集群状态

### 4.1 检查数据库

```sql
-- 查看注册的节点
SELECT node_id, node_address, node_role, status, last_heartbeat, task_count 
FROM cluster_nodes;

-- 查看当前 Leader
SELECT * FROM cluster_leader_lock;

-- 查看任务分配
SELECT * FROM job_assignments;
```

### 4.2 查看日志

**Node 1 应该显示成为 Leader：**
```
[INFO] Node node-01 became LEADER
[INFO] gRPC server started on localhost:5001
```

**Node 2/3 应该显示成为 Worker：**
```
[INFO] Node node-02 became WORKER
[INFO] Successfully registered with Leader
[INFO] Worker executor started
```

### 4.3 测试故障转移

**测试 Leader 故障：**

1. 停止 Node 1 (当前 Leader)
2. 观察 Node 2 或 Node 3 的日志
3. 大约 30 秒后，其中一个应该成为新 Leader

```bash
# Linux/macOS: 停止 Node 1
kill $(cat logs/node1.pid)

# Windows: 停止 Node 1
Stop-Process -Id (Get-Content logs/node1.pid)
```

**验证：**
```sql
-- 应该看到新的 leader_node_id
SELECT * FROM cluster_leader_lock;
```

## 5. 测试任务分配

### 5.1 添加测试任务

引擎宿主内置了 1001–1003 三个测试任务，但**默认不会写库**：启动节点时需要显式加 `--seed-demo`
（`scripts/start-cluster.ps1` 已带上），否则不会向 `RanTimeJob` 播种任何演示数据：

```powershell
dotnet run --project RanScheduler.Console --framework net8.0 -- --config config\node1.yaml --seed-demo
```

也可以自己添加任务（需要修改代码或使用 API）：

```csharp
// 在 Leader 节点的 Program.cs 中添加测试代码
var job = new TimeJob(
    jobId: 1,
    jobName: "TestJob",
    jobCron: "*/5 * * * * ?",  // 每 5 秒执行
    jobFunc: (context) =>
    {
        Console.WriteLine($"[{DateTime.Now}] Job executed on {context.JobName}");
        return new JobExecuteResult { IsSuccess = true };
    },
    jobRetry: 3
);

engine.AddJob(job);
```

### 5.2 查看任务分配

```sql
-- 查看任务被分配到哪个节点
SELECT ja.job_id, ja.node_id, cn.node_address, ja.status
FROM job_assignments ja
JOIN cluster_nodes cn ON ja.node_id = cn.node_id;
```

## 6. 停止集群

### 方法 1：逐个停止

```bash
# Linux/macOS
kill $(cat logs/node1.pid)
kill $(cat logs/node2.pid)
kill $(cat logs/node3.pid)

# Windows
Stop-Process -Id (Get-Content logs/node1.pid)
Stop-Process -Id (Get-Content logs/node2.pid)
Stop-Process -Id (Get-Content logs/node3.pid)
```

### 方法 2：停止所有 dotnet 进程（慎用）

```bash
# Linux/macOS
pkill -f "RanScheduler.Console"

# Windows
Get-Process -Name "dotnet" | Where-Object { $_.CommandLine -like "*RanScheduler*" } | Stop-Process
```

## 7. 常见问题排查

### 问题 1：端口被占用

**错误：**
```
Failed to bind port localhost:5001
```

**解决：**
```bash
# 查找占用端口的进程
netstat -ano | findstr :5001  # Windows
lsof -i :5001                  # Linux/macOS

# 杀掉进程或更换端口
```

### 问题 2：数据库连接失败

**错误：**
```
MySqlException: Unable to connect to server
```

**解决：**
1. 检查 MySQL 是否运行
2. 验证连接字符串中的密码
3. 确认数据库 `ran_scheduler_test` 已创建

### 问题 3：节点无法注册

**错误：**
```
Failed to register with Leader
```

**解决：**
1. 检查 Leader 节点是否已启动
2. 验证 `nodes` 配置中的所有地址是否正确
3. 检查防火墙设置

### 问题 4：选举失败

**症状：** 多个节点都认为自己应该是 Leader

**解决：**
1. 检查数据库连接是否正常
2. 检查 `cluster_leader_lock` 表是否有数据
3. 检查各节点的系统时间是否同步

## 8. 使用 Docker 部署（可选）

创建 `docker-compose.yml`：

```yaml
version: '3.8'

services:
  mysql:
    image: mysql:8.0
    environment:
      MYSQL_ROOT_PASSWORD: your_password
      MYSQL_DATABASE: ran_scheduler_test
    ports:
      - "3306:3306"
    volumes:
      - mysql_data:/var/lib/mysql

  node1:
    build: .
    command: ["dotnet", "RanScheduler.Console.dll", "--config", "/app/config/node1.yaml"]
    volumes:
      - ./config/node1.yaml:/app/config/node1.yaml
    depends_on:
      - mysql
    ports:
      - "5001:5001"

  node2:
    build: .
    command: ["dotnet", "RanScheduler.Console.dll", "--config", "/app/config/node2.yaml"]
    volumes:
      - ./config/node2.yaml:/app/config/node2.yaml
    depends_on:
      - mysql
      - node1
    ports:
      - "5002:5002"

  node3:
    build: .
    command: ["dotnet", "RanScheduler.Console.dll", "--config", "/app/config/node3.yaml"]
    volumes:
      - ./config/node3.yaml:/app/config/node3.yaml
    depends_on:
      - mysql
      - node1
    ports:
      - "5003:5003"

volumes:
  mysql_data:
```

启动：
```bash
docker-compose up -d
```

查看日志：
```bash
docker-compose logs -f node1
docker-compose logs -f node2
docker-compose logs -f node3
```

停止：
```bash
docker-compose down
```

## 9. 监控脚本

创建 `scripts/monitor-cluster.ps1`：

```powershell
# 监控集群状态
while ($true) {
    Clear-Host
    Write-Host "=== Cluster Status ===" -ForegroundColor Cyan
    Write-Host ""
    
    # 查看 Leader
    $leader = mysql -u root -pyour_password -D ran_scheduler_test -e "SELECT leader_node_id, expires_at FROM cluster_leader_lock;" 2>$null
    Write-Host "Current Leader:" -ForegroundColor Yellow
    $leader | Format-Table
    
    # 查看节点
    $nodes = mysql -u root -pyour_password -D ran_scheduler_test -e "SELECT node_id, node_address, node_role, status, task_count FROM cluster_nodes;" 2>$null
    Write-Host "Cluster Nodes:" -ForegroundColor Yellow
    $nodes | Format-Table
    
    # 查看任务
    $jobs = mysql -u root -pyour_password -D ran_scheduler_test -e "SELECT job_id, node_id, status FROM job_assignments ORDER BY job_id DESC LIMIT 10;" 2>$null
    Write-Host "Recent Job Assignments:" -ForegroundColor Yellow
    $jobs | Format-Table
    
    Start-Sleep -Seconds 5
}
```

运行：
```powershell
.\scripts\monitor-cluster.ps1
```

---

**祝您测试顺利！** 如果遇到问题，请查看日志文件 `logs/` 目录。
