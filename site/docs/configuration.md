# 配置

RanScheduler 的引擎配置写在 YAML 里，任务不写在 YAML 里。任务通过 `rs task add` 写入数据库或内存，配置只决定引擎怎么跑。

## 配置文件放在哪里

| 运行方式 | 配置目录 |
|---|---|
| 源码运行 | 仓库根目录 `config/` |
| 单文件版，未设置数据目录 | `%USERPROFILE%\.ranscheduler\config\` |
| Release 包的 `rs.cmd` / `start.cmd` | 解压目录 `data\config\` |

`RANSCHEDULER_DATA_DIR` 可以覆盖单文件版的数据根。Release 包的脚本已经设置好，所以推荐通过脚本启动，而不是直接双击 `rs.exe`。

## 加载顺序

1. `rs start --config FILE` 或 `rs start FILE` 指定配置文件；
2. CLI 把路径解析成绝对路径，检查文件是否存在；
3. 引擎读取 YAML，按 `mode` 选择内存、单机或集群模式；
4. 引擎启动后不会再自动重载 YAML，修改配置需要 `rs restart` 或重新启动。

配置路径可以是绝对路径、`config/xxx.yaml` 或裸文件名。裸文件名会优先在 `config/` 下查找。

## 最小配置

内存模式只需要：

```yaml
mode: 0
job:
  max_concurrency: 100
  time_out: 300
```

启动：

```powershell
rs start --config config/memory.yaml
```

## 完整配置示例

```yaml
# 0=Memory, 1=SingleDb, 2=Distributed
mode: 1

job:
  max_concurrency: 50
  time_out: 300
  dead_lock_detection: 600
  failure_webhook_url: "https://example.com/hooks/job-failed"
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
  grpc_call_timeout_seconds: 10
  dll_download_timeout_seconds: 300
  dll_versions_to_keep: 5
  distribution_strategy: LeastTasks
  dll_storage:
    type: SharedFolder
    config:
      path: "D:/ranscheduler/dll-store"
```

## mode

| 值 | 模式 | 数据库 |
|---|---|---|
| `0` | 内存 | 不需要 |
| `1` | 单机 | 需要 |
| `2` | 分布式 | 需要 |

`mode` 只从 YAML 读取。没有 `RANSCHEDULER_MODE` 这类环境变量；需要动态生成配置时，用启动脚本写一份临时 YAML。

## job

| 字段 | 默认 | 说明 |
|---|---|---|
| `max_concurrency` | 20 | 单节点同时执行任务的上限 |
| `time_out` | 300 | 全局单次执行超时（秒） |
| `dead_lock_detection` | 600 | 死锁检测阈值；0 关闭 |
| `failure_webhook_url` | 空 | 任务最终失败时的 Webhook 地址 |
| `retry.retries` | 3 | 默认失败重试次数 |
| `retry.delay` | 10 | 重试间隔（秒） |
| `retry.exponential_backoff` | true | 是否指数退避 |
| `assignment_retention_days` | 30 | 分配记录保留天数；0 永久 |
| `log_retention_days` | 30 | 持久化日志保留天数；0 永久 |
| `cleanup_interval_hours` | 6 | 清理循环间隔 |
| `cleanup_batch_size` | 1000 | 每批删除行数 |

任务上的 `--timeout`、`--retry`、`--concurrency` 会覆盖这里的默认值。

## db

```yaml
db:
  log_enabled: false
  type: MySql
  conn_str: "Server=127.0.0.1;Port=3306;Database=ranscheduler;Uid=scheduler;Pwd=change-me;Charset=utf8mb4;"
```

| 字段 | 说明 |
|---|---|
| `log_enabled` | 是否把日志写入 `scheduler_logs` |
| `type` | MySQL / SQL Server / PostgreSQL / SQLite / Oracle |
| `conn_str` | 数据库连接串，通常包含密码 |

生产环境建议使用 MySQL。连接串包含敏感信息，不要提交到仓库；数据库账号只给所需库的读写权限。

### 数据库初始化

首次启动会由引擎自动建表并应用 `schema_migrations` 中未执行的迁移。已有数据库第一次接入时，会补打基线记录；启动日志里能看到 `[Schema]` 相关行。

数据库迁移没有自动回滚脚本。升级前先做数据库备份，回滚时恢复旧数据库。

### 保留策略

`job_assignments` 每次触发写一行，`scheduler_logs` 随日志量增长。默认各保留 30 天：

- 分配记录只删除 `Completed` / `Failed` 且有完成时间的行；
- 仍在 `Pending` / `Executing` 的行不会因为时间久被清掉；
- 清理由 Leader 执行，单机模式由当前节点执行；
- 内存模式没有数据库，不启动清理循环。

## cluster

`cluster` 只在 `mode: 2` 时完整生效，但单机模式也会读取 `node_address` 作为节点监听地址。

| 字段 | 默认 | 说明 |
|---|---|---|
| `node_id` | 自动生成 | 节点唯一标识，建议显式配置 |
| `node_address` | 必填 | 节点监听地址，格式 `host:port` |
| `nodes` | 必填 | 集群所有节点地址列表 |
| `heartbeat_interval` | 5 | Worker 心跳间隔（秒） |
| `election_timeout` | 30 | Leader 租约时长（秒） |
| `node_offline_seconds` | 15 | 超过该时长没心跳视为离线 |
| `assignment_lease_seconds` | 300 | 分配租约；超时未推进的分配可能被重新投递 |
| `max_assignment_retries` | 3 | 分配最多重新投递次数 |
| `assignment_misfire_grace_seconds` | 300 | 过久未开始的触发直接置失败 |
| `grpc_call_timeout_seconds` | 10 | 节点间 gRPC 调用超时 |
| `dll_download_timeout_seconds` | 300 | Worker 下载 DLL 的超时 |
| `dll_versions_to_keep` | 5 | 每个程序集保留的最近版本数 |
| `distribution_strategy` | LeastTasks | 任务分配策略 |
| `dll_storage` | 无 | DLL 共享存储配置 |

每个节点的 `node_id` 必须不同，`nodes` 要包含所有节点。Admin 端口不用单独配置，固定为节点端口加 1000。

### dll_storage

```yaml
cluster:
  dll_storage:
    type: SharedFolder
    config:
      path: "\\\\fileserver\\ranscheduler\\dlls"
```

目前只支持 `SharedFolder`。Leader 把目录中的 DLL 发给 Worker；Worker 本地也有缓存。路径必须对引擎服务账号可读，生产环境不要使用用户临时目录。

## 数据目录与运行文件

```text
<data>/config/     配置
<data>/logs/       pid、节点日志、CLI 捕获输出
<data>/engine/     单文件版解压的引擎缓存
<data>/tmp/        Release 脚本给 CLI 用的临时目录
<data>/dll-store/  DLL 存储（如果使用相对路径）
```

- 源码运行：数据目录是仓库根目录；
- 单文件版：默认 `%USERPROFILE%\.ranscheduler`；
- Release 包：解压目录下的 `data\`，由 `rs.cmd` 设置。

## 端口

| 用途 | 默认 |
|---|---|
| 节点 gRPC | 5001 |
| Admin gRPC | 6001 |
| MySQL | 3306 |

Admin 端口 = 节点端口 + 1000。多节点时按 5001/5002/5003 递增，对应 6001/6002/6003。

## 环境变量

| 变量 | 作用 |
|---|---|
| `RANSCHEDULER_DATA_DIR` | 单文件版数据根 |
| `RANSCHEDULER_PYTHON` | Python 可执行文件 |
| `RANSCHEDULER_JAVA` | Java 可执行文件 |
| `RANSCHEDULER_GO` | Go 工具链，仅用于能力检测展示 |
| `RANSCHEDULER_HTTP_AUTH_KEYS` | HTTP 任务凭据加密密钥环，逗号分隔 |

注意：`mode`、`db`、`cluster` 只从 YAML 读取，没有环境变量覆盖。需要动态注入连接串时，用启动脚本生成临时 YAML。

## 外部任务相关配置

Python、Go、Java 任务的运行时和执行节点要求：

- Python：执行节点需要 `python`，可用 `RANSCHEDULER_PYTHON` 指定；
- Java：执行节点需要 JDK/JRE，可用 `RANSCHEDULER_JAVA` 指定；
- Go：执行预编译二进制，不要求 Go 工具链；
- 脚本、二进制、JAR 目前要求在执行节点本地存在，引擎不会自动分发；
- 节点心跳会上报运行时能力，Leader 派单时会过滤不具备能力的节点；
- AddJob 会预检，如果所有候选节点都缺所需运行时，会直接拒绝创建。

## 启动前检查

1. `mode` 和数据库配置匹配；
2. 数据库已创建，连接串可连通；
3. `cluster.nodes` 与实际地址一致，`node_id` 唯一；
4. 端口没有被占用；
5. `dll_storage` 路径可读；
6. 外部任务运行时和 artifact 在目标节点存在。

启动失败时查看：

```text
<data>/logs/<nodeId>.log
<data>/logs/<nodeId>.err
```

常见错误见 [FAQ](faq.md)。

## 修改配置后生效

引擎不会热加载 YAML。修改后重启：

```powershell
rs restart --node node-02
```

或者停止后重新 `rs start --config ...`。任务增删改不需要动 YAML，使用 `rs task` 命令。
