# Memory 任务

Memory 任务在引擎进程内执行，不写数据库。它适合确认调度、Cron、日志链路是否正常，不适合放重要业务。

## 启动引擎

```powershell
rs start --config config\memory.yaml
rs status
```

## 创建任务

在仓库根目录执行：

```powershell
rs task add --name mem-hello --cron "0/10 * * * * ?" `
  --type memory --description "memory demo"
```

输出里会给出 Job ID：

```text
Job 179602496972363 (mem-hello) added.
```

## 立即执行

```powershell
rs trigger --job 179602496972363 --wait
```

不想等 Cron 时可以先用 `--wait` 手动触发，确认任务能执行。

## 查看日志

```powershell
rs logs --job 179602496972363 --all --plain --seconds 10
```

预期看到类似：

```text
[mem-hello] executed at 2026-12-13 20:15:10.123 (job 179602496972363)
[Job] Job 179602496972363 Execute True Log: [mem-hello] executed at ...
```

Memory 任务没有 `job_assignments` 记录，`rs task history` 不会返回历史。验证执行结果以日志为准。

## 自定义进程内任务

CLI 创建的是内置的 Memory 演示任务。如果要在自己的 .NET 进程里注册自定义逻辑，使用 `SchedulerEngine.AddJob`：

```csharp
var engine = new SchedulerEngine();
engine.Start();

var job = new TimeJob(1, "HelloJob", "0/5 * * * * ?", ctx =>
{
    Console.WriteLine($"hello {ctx.JobName}");
    return new JobExecuteResult { IsSuccess = true };
});

engine.AddJob(job);
```

这类任务只存在于当前进程，进程退出即消失，也不会出现在 CLI 的数据库历史里。

## 停止

```powershell
rs stop
```

引擎重启后 Memory 任务全部消失，需要重新添加。
