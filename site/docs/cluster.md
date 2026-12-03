# 分布式集群

集群模式使用数据库做协调，不依赖 Raft、etcd 或消息中间件。理解这一点很重要：数据库既是元数据存储，也是 Leader 选举和任务分配的共同事实来源。

## 角色

| 角色 | 职责 |
|---|---|
| Leader | 获取数据库租约、扫描触发、选择 Worker、写 assignment |
| Worker | 领取 assignment、执行任务、上报心跳和结果 |

集群里所有节点都会注册到 `cluster_nodes`，但只有一个节点持有有效的 Leader 租约。其他节点是 Worker；Leader 本身也可以执行任务。

Leader 失效后，租约到期，其他节点会尝试抢占并产生新的 epoch。epoch 用于防止旧 Leader 在失去租约后继续写入分配。

## 任务怎么被分到节点

1. Leader 的调度循环发现 Cron 到期；
2. Leader 创建一个 `job_assignments` 行，记录 job、触发时间、目标节点；
3. Worker 轮询属于自己的 `Assigned` 行；
4. Worker 用当前 epoch 条件更新为 `Executing`，防止重复领取；
5. 执行完成后写 `Completed` 或 `Failed`；
6. 超时或失联的分配由恢复策略重新投放或终止。

所以同一套任务定义可以在多个节点之间移动，但执行历史仍然留在一张表里。

## 分配策略

```yaml
cluster:
  distribution_strategy: LeastTasks
```

| 策略 | 适用场景 |
|---|---|
| `LeastTasks` | 默认。选当前执行任务最少的节点；任务数相同时轮询，避免全压一个节点 |
| `RoundRobin` | 节点性能接近，简单均匀 |
| `ConsistentHash` | 希望同一 Job 尽量固定在同一节点 |
| `Random` | 简单场景，不追求稳定分布 |

`LeastTasks` 的轮询只负责打破平局。任务很短时，心跳来不及反映负载，如果没有轮询，所有平局都会落到同一个节点。

## 节点限制

```powershell
rs task add ... --nodes node-02,node-03
```

`--nodes` 只限制执行节点，不限制任务能被哪些节点看到。Leader 派单时会过滤掉不在列表里的节点。

如果指定的节点全部离线，这次触发会保留到下一次健康检查，而不是直接报任务失败。

## 运行时能力

节点心跳会带 Python / Java / Go 能力。Leader 派单时会同时检查：

```text
AllowedNodes 匹配
且
目标节点具备任务所需运行时
```

因此：

- 没有 Java 的节点不会接到 Java 任务；
- 没有 Python 的节点不会接到 Python 任务；
- Go 任务只要求可执行二进制，未装 Go 工具链也可以运行，显示为 `Go binary mode`；
- AddJob 会预检，所有候选节点都缺运行时则直接拒绝创建；
- 旧节点没有能力字段时按“未知”放行，避免升级过程中任务全部卡住。

`rs monitor` 的节点详情能看到能力；`rs status` 不显示。

## 心跳和离线

Worker 定期发送心跳，Leader 把心跳时间和运行时能力写入 `cluster_nodes`。

超过 `node_offline_seconds` 没有心跳的节点会被视为离线。离线节点的分配会被恢复策略处理，不会永远停在 `Assigned`。

如果节点恢复并重新注册，状态会写回 Online。节点重新上线后，Worker 会重新同步任务定义。

## 单机三节点测试

仓库提供了本机三节点脚本，适合在没有多台机器时验证选主和分配：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/start-cluster.ps1 `
  -MySqlPassword "<password>" -NoSeedDemo

rs status
```

默认端口：

```text
节点:  5001 / 5002 / 5003
Admin: 6001 / 6002 / 6003
```

脚本会把真实密码注入到 `logs/run-config/` 下的临时配置副本，不改仓库里的 YAML。停止：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/stop-cluster.ps1
```

更完整的操作步骤见仓库里的 `docs/CLUSTER_TESTING.md` 和 `docs/LOCAL_CLUSTER_TEST.md`。

## 典型故障

**所有任务都堆在一个节点**

先看 `distribution_strategy` 和每个节点的 `TaskCount`。如果任务非常短，TaskCount 在心跳周期内可能一直是 0；LeastTasks 依靠轮询打破平局，版本太旧时可能没有这个行为。

**节点显示 Offline**

看节点进程、心跳日志和数据库里 `cluster_nodes.last_heartbeat`。机器时间偏差、数据库连接中断和端口不通都会造成同样现象。

**Leader 频繁切换**

通常是 `election_timeout` 太短，或数据库延迟抖动。先把 `election_timeout` 调大，确认 MySQL 稳定后再缩容。

**某个任务一直 Pending**

检查目标节点是否在线、`AllowedNodes` 是否写错、所需运行时是否可用，以及 assignment 的 epoch 是否已经过期。

## 集群的边界

- 数据库是协调核心。数据库不可用时，调度和故障转移都会受影响。
- 外部任务的 Python 脚本、Go 二进制、Java JAR 目前要求在各执行节点本地存在，没有自动分发。
- 任务执行不是严格 exactly-once。恢复和重试可能重复投递，任务需要自己做幂等。
- Leader 也是 Worker，不要把“Leader 不执行任务”当成设计前提。
