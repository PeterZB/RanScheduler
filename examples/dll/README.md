# DLL / C# 任务

DLL 任务通过反射调用 .NET 程序集里的方法。示例是一个最小的 `IJobHandler` 实现。

## 1. 构建示例程序集

在仓库根目录：

```powershell
dotnet build examples\dll\My.Jobs.csproj -c Release
```

产物：

```text
examples\dll\bin\Release\net8.0\My.Jobs.dll
```

`My.Jobs.csproj` 已经通过项目引用指向 `RanScheduler.IJob`，所以不需要额外装包。

如果你不在仓库里写自己的 DLL 任务，可以直接新建类库并引用 NuGet 包：

```powershell
dotnet add package RanScheduler.Job --version 0.2.2
```

## 2. 放到 DLL store

单机模式会从引擎工作目录下的 `dll-store\node1\<程序集名>\` 查找。源码运行时工作目录是仓库根目录：

```powershell
$store = "dll-store\node1\My.Jobs"
New-Item -ItemType Directory -Force $store | Out-Null
Copy-Item "examples\dll\bin\Release\net8.0\My.Jobs.dll" $store
```

如果引擎不在仓库根目录运行，用日志里的 `AssemblyExecutor` 搜索路径确认位置。不要把 DLL 放在用户临时目录。

## 3. 创建任务

```powershell
rs task add --name dll-hello --cron "0/30 * * * * ?" `
  --type dll `
  --assembly My.Jobs `
  --handler "My.Jobs.PingJob::ExecuteJob" `
  --timeout 30 --retry 1
```

`--handler` 的格式：

```text
命名空间.类型::方法名
```

示例里是 `My.Jobs.PingJob::ExecuteJob`。

## 4. 执行并查看日志

```powershell
rs trigger --job <jobId> --wait
rs logs --job <jobId> --all --plain --seconds 10
```

预期日志：

```text
[JobOutput] [PingJob] job=dll-hello id=... at ...
[Job] Job ... Execute True Log: [PingJob] ...
```

## 5. 绝对路径（仅单机）

单机模式可以跳过 DLL store，直接把 `--assembly` 指向 DLL 的绝对路径：

```powershell
rs task add --name dll-hello --cron "0/30 * * * * ?" `
  --type dll `
  --assembly "D:\jobs\My.Jobs\bin\Release\net8.0\My.Jobs.dll" `
  --handler "My.Jobs.PingJob::ExecuteJob"
```

集群模式仍应使用配置的共享 DLL 存储，否则其他节点拿不到文件。

## 常见错误

| 错误 | 检查 |
|---|---|
| `Cannot find assembly 'My.Jobs'` | DLL 是否在 `dll-store\node1\My.Jobs\` |
| `Type ... not found` | `--handler` 类型名是否和命名空间一致 |
| `Method ... not found` | 方法名、参数 `IJobExecuteContext`、返回 `JobExecuteResult` |
| 版本不对 | 程序集目标框架要与引擎运行时兼容 |

修改代码后重新构建，并把新 DLL 覆盖到存储目录。引擎会按文件大小和写入时间区分新旧版本。
