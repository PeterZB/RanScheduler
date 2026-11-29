# 脱离数据库实现分布式调度的可行性调研

> **决策记录（2026-11-28）**：经过评估，**暂不采用 Raft / 外部协调组件方案**，
> 维持现有"MySQL 行锁 + 心跳表 + 任务台账"的分布式实现。本文保留为后续调研参考，
> 不代表当前路线；Raft 专项实现方案已丢弃。

> 背景：当前 RanScheduler 的分布式协调（选主、成员心跳、任务派单台账）全部依赖 MySQL，
> 与业务任务数据混在同一个库里；任务量上来后 DB 压力大、故障爆炸半径也大。
> 本文调研"不用数据库做协调"的可行路线，并给出适合本仓库的演进方案。
>
> 相关：[CLUSTER_TESTING.md](./CLUSTER_TESTING.md)（集群回归）、
> [LOCAL_CLUSTER_TEST.md](./LOCAL_CLUSTER_TEST.md)（本机 3 节点验证方案）。

---

## 0. 结论摘要（TL;DR）

1. **"完全不依赖数据库"是可以做到的，但不是"没有依赖"，而是把依赖从 MySQL 换成
   etcd / NATS / Consul / Redis / Kubernetes 这类协调组件。**
2. 只是"降低数据库压力 + 不让协调数据混在业务库里"，**不需要换架构**：
   拆分协调库、减少心跳/派单轮询/台账写入，通常能去掉 70%–90% 的 DB 写压力，
   投入最小、风险最低，建议先做。
3. 要从**架构上**把 DB 移出调度热路径，本仓库最匹配的是：
   - **etcd**：选主/租约/成员 watch 语义最接近现有 `cluster_leader_lock + cluster_nodes`，
     且强一致；用现有 gRPC 做任务下发；DB 只保留任务定义与异步审计。
   - **NATS JetStream**：如果还想同时得到"可持久化工作队列 + 重放 + 事件驱动"，
     可以用 JetStream KV（CAS/TTL/watch）做租约、WorkQueue stream 做派单。
4. **不推荐**：
   - Redis Redlock 作为唯一正确性来源（故障切换/时钟场景有争议，见参考 6/7）；
   - 共享目录/文件锁（SMB 缓存与锁语义不可靠）；
   - 为了省一个外部组件自己手写 Raft（工程量和正确性风险都远超收益）。
5. 真正的关键不是"存哪里"，而是保留这三条不变量：
   **同一时刻只有一个 Leader（带 fencing token）、每个 firing 至少执行一次且可幂等去重、
   任务定义不丢**。选型必须逐条对照这三条。

---

## 1. 现状：数据库在分布式链路里承担了什么

| 职责 | 当前实现 | 表 | 典型频率 |
|---|---|---|---|
| 选主/租约 | `LeaderElection`（行锁 + `expires_at` + `epoch`） | `cluster_leader_lock` | 选举定时器 10s 轮的查询/续约 |
| 成员心跳 | Worker→Leader gRPC，Leader 写 DB；失败回退 DB 心跳 | `cluster_nodes` | Worker 每 **5s** 一次 |
| 任务下发 | Leader 写台账行，Worker 每 **2s** 轮询认领 | `job_assignments` | 每 firing 1 插 + 2 更新 |
| 任务定义同步 | Worker 每 **30s** 查 DB 增量；Leader 扫描 DB 到期任务 | `RanTimeJob` | 1s（busy）/5s（idle）扫描 |
| 故障恢复 | 健康检查每 **5s** 载入未完成台账并重投/判失败 | `job_assignments` | O(未完成行数) |
| 审计/历史 | 台账、任务执行日志 | `job_assignments`、`RunningLog` | 每次执行 |
| 业务数据 | 任务定义、HTTP 配置/认证、API 鉴权 | `RanTimeJob`、`http_job_configs`… | 低频 CRUD |

### 1.1 写放大与混合部署问题

- 每 **一个 firing** 至少 3 次写：插入 assignment → Worker 认领更新 → 完成更新；
  再加状态上报/重投/失败，实际可能 3–5 次写。
- N 个 Worker 每 5s 各写一次心跳（Leader 代写），成员越多写入越多。
- 健康检查每 5s 把未完成台账整批读进内存，历史行多时会明显拖慢（我们线上就见过
  2.5 万行的 `job_assignments` 让恢复扫描变成负担）。
- 所有协调表与业务表在同一个 `ran` 库：**数据库一抖动，选主、派单、任务查询同时不可用**，
  也没法单独给协调库做小规格/独立运维。

粗略估算（3 节点、J 个任务、每秒 F 个 firing）：

```
心跳写：        ≈ 2 次 / 5s         （2 个 Worker）
认领轮询读：    ≈ 2 次 / 2s × 2     （每 Worker 2 次查询）
扫描读：        ≈ 1 次 / 1s（busy）
台账写：        ≈ 3 × F /s
健康检查读：    全量未完成台账 / 5s
```

F=10 时只有 ~30 写/s，F=300 时就是 ~900 写/s，叠加轮询/扫描，单库很容易成为瓶颈。

---

## 2. 选型对比

| 方案 | 协调原语（选主/成员） | 派单方式 | 新增组件 | 仍需 DB？ | 一致性 | 运维/Windows | 结论 |
|---|---|---|---|---|---|---|---|
| A. 保留 MySQL，拆分+减写 | DB 行锁/租约（现状） | gRPC 推送 + 台账异步化 | 无 | 是（但可独立库） | 强（单库事务） | 最低 | **先做，收益/风险比最高** |
| B. etcd | Lease + Election + Watch | gRPC 推送 | etcd 集群（3 节点） | 只留任务定义/历史 | 强（Raft） | 中（Windows 可跑） | **去 DB 协调首选** |
| C. NATS JetStream | KV CAS/TTL + Watch | WorkQueue stream + ack | NATS 集群（3 节点） | 可做到否（历史进 stream） | 强（Raft，JetStream） | 中 | **需要队列/重放时首选** |
| D. Consul | Session + KV lock + 服务发现 | gRPC 推送 | Consul 集群 | 可留业务库 | 强（Raft） | 中 | etcd 的备选，偏重 |
| E. Redis | `SET NX PX` / Streams | Streams / gRPC | Redis（Sentinel/Cluster） | 可留业务库 | 弱于 Raft（failover/时钟争议） | 低 | 仅缓存/队列，不做唯一正确性来源 |
| F. Kubernetes Lease | `coordination.k8s.io/v1 Lease` | K8s Job/CronJob 或 gRPC | K8s 集群 | 可留业务库 | 强（API server/etcd） | 高（当前是 Windows 裸机） | 容器化后再考虑 |
| G. 内嵌 Raft 库 | 自己集成共识 | gRPC | 无（库） | 可做到否 | 取决于实现 | 极高（工程/正确性） | 不建议 |
| H. 共享目录锁/静态 Leader | 文件锁/固定角色 | gRPC | 无 | 否 | 弱 | 低 | 只适合测试，不用于生产 |
| I. 换 Quartz/Hangfire 等 | 其内置 cluster/lock | 其存储/队列 | 视实现 | Quartz 仍可落库；Hangfire 可 Redis | 中 | 中 | 迁移成本大于收益，除非重做调度 |

参考依据：
- etcd 的 lease/election/watch 并发原语（[etcd concurrency API](https://etcd.io/docs/v3.5/dev-guide/api_concurrency_reference_v3/)），
  .NET 社区客户端 [dotnet-etcd](https://github.com/shubhamranjan/dotnet-etcd)；
- NATS JetStream KV 的 CAS/revision/TTL/watch（[NATS Key-Value Store](https://docs.nats.io/learn/key-value/)）；
- Kubernetes Lease 资源与 C# `LeaderElector`
  （[Leases](https://kubernetes.io/docs/concepts/architecture/leases/)、
  [k8s.LeaderElection.LeaderElector](https://kubernetes-client.github.io/csharp/api/k8s.LeaderElection.LeaderElector.html)）；
- Consul 的 session/leader election（[Consul application leader election](https://developer.hashicorp.com/consul/docs/v1.22.x/automate/application-leader-election)）；
- Quartz.NET 把"外部租约/外部 Leader Election"做成正式用法，并用 Redis 锁替换数据库行锁
  （[External leader election](https://www.quartz-scheduler.net/documentation/quartz-4.x/how-tos/external-leader.html)、
  [Redis Lock Handler](https://www.quartz-scheduler.net/documentation/quartz-3.x/packages/redis.html)）；
- Redis 锁的正确性争议：[Redlock  rebuttal](https://antirez.com/news/101)、
  [How to do distributed locking](https://martin.kleppmann.com/2016/02/08/how-to-do-distributed-locking.html)。

---

## 3. 方案 B：etcd 作为协调面（推荐用于"去 DB 协调"）

### 3.1 职责切分

```
┌──────────────┐    Lease/Election/Watch      ┌──────────────┐
│  Worker/Leader│ ───────────────────────────► │    etcd      │
│  (RanScheduler)│ ◄─────────────────────────── │ (3 节点 Raft)│
└──────┬───────┘         成员/租约/epoch         └──────────────┘
       │ 现有 Cluster gRPC（派单、结果、Dll 传输）
       ▼
┌──────────────┐
│  Worker 节点  │
└──────────────┘
       │ 异步审计（可选）
       ▼
┌──────────────┐
│ 业务 DB       │  任务定义 + 执行历史（与协调分离）
└──────────────┘
```

- **选主**：etcd `Election`/`Lease`（TTL 15–30s）。租约 ID + etcd revision 作为 fencing token；
  Worker 只接受来自"当前租约持有者"的派单，旧 Leader 在租约过期后无法再写。
- **成员**：`/ranscheduler/nodes/<nodeId>` 带 lease TTL，心跳只需 keep-alive；Leader watch 变化，
  不再每 5s 写 `cluster_nodes`。
- **派单**：Leader 选中 Worker 后直接调现有 gRPC（新增 `ExecuteAssignment`/结果回报），
  不再每 2s 轮询 `job_assignments`；幂等键 `(jobId, firingTime)`。
- **故障恢复**：Leader 租约过期 → 新 Leader 产生 → 新 epoch；未完成派单通过 gRPC ack/重投，
  或写一个可选的轻量 WAL（etcd 不适合存大历史）。
- **任务定义**：短期继续放业务 DB（但**独立库/独立实例**，只做低频 CRUD）；
  中长期可把"小体积任务元数据"放 etcd KV，让 Worker watch，历史仍写 DB/对象存储。
- **Dll 分发**：保持现有 SharedFolder/gRPC，不动。

### 3.2 优点 / 风险

优点：强一致、原语最贴合现状、watch 替代轮询、DB 从热路径消失、协调数据独立。
风险：新增 etcd 运维（3 节点、TLS、备份、quota/compact）；.NET 客户端需评估维护活跃度
（`dotnet-etcd` 是社区项目，也可直接封装 etcd gRPC API）；etcd 不适合大历史/高频大 value。

---

## 4. 方案 C：NATS JetStream（需要队列/重放时推荐）

- **协调**：JetStream KV bucket 存 `leader`/`nodes/*`，用 revision 做 CAS（`create`/`update`）、
  用 key TTL 做过期（[NATS KV](https://docs.nats.io/learn/key-value/)）。
- **派单**：一个 `Fireings` WorkQueue stream；Leader 发布 firing 消息，Worker 用 pull consumer
  拉取并 ack；ack 超时自动重投（at-least-once），配合 `(jobId, firingTime)` 去重。
- **任务定义**：KV 或独立 stream；历史可留在 stream（带 retention）或异步写业务 DB/对象存储。
- 优点：一套组件同时解决"协调 + 队列 + 重放 + 事件"，比 etcd+gRPC 更事件驱动；
  .NET 官方客户端成熟，Windows 服务可跑。
- 风险：不是原生 exactly-once，需要幂等；NATS 集群（3 节点）+ JetStream 存储的运维；
  与现有 gRPC 派单逻辑需要二选一/并存。

---

## 5. 方案 A：不换组件，先把 DB 压力砍下来（建议先做）

这部分和"去 DB"不冲突，做完再决定是否引入 etcd/NATS，投入产出最高：

1. **拆库**：`ranscheduler_coord`（leader lock / nodes / assignments）独立于业务库 `ran`，
   可以给协调库更小的实例、独立备份/权限，业务库不再被协调写放大拖累。
2. **心跳不再写 DB**：Leader 内存维护 `node -> lastHeartbeat`（gRPC 心跳已存在），
   每 30–60s 才快照一次 `cluster_nodes`（或只做展示缓存）。
3. **派单推送替代轮询**：Leader 直接 gRPC 派给 Worker，Worker ack/结果回传；
   `job_assignments` 只做异步审计/重试兜底（批量写、可关）。
4. **健康检查增量化**：按键集/时间窗口扫描，不要每 5s 全量载入未完成台账；
   对"已终态"行加过滤（仓库已在 `ClusterEngine.RecoverAssignmentsAsync` 做过一部分）。
5. **任务同步推送**：Leader 把任务变更通过 gRPC 推给 Worker，替代 Worker 每 30s 查 DB；
   DB 只在任务 CRUD 时读写。
6. **选主续约降频/合并查询**：续约周期 10s 一次即可，减少额外 `GetCurrentEpoch` 查询。
7. **索引与保留策略**：`job_assignments` 按 firing 的唯一键/时间索引、终态行定期清理，
   避免历史行拖慢恢复扫描。

预期：DB 热路径写下降 70%–90%，同时保留现有正确性语义；适合先做 2–4 周验证收益。

---

## 6. 不推荐方案的原因

- **Redis 单靠 Redlock**：Redis 主从切换/网络分区/时钟场景下锁的安全性有公开争议
  （[参考 6/7](https://martin.kleppmann.com/2016/02/08/how-to-do-distributed-locking.html)）。
  如果只是做缓存/队列，可以；作为唯一 Leader 判定来源不行。若一定要用，必须配 fencing token +
  幂等执行，并接受极端场景下短暂双 Leader。
- **共享目录文件锁**：SMB/NFS 的缓存、锁租约、时钟问题不可控；只适合本机测试。
- **自己实现 Raft**：共识算法正确性（选举、日志复制、成员变更、快照）极易出错；
  C# 生态里可用的库（如 [Raft.Net](https://github.com/hhblaze/Raft.Net)）活跃度/生产验证需自行评估，
  不值得为此重写。
- **Kubernetes**：如果未来容器化，`Lease + CronJob/Job` 是最省事的；但当前是 Windows 裸机，
  引入 K8s 的成本高于收益。
- **换 Quartz/Hangfire 重做调度**：Quartz 集群通常仍要数据库（可用 Redis 锁替换行锁，
  见参考 4），Hangfire 也要持久化存储；迁移现有 Dll/Http/CLI/API 的成本很大，
  除非同时要重做调度模型。

---

## 7. 落地路线（建议按阶段）

### 阶段 1：基线测量 + DB 减写（1–2 周，低风险）

- 写一个压测脚本：N 个任务、固定 firing 频率，记录 MySQL QPS、慢查询、`job_assignments` 增长；
- 拆协调库/表；实现"心跳内存化 + 周期快照"、"gRPC 派单 + 异步台账"；
- 复跑现有集群回归（`test-cluster-regression.ps1`、`test-failover.ps1`）与 mock E2E；
- 验收：同负载下 DB 写 QPS 下降 ≥70%，故障转移行为不变。

### 阶段 2：协调层抽象（1 周）

引入接口，把 DB 实现包起来，便于后续替换：

```csharp
public interface ICoordinationStore
{
    Task<LeaseToken?> TryAcquireLeaderAsync(string nodeId, TimeSpan ttl);
    Task<long> RenewLeaderAsync(string nodeId, LeaseToken token);   // 返回 epoch
    Task ReleaseLeaderAsync(string nodeId, LeaseToken token);
    Task<string?> GetLeaderAsync();
    Task RegisterNodeAsync(string nodeId, string address, TimeSpan ttl);
    Task<IReadOnlyCollection<ClusterMember>> GetMembersAsync();
    IAsyncEnumerable<ClusterMember> WatchMembersAsync(CancellationToken ct);
}

public interface IAssignmentTransport
{
    Task DispatchAsync(AssignmentEnvelope envelope, CancellationToken ct); // 带 fencing token
    IAsyncEnumerable<AssignmentEnvelope> ReceiveAsync(CancellationToken ct);
    Task AckAsync(string assignmentId, AssignmentResult result);
}
```

`LeaderElection`/`ClusterNode`/`JobDistributor` 保留为适配器，`ClusterEngine` 的调度逻辑不变。

### 阶段 3：etcd 或 NATS PoC（2–4 周）

- 本机/dev 起 3 节点 etcd（或 NATS JetStream）；
- 实现 `EtcdCoordinationStore`（或 `JetStreamCoordinationStore`），先用 feature flag
  `cluster.coordination.provider=db|etcd|nats` 双跑；
- 派单切换为 gRPC/队列，关闭 `job_assignments` 热路径写（保留异步审计）；
- 用本机 3 节点方案复跑：稳态、Http/Dll、杀 Leader、重启恢复、网络慢（tc/防火墙可另测）；
- 验收指标：
  - 杀 Leader 后只有新 Leader 能派单（fencing 生效）；
  - 同一 `(jobId, firingTime)` 不重复执行（幂等键命中）；
  - 调度热路径 0 次业务 DB 写；
  - 故障转移 ≤ 租约 TTL + 选举超时；
  - DB 只承担任务定义 CRUD + 异步历史。

### 阶段 4：选型决策

- 只需要"去 DB 协调"：选 **etcd**（语义最接近、最小改动）；
- 同时想要"事件/队列/重放/多消费者"：选 **NATS JetStream**；
- 未来上 K8s：优先用 **Lease + CronJob/Job**；
- Redis 仅作为缓存/可选队列，不做唯一一致性来源。

---

## 8. 必须保留的正确性约束（任何方案都要满足）

1. **单 Leader + fencing**：租约/epoch/lease ID 必须随派单传给 Worker；旧 Leader 的派单被拒绝。
2. **at-least-once + 幂等**：firing 唯一键 `(job_id, firing_time)`；Worker 侧去重表/内存窗口；
   ack 丢失后重投不会重复执行。
3. **任务定义持久化**：etcd KV/独立 DB/object storage；不能只放内存。
4. **历史可审计**：执行结果异步写 DB/对象存储；协调存储不承担大历史。
5. **时钟**：所有租约按单调时间/服务端 TTL，不依赖节点墙钟一致。
6. **可观测性**：租约续约失败、重投次数、重复执行数、DB QPS 都要有指标。
7. **回滚**：feature flag 能切回 DB 协调；切换期间不丢 firing。

---

## 9. 参考

1. etcd concurrency API（lease/election/watch）：https://etcd.io/docs/v3.5/dev-guide/api_concurrency_reference_v3/
2. dotnet-etcd 客户端：https://github.com/shubhamranjan/dotnet-etcd
3. NATS JetStream Key-Value（CAS/revision/TTL/watch）：https://docs.nats.io/learn/key-value/
4. Quartz.NET External Leader Election / Redis Lock Handler：
   https://www.quartz-scheduler.net/documentation/quartz-4.x/how-tos/external-leader.html ，
   https://www.quartz-scheduler.net/documentation/quartz-3.x/packages/redis.html
5. Kubernetes Lease / C# LeaderElector：
   https://kubernetes.io/docs/concepts/architecture/leases/ ，
   https://kubernetes-client.github.io/csharp/api/k8s.LeaderElection.LeaderElector.html
6. Consul sessions / leader election：
   https://developer.hashicorp.com/consul/docs/v1.22.x/automate/application-leader-election
7. Redis 分布式锁争议：
   https://martin.kleppmann.com/2016/02/08/how-to-do-distributed-locking.html ，
   https://antirez.com/news/101
8. Raft.Net（仅作内嵌 Raft 选项示例，需评估维护状态）：https://github.com/hhblaze/Raft.Net
