# Web 宿主集成

RanScheduler 可以直接放进 ASP.NET Core 进程，不需要再单独启动一个引擎进程。集成入口在 `RanScheduler.Core.Hosting`。

## 安装

```powershell
dotnet add package RanScheduler.Core --version 0.2.2
```

`RanScheduler.Core` 会带上 `RanScheduler.Job`，写代码任务时不需要单独安装契约包。

如果你在修改引擎源码，也可以用 `ProjectReference` 引用仓库里的 `RanScheduler.Core/RanScheduler.Core.csproj`。

## 最小示例

```csharp
using RanScheduler.Core.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRanScheduler();

var app = builder.Build();
app.Run();
```

默认是内存模式；任务由业务代码创建并交给引擎调度。

## 注册了什么

`AddRanScheduler()` 会注册：

| 服务 | 用途 |
|---|---|
| `IRanScheduler` | 推荐注入的调度服务，添加/删除/启停任务 |
| `IEngine` | 底层引擎接口，需要完整能力时使用 |
| `RanSchedulerOptions` | 运行配置 |
| `IHostedService` | 随宿主自动启动/停止引擎 |

`IEngine` 和 `IRanScheduler.Engine` 是同一个引擎实例。

## 用代码添加任务

在 Minimal API、Controller 或后台服务里注入 `IRanScheduler`：

```csharp
using RanScheduler.Core.Hosting;
using RanScheduler.Job;

app.MapPost("/jobs", async (IRanScheduler scheduler) =>
{
    var jobId = await scheduler.AddJobAsync(
        "report",
        "0 0 2 * * ?",
        context =>
        {
            Console.WriteLine($"run {context.JobName} at {DateTime.Now:O}");
            return new JobExecuteResult { IsSuccess = true };
        },
        job =>
        {
            job.JobRetry = 2;
            job.JobTimeoutSeconds = 60;
        });

    return Results.Ok(new { jobId });
});
```

也可以先构造任务再添加：

```csharp
var job = new TimeJob(
    id: 1001,
    jobName: "cleanup",
    jobCron: "0 0/30 * * * ?",
    jobFunc: context => new JobExecuteResult { IsSuccess = true });

await scheduler.AddJobAsync(job);
```

宿主启动前添加的任务会先暂存，等引擎启动后再写入；因此下面这种写法也可以：

```csharp
var app = builder.Build();
var scheduler = app.Services.GetRequiredService<IRanScheduler>();

await scheduler.AddJobAsync("hello", "0/10 * * * * ?", context =>
    new JobExecuteResult { IsSuccess = true });

app.Run();
```

## 选择运行模式

默认是内存模式，不依赖数据库：

```csharp
builder.Services.AddRanScheduler();
```

连接 MySQL：

```csharp
using RanScheduler.Core.Engine;

builder.Services.AddRanScheduler(options =>
{
    options.Mode = EngineRunMode.SingleDb;
    options.DatabaseType = "MySql";
    options.ConnectionString =
        "Server=127.0.0.1;Port=3306;Database=ranscheduler;Uid=scheduler;Pwd=change-me;";
});
```

从 YAML 加载：

```csharp
builder.Services.AddRanScheduler("config/single.yaml");
```

其他选项：

```csharp
builder.Services.AddRanScheduler(options =>
{
    options.ConfigPath = "config/single.yaml";
    options.AutoStart = true;                 // 默认 true，随宿主启动
    options.AutoInitializeDatabase = true;    // 默认 true，启动时执行迁移
    options.EnableAdminService = false;       // 默认 false；需要 CLI/Admin gRPC 时设为 true
    options.NodeName = "web-api";             // 显示在 CLI/Admin 状态里
});
```

`EnableAdminService` 默认是 `false`，Web 宿主不会额外监听无认证的 Admin gRPC 端口。需要通过 `rs` 远程管理这个引擎时再设为 `true`（节点端口 + 1000）。

`AutoStart = false` 时不会随宿主自动启动，可以手动调用 `IRanScheduler.StartAsync()`。

## 代码任务的边界

`AddJobAsync(name, cron, handler)` 创建的是 `JobType.Memory` 任务，执行体是当前进程里的委托：

- 不写数据库，进程重启后消失；
- 分布式模式下每个节点各自调度自己的 Memory 任务；
- 需要跨进程持久化时，使用 HTTP / DLL / Python / Go / Java 这类任务，或者通过 `IRanScheduler.Engine` 调用底层持久化接口。

如果 Web 进程和独立引擎同时运行，同一个节点端口/Admin 端口可能冲突。嵌入式部署时不需要再启动 CLI 管理的独立引擎。

## 生命周期

- 宿主启动时调用 `StartAsync`，引擎开始调度；
- 宿主关闭时调用 `StopAsync`，引擎排空并停止；
- 重复调用 `AddRanScheduler()` 会抛出 `InvalidOperationException`；
- 停止后不能再添加任务。

## 可直接运行的例子

仓库 `examples/webapi/` 是一个最小 ASP.NET Core 项目：启动后 `POST /jobs` 添加内存任务，`DELETE /jobs/{jobId}` 删除任务。完整说明见 [examples/webapi 的 README](https://github.com/PeterZB/RanScheduler/tree/main/examples/webapi)。
