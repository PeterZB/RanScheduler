# 配置

RanScheduler 的引擎配置写在 YAML 里。任务本身不写在 YAML 里，任务通过 `rs task add` 写入数据库或内存。

## 配置文件放在哪里

| 运行方式 | 配置目录 |
|---|---|
| 源码运行 | 仓库根目录 `config/` |
| 单文件版，未设置数据目录 | `%USERPROFILE%\.ranscheduler\config\` |
| Release 包的 `rs.cmd` / `start.cmd` | 解压目录 `data\config\` |

`RANSCHEDULER_DATA_DIR` 可以覆盖单文件版的数据根。Release 包的脚本已经设置好，所以推荐通过脚本启动，而不是直接双击 `rs.exe`。

## 最小配置

内存模式只需要：

```yaml
mode: 0
job:
  max_concurrency: 100
  time_out: 300
```

## 完整示例

```yaml
mode: 1

job:
  max_concurrency: 50
  time_out: 300
  dead_lock_detection: 600
  retry:
    retries: 3
    delay: 10
    exponential_backoff: false
  assignment_retention_days: 30
  log_retention_days: 30
  cleanup_interval_hours: 6
  cleanup_batch_size: 1000

db:
  log_enabled: false
  type: MySql
  conn_str: "Server=127.0.0.1;Port=3306;Database=ranscheduler;Uid=scheduler;Pwd=change-me;Charset=utf8mb4;"

cluster:
  node_id: node-01
  node_address: localhost:5001
  nodes:
    - localhost:5001
    - localhost:5002
    - localhost:5003
  heartbeat_interval: 5
  election_timeout: 30
  node_offline_seconds: 15
  assignment_lease_seconds: 300
  max_assignment_retries: 3
  assignment_misfire_grace_seconds: 300
  distribution_strategy: LeastTasks
  dll_storage:
    type: SharedFolder
    config:
      path: "D:/ranscheduler/dll-store"
```

## 字段说明

### mode

| 值 | 模式 |
|---|---|
| `0` | 内存 |
| `1` | 单机数据库 |
| `2` | 分布式集群 |

### job

| 字段 | 默认 | 说明 |
|---|---|---|
| `max_concurrency` | 20 | 单节点同时执行任务的上限 |
| `time_out` | 300 | 全局单次执行超时（秒） |
| `dead_lock_detection` | 600 | 死锁检测阈值；0 关闭 |
| `retry.retries` | 3 | 默认失败重试次数 |
| `retry.delay` | 10 | 重试间隔（秒） |
| `retry.exponential_backoff` | true | 是否指数退避 |
| `assignment_retention_days` | 30 | 分配记录保留天数，0 表示永久 |
| `log_retention_days` | 30 | 持久化日志保留天数，0 表示永久 |
| `cleanup_interval_hours` | 6 | 清理循环间隔 |
| `cleanup_batch_size` | 1000 | 每批删除行数 |

任务上的 `--timeout`、`--retry`、`--concurrency` 会覆盖这里的全局值。

### db

```yaml
db:
  log_enabled: false
  type: MySql
  conn_str: "Server=...;Port=3306;Database=...;Uid=...;Pwd=...;"
```

`type` 支持 MySQL、SQL Server、PostgreSQL、SQLite、Oracle。生产环境优先 MySQL。`conn_str` 里通常包含密码，不要把真实配置提交到仓库。

`log_enabled: true` 会把日志写入 `scheduler_logs`，同时仍保留文件日志。写入量较大时应缩短 `log_retention_days`。

### cluster

| 字段 | 说明 |
|---|---|
| `node_id` | 节点唯一标识，留空会自动生成；建议显式配置 |
| `node_address` | 节点监听地址，格式 `host:port` |
| `nodes` | 集群中所有节点的地址列表 |
| `heartbeat_interval` | Worker 心跳间隔（秒） |
| `election_timeout` | Leader 租约时长（秒） |
| `node_offline_seconds` | 超过该时长没心跳视为离线，默认 15 |
| `assignment_lease_seconds` | 分配租约，超过后未完成/未推进的分配可被重新投递，默认 300 |
| `max_assignment_retries` | 分配最多重新投递次数，默认 3 |
| `assignment_misfire_grace_seconds` | 触发过久未开始的分配直接置失败，默认 300 |
| `distribution_strategy` | `LeastTasks` / `RoundRobin` / `ConsistentHash` / `Random` |
| `dll_storage` | DLL 存储，目前支持 `SharedFolder` |

每个节点的 `node_id` 必须不同，`nodes` 要包含所有节点。Admin 端口不用单独配置，固定为节点端口加 1000。

## 数据目录与日志

引擎运行时会用到：

```text
<data>/config/     配置
<data>/logs/       pid、节点日志、CLI 捕获的输出
<data>/engine/     单文件版解压出来的引擎缓存
<data>/tmp/        Release 脚本给 CLI 用的临时目录
<data>/dll-store/  DLL 存储（如果配置为相对路径）
```

源码运行时数据目录是仓库根目录；单文件版默认在用户目录，Release 脚本在解压目录。

## 环境变量

| 变量 | 作用 |
|---|---|
| `RANSCHEDULER_DATA_DIR` | 单文件版的数据根 |
| `RANSCHEDULER_PYTHON` | Python 可执行文件 |
| `RANSCHEDULER_JAVA` | Java 可执行文件 |
| `RANSCHEDULER_GO` | Go 工具链（仅用于能力检测展示） |
| `RANSCHEDULER_HTTP_AUTH_KEYS` | HTTP 任务凭据加密密钥环，逗号分隔 |

注意：`mode`、`db`、`cluster` 只从 YAML 读取，没有 `RANSCHEDULER_MODE` 这类环境变量。需要动态注入连接串时，用启动脚本生成一份临时 YAML，而不是指望环境变量覆盖。

## 配置检查顺序

启动前建议确认：

1. 配置文件路径能被解析；
2. `db.conn_str` 能连上，数据库已存在；
3. `cluster.nodes` 和实际地址一致；
4. 端口没有被占用；
5. DLL 存储路径可读；
6. 外部任务使用的 Python/Java/二进制路径在节点上存在。

启动失败时优先看 CLI 面板里的错误，再看 `logs/<nodeId>.err` 和 `logs/<nodeId>.log`。

## 修改配置后如何生效

引擎不会动态重载 YAML。修改配置后需要重启对应节点：

```powershell
rs restart --node node-02
```

或者停止后重新 `rs start --config ...`。任务的增删改不需要改 YAML，直接用 CLI 的 `task` 命令。
