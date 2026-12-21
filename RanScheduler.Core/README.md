# RanScheduler.Core

RanScheduler 的调度引擎核心库：Cron 调度、任务执行、分布式集群、Admin gRPC、SQL 存储，以及 ASP.NET Core 宿主集成。

## 安装

```powershell
dotnet add package RanScheduler.Core --version 0.2.2
```

`RanScheduler.Core` 会带上 `RanScheduler.Job` 契约库，不需要单独安装。

## 在 Web 项目中使用

```csharp
using RanScheduler.Core.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRanScheduler();
```

在接口或后台服务中注入 `IRanScheduler`，用代码添加任务：

```csharp
app.MapPost("/jobs", async (IRanScheduler scheduler) =>
{
    var id = await scheduler.AddJobAsync(
        "report",
        "0 0 2 * * ?",
        context => new JobExecuteResult { IsSuccess = true });

    return Results.Ok(new { id });
});
```

默认是内存模式；连接 MySQL 时：

```csharp
using RanScheduler.Core.Engine;

builder.Services.AddRanScheduler(options =>
{
    options.Mode = EngineRunMode.SingleDb;
    options.DatabaseType = "MySql";
    options.ConnectionString = "Server=...;Database=...;Uid=...;Pwd=...;";
});
```

也可以通过 `AddRanScheduler("config/single.yaml")` 从 YAML 加载配置。

## 主要 API

- `AddRanScheduler()` / `AddRanScheduler(Action<RanSchedulerOptions>)`
- `IRanScheduler`：`AddJobAsync`、`RemoveJobAsync`、`UpdateJobAsync`、`StartAsync`、`StopAsync`
- `IEngine`：底层引擎接口
- `RanSchedulerOptions`：模式、数据库连接、配置路径、自动迁移、Admin gRPC 开关

## 项目与文档

- 仓库：<https://github.com/PeterZB/RanScheduler>
- 文档：<https://peterzb.github.io/RanScheduler/>
- 许可证：LGPL-3.0-or-later。`RanScheduler.Core` 依赖 `RanScheduler.Job`，第三方依赖各自遵循原许可证。
