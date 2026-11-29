# 文档索引

> 这里是仓库文档的入口，面向使用与部署开源引擎、宿主与 CLI 的读者。

## 按目标找

| 我想… | 看这里 |
|---|---|
| 从零启动整套系统 | [startup.md](startup.md)（MySQL / 引擎 / CLI） |
| 安装 CLI、用 `rs` 操作 | [cli-usage.md](cli-usage.md) |
| 跑 CLI 单元测试 / mock-gRPC E2E / 真引擎回归 | [CLI_TESTING.md](CLI_TESTING.md) |
| 了解三种模式与配置项 | [deployment/configuration-guide.md](deployment/configuration-guide.md) |
| 搭多节点集群做验证 | [CLUSTER_TESTING.md](CLUSTER_TESTING.md) |
| 只有一台 Windows 机器，做本机 3 节点集群测试 | [LOCAL_CLUSTER_TEST.md](LOCAL_CLUSTER_TEST.md) |
| 评估"不用数据库做分布式协调"（etcd/NATS/Redis 等） | [DISTRIBUTED_COORDINATION_RESEARCH.md](DISTRIBUTED_COORDINATION_RESEARCH.md)（调研记录；当前仍使用 DB 协调，方案暂不采用） |
| 看架构与执行流程 | [architecture/](architecture/)：系统架构、分布式设计、任务执行、数据库结构 |
| 备份/升级/故障排查 | [operations/runbook.md](operations/runbook.md) |
| 用 Docker 起引擎 + MySQL | [../deploy/README.md](../deploy/README.md) |
| 了解许可证与合规 | [licensing.md](licensing.md) |

## 文档约定

- 引擎、宿主与 CLI 的文档随代码更新；示例里的口令一律是占位符。
- 仓库只包含开源部分：本地工作区里的其他目录不随仓库分发，本文档也不描述它们。
- 开发过程记录（修复日志、验证清单、路线图）属于维护者本地资料，不进本仓库。
- 规范入口：`README.md`（项目总览）、`docs/cli-usage.md`（CLI）、`deploy/README.md`（Docker）、
  `docs/operations/runbook.md`（运维）、`CONTRIBUTING.md`（贡献）。

## 维护

- 新增文档请在上面的表里登记；删除/改名时同步修正链接。
- 脚本入口见仓库根 `scripts/`，文档与脚本中的命令必须保持一致。
