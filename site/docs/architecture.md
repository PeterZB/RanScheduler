# 架构与执行流程

这一页把引擎内部拆开看。使用 CLI 的人不必先读，但排查“任务为什么没跑”“为什么换节点”时会用到。

## 分层

```text
管理入口
  rs CLI（Ink / Commander 风格命令）
      │ Admin gRPC（节点端口 + 1000）
      ▼
引擎
  SchedulerEngine（Memory / Single）
  ClusterEngine（Distributed）
      │
      ├─ 调度循环：Cron → firing
      ├─ JobExecutorDispatcher：选择执行器、重试
      ├─ TaskSupervisor：并发、超时、取消
      └─ JobReader / JobSyncService：从内存或数据库取任务
      │
      ▼
执行器
  Memory / HTTP / DLL / Python / Go / Java
      │
      ▼
存储与外部系统
  MySQL / SQLite / SQL Server / PostgreSQL / Oracle
  DLL store / Python 脚本 / Go 二进制 / JAR
```

单机模式和集群模式共享调度、执行器和任务定义，差别在“触发由谁产生、分配由谁领取”。

## 调度循环

Memory 和 Single 模式使用本地时间轮：

1. 扫描近期到期的任务；
2. 到点后进入 `JobExecutorDispatcher`；
3. 由 `TaskSupervisor` 控制并发和超时；
4. 执行结果写日志；数据库模式还会写 assignment 历史。

集群模式下，所有节点仍会启动本地时间轮，用于各自的 Memory 任务；数据库任务由 Leader 统一扫描和分配。

## 执行管线

`JobExecutorDispatcher` 负责一次完整执行，包括：

- 根据 `JobSourceType` 选择执行器；
- 按 `JobRetry` 驱动重试；
- 把 TaskSupervisor 的取消令牌传给执行器；
- 区分“执行失败”“超时”“被放弃但仍在运行”；
- 一次性任务完成后把状态写为 `Completed`。

`ExternalJobExecutor` 是一个执行器，不把 Python/Java 加载进 .NET，而是启动进程并读取 request/result 文件。这样外部运行时的问题不会变成引擎进程的问题。

## 集群协调

集群没有引入 Raft 或外部协调服务，使用数据库做三件事：

1. **Leader 租约**：`cluster_leader_lock` 记录当前 Leader、过期时间和 epoch；
2. **节点注册与心跳**：`cluster_nodes` 记录节点地址、角色、心跳、任务数和运行时能力；
3. **分配台账**：`job_assignments` 每次触发一行，Worker 认领后执行，结果回写。

Leader 失效时，租约过期，新节点用 epoch 抢占。旧 Leader 即使恢复，也必须先确认租约，否则不能继续派单。这个设计降低了组件数量，但也意味着数据库是集群的强依赖。

## 任务分配

```text
Leader 扫描到期任务
  → 选择可用节点（AllowedNodes + 运行时能力）
  → 写入 assignment
  → Worker 条件更新为 Executing
  → 执行并回写 Completed / Failed
```

分配策略在 `cluster.distribution_strategy` 配置。`LeastTasks` 会优先选任务数最少的节点，并在并列时轮询，避免所有短任务都落到同一个节点。

## 数据模型

| 表 | 关键内容 |
|---|---|
| `RanTimeJob` | 任务定义、Cron、类型、状态、下次触发时间、执行策略 |
| `job_assignments` | job_id、firing_time、node_id、状态、结果、重试次数、epoch |
| `cluster_nodes` | 节点 id/地址/角色/状态/心跳/任务数/metrics |
| `cluster_leader_lock` | Leader、租约过期时间、epoch |
| `scheduler_logs` | 可选的持久化日志 |
| `schema_migrations` | 迁移版本记录 |

数据库 schema 由启动迁移维护。新增表/列必须带迁移版本，不能只依赖 CodeFirst 兜底。

## Admin gRPC 的位置

Admin 服务和调度循环在同一个引擎进程里，但它是独立 gRPC 服务。CLI 的所有操作都走 Admin：

- 查询状态、任务、历史、日志；
- 添加/修改/删除/触发任务；
- 停止引擎；
- 查询 DLL 存储。

Admin 端口固定为节点端口 + 1000。Admin 没有认证/TLS，这是部署时必须自己处理的边界。

## 为什么这样设计

- 组件少：只要有一个数据库，就能做多节点调度；
- 容易观测：任务、分配、节点都在 SQL 表里，排查不依赖黑盒；
- 外部语言隔离：Java/Python/Go 进程与引擎分开，升级语言运行时不需要重编引擎；
- CLI 可远程：Admin gRPC 让本机 CLI 可以管理另一台机器上的引擎；
- 可替换存储：DLL、日志和数据库都有明确的抽象边界。

代价也要清楚：数据库不可用会影响集群；外部 artifact 需要自己分发；任务不是严格 exactly-once；Admin 端口不能直接暴露公网。
