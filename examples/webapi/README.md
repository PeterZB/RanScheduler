# ASP.NET Core 宿主示例

这个示例把引擎直接放进 Web 进程：

- `AddRanScheduler()` 注册引擎、`IRanScheduler` 和宿主生命周期服务；
- `IRanScheduler` 可以直接注入 Controller、Minimal API 或其他服务；
- 任务用代码创建，默认是进程内 Memory 任务，重启后需要重新添加。

## 启动

在仓库根目录：

```powershell
dotnet run --project examples\webapi
```

默认监听地址以 ASP.NET Core 输出为准，通常是 `http://localhost:5000`（或 `https://localhost:5001`）。Web 宿主默认不启动 Admin gRPC；需要通过 `rs` 远程管理时，在 `AddRanScheduler` 的回调里设置 `options.EnableAdminService = true`。

## 在 Visual Studio 中打开

优先打开示例解决方案，而不是单独打开 `.csproj`：

```text
examples\webapi\RanScheduler.WebApiExample.sln
```

这个解决方案已经包含：

```text
RanScheduler.WebApiExample
RanScheduler.Core
RanScheduler.Job
```

也可以打开仓库根目录的 `RanScheduler.sln`，示例项目也已加入。

如果只打开 `RanScheduler.WebApiExample.csproj`，Visual Studio 可能不会自动把仓库根目录的 `RanScheduler.Core` 纳入还原，出现类似：

```text
找不到“...\RanScheduler.Core\RanScheduler.Core.csproj”的项目信息
```

这种 `NU1105`/项目信息缺失错误时：

1. 打开上面的 `.sln`，或把 `RanScheduler.Core`、`RanScheduler.Job` 加入当前解决方案；
2. 在仓库根目录执行一次命令行还原：

```powershell
dotnet restore examples\webapi\RanScheduler.WebApiExample.sln
dotnet build examples\webapi\RanScheduler.WebApiExample.sln
```

## 添加任务

```powershell
$body = @{ name = "web-hello"; cron = "0/10 * * * * ?" } | ConvertTo-Json
$job = Invoke-RestMethod -Method Post -Uri "http://localhost:5000/jobs" `
  -ContentType "application/json" -Body $body
$job | ConvertTo-Json
```

返回的 `jobId` 可以用于删除：

```powershell
Invoke-WebRequest -Method Delete -Uri "http://localhost:5000/jobs/$($job.jobId)"
```

每 10 秒应能在 Web 进程控制台看到：

```text
[webapi] web-hello fired, job=...
```

## 在自己的项目中接入

推荐直接用 NuGet：

```powershell
dotnet add package RanScheduler.Core --version 0.2.2
```

或者：

```xml
<PackageReference Include="RanScheduler.Core" Version="0.2.2" />
```

`RanScheduler.Core` 会带上 `RanScheduler.Job` 契约库。

如果你在修改本仓库的引擎源码，再改用项目引用：

```xml
<ProjectReference Include="..\..\RanScheduler.Core\RanScheduler.Core.csproj" />
```

注册：

```csharp
using RanScheduler.Core.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRanScheduler();

var app = builder.Build();
app.Run();
```

在接口或后台服务中注入：

```csharp
app.MapPost("/jobs", async (IRanScheduler scheduler) =>
{
    var id = await scheduler.AddJobAsync(
        "report",
        "0 0 2 * * ?",
        context =>
        {
            Console.WriteLine($"run {context.JobName}");
            return new JobExecuteResult { IsSuccess = true };
        });

    return Results.Ok(new { id });
});
```

## 使用数据库模式

默认的内存模式不需要数据库。要在 Web 进程里把任务写进 MySQL：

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

启动时会自动执行数据库迁移。要接已有数据库、不想自动迁移，可以设置：

```csharp
options.AutoInitializeDatabase = false;
```

也可以直接从 YAML 加载：

```csharp
builder.Services.AddRanScheduler("config/single.yaml");
```

## 代码任务和持久化任务的区别

`AddJobAsync(name, cron, handler)` 添加的是 `JobType.Memory` 任务：

- 执行体是当前 Web 进程里的委托，不能序列化进数据库；
- 所有节点都会在本地调度自己的 Memory 任务；
- 进程重启后需要重新注册。

需要跨进程持久化的任务请走数据库任务类型（HTTP、DLL、Python、Go、Java），或者使用 `IEngine`/Admin 提供的持久化接口。`IRanScheduler.Engine` 暴露底层 `IEngine`，需要完整能力时可以直接使用。
