# RanScheduler

[![License](https://img.shields.io/badge/License-LGPL--3.0--or--later-blue.svg)](LICENSE)

[简体中文](README.md) | [English](README.en.md)

RanScheduler 是一个基于 .NET 的 Cron 任务调度引擎，自带命令行 `rs`：启动、加任务、看状态、看日志、监控，全在终端里完成。

- 三种模式：内存 / 单机数据库 / 多节点集群
- 任务类型：Memory、HTTP、DLL、Python、Go、Java
- CLI + Admin gRPC，适合本机开发、单机部署和分布式调度

---

## 一分钟上手

### 方式 A：使用单文件 `rs.exe`（推荐）

如果你已经拿到打包好的 `rs.exe`，放到任意目录即可，**目标机不需要 .NET SDK、Node.js 或数据库**：

```powershell
.\rs.exe start                 # 默认内存模式，直接启动
.\rs.exe task add --name hello --cron "0/10 * * * * ?"
.\rs.exe status
.\rs.exe monitor
```

### 方式 B：从源码打包单文件

需要 .NET SDK 8/9/10 和 Node.js ≥ 18：

```powershell
cd RanScheduler.Cli
npm ci
npm run bundle
.\bin\rs.exe start
```

`bundle` 会生成内嵌引擎的 `bin\rs.exe`。之后所有命令都用它，例如：

```powershell
.\bin\rs.exe task add --name hello --cron "0/10 * * * * ?"
.\bin\rs.exe status
```

> 下面范例统一写 `rs`。如果你用的是 `.\bin\rs.exe`，把 `rs` 换成对应路径即可。

### 跑通第一个任务

```powershell
rs start
rs task add --name hello --cron "0/10 * * * * ?"
rs status
rs monitor
```

> 源码模式下 `rs start` 默认进入向导；单文件版默认直接内存启动。
> 需要向导时显式运行 `rs start --wizard`。

内存模式的任务和日志只存在当前引擎进程里，**重启后任务会消失**。适合先验证调度链路，不适合生产。

---

## 常用命令

| 想做什么 | 命令 |
|---|---|
| 启动引擎 | `rs start` |
| 查看状态 | `rs status` |
| 实时监控 | `rs monitor` |
| 新增任务 | `rs task add --name hello --cron "0/10 * * * * ?"` |
| 查看任务 | `rs task list` |
| 手动触发 | `rs trigger --job <jobId>` |
| 看执行历史 | `rs task history <jobId>` |
| 暂停 / 恢复 | `rs task disable --id <jobId>` / `rs task enable --id <jobId>` |
| 修改任务 | `rs task update --id <jobId> --cron "0/5 * * * * ?"` |
| 看日志 | `rs logs --plain --seconds 5` |
| 停止引擎 | `rs stop` |

更多参数见 [CLI 使用文档](https://peterzb.github.io/RanScheduler/#/cli)。

---

## 任务类型速查

```powershell
# 内存任务（默认，重启丢失）
rs task add --name hello --cron "0/10 * * * * ?"

# HTTP 任务
rs task add --name hook --cron "0/30 * * * * ?" `
  --type http --url "https://example.com/hook" --method POST

# DLL 任务
rs task add --name dll-job --cron "0/30 * * * * ?" `
  --type dll --assembly My.Jobs `
  --handler "My.Jobs.Ping::Run"

# Python 任务
rs task add --name py-job --cron "0/30 * * * * ?" `
  --type python --script "D:\jobs\sample.py"

# Go 任务（预编译二进制）
rs task add --name go-job --cron "0/30 * * * * ?" `
  --type go --binary "D:\jobs\sample-job.exe"

# Java 任务（进程模式）
rs task add --name java-job --cron "0/30 * * * * ?" `
  --type java --jar "D:\jobs\sample-job.jar"
```

Python / Go / Java 的完整协议、SDK 和样例见 [外部语言任务](https://peterzb.github.io/RanScheduler/#/jobs) 与仓库中的 `tools/external-jobs/`。

---

## 三种运行模式

| 模式 | 适合场景 | 说明 |
|---|---|---|
| 内存 | 第一次试用、CI、演示 | 不连数据库，重启后任务消失 |
| 单机数据库 | 一台机器上长期运行 | MySQL / SQLite 持久化任务与历史 |
| 分布式集群 | 多节点调度与故障转移 | Leader + Worker，任务自动分配 |

单机和集群配置见：

- [从零启动](https://peterzb.github.io/RanScheduler/#/getting-started)
- [配置说明](https://peterzb.github.io/RanScheduler/#/configuration)
- [本机 3 节点集群](https://peterzb.github.io/RanScheduler/#/cluster)
- [Docker 一键启动](deploy/README.md)

---

## 项目结构

```text
RanScheduler.Core/          调度引擎、集群、Admin gRPC
RanScheduler.IJob/          自定义任务插件契约
RanScheduler.Cli/           命令行入口 rs（Node/TypeScript + Ink）
RanScheduler.SerilogProvider/  控制台 / 文件 / MySQL 日志
RanScheduler.TestJobs/      回归用样本任务
deploy/                     Docker 与部署文件
docs/                       文档
scripts/                    CI、打包、集群脚本
```

---

## 开发与发布

```powershell
# CI：编译 + 单元测试 + CLI 构建/测试
powershell -ExecutionPolicy Bypass -File scripts/ci.ps1

# 打 NuGet 包（本地）
powershell -ExecutionPolicy Bypass -File scripts/release.ps1 -Version 0.2.1
```

CLI 单独构建：

```powershell
cd RanScheduler.Cli
npm ci
npm run build      # 只构建 CLI
npm run pkg        # 生成 bin/rs.exe（需要本机 .NET）
npm run bundle     # 生成内嵌引擎的单文件版（推荐分发）
```

---

## 文档

- [可运行任务示例](examples/README.md)
- [文档索引](https://peterzb.github.io/RanScheduler/)
- [CLI 使用](https://peterzb.github.io/RanScheduler/#/cli)
- [从零启动](https://peterzb.github.io/RanScheduler/#/getting-started)
- [配置与部署](https://peterzb.github.io/RanScheduler/#/configuration)
- [运维手册](https://peterzb.github.io/RanScheduler/#/operations)
- [架构说明](https://peterzb.github.io/RanScheduler/#/architecture)
- [任务类型](https://peterzb.github.io/RanScheduler/#/jobs)
- [任务范例](https://peterzb.github.io/RanScheduler/#/job-examples)
- [分布式集群](https://peterzb.github.io/RanScheduler/#/cluster)
- [Admin API](https://peterzb.github.io/RanScheduler/#/admin-api)
- [部署](https://peterzb.github.io/RanScheduler/#/deployment)
- [FAQ](https://peterzb.github.io/RanScheduler/#/faq)

---

## 许可证

本项目仅以 **LGPL-3.0-or-later** 授权。

- LGPLv3 文本：[LICENSE](LICENSE)
- LGPLv3 所引用的 GPLv3 基础文本：[licenses/GPL-3.0.txt](licenses/GPL-3.0.txt)（**不是第二个可选许可证**）
- 第三方代码与依赖：[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

更完整的授权边界见 [docs/licensing.md](docs/licensing.md)。
