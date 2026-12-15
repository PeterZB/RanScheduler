# RanScheduler

> 基于 .NET 的开源 Cron 任务调度引擎。  
> 从一条内存任务开始，按需升级到数据库或分布式集群。

RanScheduler 把“定时触发、执行任务、查看结果”这三件事放在一个引擎和一条命令行里完成。它不要求你先搭一套集群，也不要求你先把任务写进 YAML。

## 适合用来做什么

- 在 Windows 或 Linux 上跑 Cron 任务，不依赖外部调度平台；
- 把已有的 HTTP 接口、DLL 方法、Python / Go / Java 程序接进统一调度；
- 从单机数据库模式平滑过渡到多节点集群，保留任务定义和执行历史；
- 需要自己掌控调度数据、日志和执行过程，而不是只调用一个云服务。

## 核心能力

| 能力 | 说明 |
|---|---|
| 三种运行模式 | 内存、单机数据库、分布式集群 |
| 多种任务类型 | Memory、HTTP、DLL、Python、Go、Java |
| Cron 调度 | 6 段 Cron 表达式，秒级触发 |
| 执行策略 | 重试、单次超时、并发限制、限定节点 |
| 可观测性 | 实时日志、任务历史、节点状态、系统指标 |
| 外部进程 | Python / Go / Java 通过独立进程执行，不污染引擎进程 |
| 集群调度 | Leader 选举、Worker 心跳、分配台账、故障转移 |

## 从这里开始

如果你只想先看它能不能跑：

1. 下载 [Release 压缩包](https://github.com/PeterZB/RanScheduler/releases)，解压后运行 `start.cmd`；
2. 执行 `rs.cmd status`，确认节点是 `Running`；
3. 执行 `rs.cmd task add --name hello --cron "0/10 * * * * ?"`；
4. 执行 `rs.cmd logs --plain --seconds 5` 看执行日志。

更完整的步骤见 [快速开始](docs/getting-started.md)。

## 文档怎么读

- 第一次接触：先看 [快速开始](docs/getting-started.md) 和 [核心概念](docs/concepts.md)；
- 日常使用：看 [CLI 命令](docs/cli.md)、[任务类型](docs/jobs.md)、[任务范例](docs/job-examples.md)、[Web 宿主集成](docs/web-hosting.md)；
- 部署到服务器：看 [配置](docs/configuration.md)、[部署](docs/deployment.md)、[运维](docs/operations.md)；
- 多节点：看 [分布式集群](docs/cluster.md)；
- 做二次开发或排障：看 [Admin API](docs/admin-api.md)、[开发与测试](docs/development.md)、[FAQ](docs/faq.md)。

## 项目状态

当前开源版本为 `0.2.2`，接口仍处于 `0.x` 阶段，升级前建议阅读对应版本的发布说明。许可证为 LGPL-3.0-or-later，详见 [安全与许可](docs/security-license.md)。
