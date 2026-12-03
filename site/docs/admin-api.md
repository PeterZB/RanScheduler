# Admin API

Admin gRPC 是 CLI 和引擎之间的接口。所有模式都会启动 Admin 服务，默认端口为节点端口 + 1000。

Proto 定义在仓库：

```text
RanScheduler.Core/Proto/admin.proto
```

## 连接方式

```text
host: 节点所在机器
port: 节点端口 + 1000
传输: 明文 gRPC（Insecure）
```

例如节点在 `localhost:5001`，Admin 在 `localhost:6001`。

CLI 会自动读取 pid/config 记录并找到 Admin 端口，一般不需要手动指定。需要直接调用时可以用：

```bash
grpcurl -plaintext localhost:6001 ranscheduler.admin.AdminService/GetStatus
```

## RPC 一览

| RPC | 用途 |
|---|---|
| `GetStatus` | 节点状态、运行任务数、执行计数、运行时能力 |
| `StopEngine` | 优雅停止引擎 |
| `GetNodes` | 集群节点列表 |
| `GetNodeDetails` | 单个节点详情和执行统计 |
| `GetJobs` | 任务列表（包括 Inactive / Completed） |
| `GetJobHistory` | 最近执行记录 |
| `StreamLogs` | 实时日志流 |
| `GetSystemMetrics` | CPU、内存、线程数、执行总数 |
| `TriggerJob` | 手动触发一个任务 |
| `AddJob` | 创建任务 |
| `UpdateJob` | 修改任务或启停 |
| `RemoveJob` | 删除任务 |
| `GetStorageInfo` | DLL 存储类型、路径、是否存在 |

## 创建任务

`AddJobRequest` 的关键字段：

| 字段 | 说明 |
|---|---|
| `job_type` | `Memory`、`Dll`、`Http`、`PythonScript`、`Go`、`Java` |
| `name` / `cron` | 必填 |
| `assembly_name` / `handler_name` | DLL 使用 |
| `artifact_path` | Python/Go/Java 使用 |
| `handler_name` | Python 函数或 Java 主类 |
| `runtime_args` | 外部任务参数 JSON，会写入 `JobData` |
| `http_url` / `http_method` / ... | HTTP 使用 |
| `allowed_nodes` | 逗号分隔 |
| `max_retry` | 重试次数 |
| `timeout_seconds` | 单次超时 |
| `concurrency_policy` | 0 允许重叠，1 禁止重叠 |
| `run_type` | 0 Once，1 Cron |

外部任务还要求候选节点具备对应运行时，否则返回失败。

## 修改任务

`UpdateJobRequest` 只有一个 `job_id` 和一个 `patch_json`，只更新 JSON 中出现的字段：

```json
{
  "cron": "0 0/5 * * * ?",
  "retry": 2,
  "timeout": 60,
  "nodes": "node-02,node-03",
  "args": "{\"env\":\"test\"}",
  "active": false
}
```

字段映射：

| JSON key | 效果 |
|---|---|
| `name` / `cron` / `description` | 修改基础信息 |
| `retry` | 重试次数 |
| `nodes` | `AllowedNodes` |
| `artifact_path` | 外部任务脚本/二进制/JAR 路径 |
| `handler` | 外部任务入口 |
| `args` | 外部任务参数 |
| `timeout` | 单次超时 |
| `concurrency` | 0 allow / 1 forbid |
| `active` | true 启用，false 暂停 |
| `run_type` | 0 Once / 1 Cron |

`UpdateJob` 保留原 JobId 和执行历史，会更新 `UpdatedAt` 和版本号，让 Worker 增量同步。

## 日志流

`StreamLogs` 的请求字段：

```text
node_id
log_level
tail_lines
log_type    All / System / Job
job_id      0 表示不过滤
```

返回的 `LogEntry` 包含：

```text
timestamp / timestamp_ms
level
message
node_id / job_id
sequence
log_type
```

客户端应该用 `sequence` 判断是否收到过，而不是比较当前缓冲区条数；缓冲区满了以后旧日志会被丢弃。

CLI 的 `rs logs --job` 同时做服务端过滤和客户端兜底，兼容不支持 `job_id` 的旧引擎。

## 运行时能力

`GetStatus` 返回：

```json
{
  "node_id": "node-01",
  "node_role": "Leader",
  "engine_state": "Running",
  "total_jobs": 2,
  "executed_jobs": 3,
  "total_executions": 48,
  "runtimes": [
    {"name": "python", "available": true, "version": "Python 3.14.8"},
    {"name": "java", "available": false, "error": "..."},
    {"name": "go", "available": true, "version": "binary mode"}
  ]
}
```

`executed_jobs` 是本进程执行过的不同任务数，`total_executions` 是累计执行次数。`total_jobs` 是当前活跃任务数。

## 安全边界

Admin gRPC **没有认证，也没有 TLS**。任何能连到 Admin 端口的人都可以：

- 查看任务、日志和节点信息；
- 添加、修改、删除和触发任务；
- 停止引擎。

因此不要直接把 5001/6001 暴露到公网。生产环境应该：

- 只监听内网或本机；
- 用防火墙限制来源；
- 通过 SSH 隧道或受控跳板访问；
- 不把 Admin 端口写进公开的反向代理规则。

需要跨公网管理时，应该加一层带认证的网关，而不是直接暴露 gRPC。

## 版本兼容

Admin proto 会随引擎版本增加字段。旧 CLI 连新引擎通常仍能工作，新 CLI 连旧引擎时新字段会是默认值。涉及任务创建这种契约变化时，先升级 CLI 再升级引擎，或同时升级。
