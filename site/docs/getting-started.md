# 快速开始

这一页只做一件事：让引擎在几分钟内跑起来，并看到一条任务执行。

## 选一条安装路线

| 你的情况 | 建议 |
|---|---|
| 在 .NET / ASP.NET Core 项目里写代码任务 | 用 NuGet 安装 `RanScheduler.Core` |
| 只想试用，机器上没有 .NET / Node | 下载 GitHub Release 里的 Windows 压缩包 |
| 要改代码或调试 CLI | 从源码构建 |
| 要长期运行并保留任务 | 先跑通本文，再按 [配置](configuration.md) 建 MySQL 单机环境 |

## 在 .NET 项目中使用 NuGet

Web Hosting 和引擎库可以直接从 NuGet 安装：

```powershell
dotnet add package RanScheduler.Core --version 0.2.2
```

在 `Program.cs` 里注册：

```csharp
using RanScheduler.Core.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRanScheduler();
```

默认是内存模式。完整说明和代码任务示例见 [Web 宿主集成](web-hosting.md)。

## 方式一：使用 Release 压缩包

从 [Release 0.2.2](https://github.com/PeterZB/RanScheduler/releases/tag/0.2.2) 下载 `RanScheduler-0.2.2-win-x64.zip`，解压到任意目录。

目录里会看到：

```text
rs.exe
rs.env
config\memory.yaml
config\single.yaml
config\cluster.yaml
examples\
README.txt
```

`rs.env` 是唯一的运行环境文件。`rs.exe` 启动时会自动读取它，把数据目录和临时目录指向解压目录下的 `data\`。不需要再运行其他 `.cmd` 启动脚本。

在解压目录打开 PowerShell：

```powershell
.\rs.exe start
.\rs.exe status
```

看到类似下面的输出就说明引擎在运行：

```text
Node       Role    State      Uptime Active Ran  PID
memory     Single  ● Running  12s    0      0    19436
```

### 添加第一条任务

```powershell
.\rs.exe task add --name hello --cron "0/10 * * * * ?"
```

这条命令创建一个内存任务，每 10 秒触发一次。等十秒左右，查看状态：

```powershell
.\rs.exe status
.\rs.exe logs --plain --seconds 5
```

日志里应该能看到任务开始和完成。最后停止：

```powershell
.\rs.exe stop
```

> 内存模式不写数据库，任务只存在于当前进程。重启引擎后任务会消失。这不是故障，是这种模式的预期行为。

### 想用配置向导

Release 包默认直接以内存模式启动。需要选择单机、内存或分布式，并填写数据库连接时：

```powershell
.\rs.exe start --wizard
```

向导会把配置写到 `data\config\`，启动的引擎也会从同一个目录读取。

### Linux 下使用

Linux 下载 `RanScheduler-0.2.2-linux-x64.tar.gz`，解压后把命令里的 `rs.exe` 换成 `rs`：

```bash
tar -xzf RanScheduler-0.2.2-linux-x64.tar.gz
cd RanScheduler-0.2.2-linux-x64
chmod +x rs
./rs start
./rs status
```

`rs.env` 会自动加载，默认数据目录是包内 `data/`；其余命令与 Windows 相同。

## 方式二：从源码构建

需要 .NET SDK 8/9/10 和 Node.js 18 以上。

```powershell
cd RanScheduler.Cli
npm ci
npm run bundle
.\bin\rs.exe start
```

`bundle` 会生成一个内嵌引擎的 `bin\rs.exe`，目标机器不需要再装 .NET。也可以只构建 CLI：

```powershell
npm run build
npm link        # 之后可以直接使用 rs 命令
```

源码模式下，不带参数的 `rs start` 会进入交互式向导；打包版默认直接内存启动，需要向导时显式加 `--wizard`。

## 接下来做什么

- 想了解“节点、任务、firing”这些词的含义：看 [核心概念](concepts.md)；
- 想看全部命令和参数：看 [CLI 命令](cli.md)；
- 想让任务在重启后保留：按 [配置](configuration.md) 启动 MySQL 单机模式；
- 想接 HTTP、DLL、Python、Go 或 Java：看 [任务类型](jobs.md)；
- 想跑多节点：看 [分布式集群](cluster.md)。

## 启动失败时先看这三处

1. `.\rs.exe status` 是否显示节点；
2. 解压目录下 `data\logs\` 里的日志；
3. 端口 5001 和 6001 是否被其他程序占用。

更多错误对照见 [FAQ](faq.md)。
