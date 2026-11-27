# RanScheduler.TestJobs

回归与示例用的 DLL 任务集合：6 个 `IJobHandler` 实现，覆盖 hello world、CPU 密集型、
数据处理、随机失败（验证重试）、HTTP 调用与带参数任务。

## 构建

```powershell
cd RanScheduler.TestJobs

# 直接构建
dotnet build -c Release

# 或使用脚本：构建并复制到 DLL 存储目录（默认 ..\dll-store\node1）
.\build.ps1 -Configuration Release -OutputPath "D:\dll-store\node1"
```

产物：`bin\Release\net8.0\RanScheduler.TestJobs.dll`。
`build.ps1` 还支持 `-BuildTag <tag>`（写进程序集元数据，版本回归脚本靠它区分两份构建）。

## 建任务

正常走 CLI，让引擎自己写库：

```powershell
# 程序集名 + 入口名（Namespace.Type::Method）
rs task add --name hello-dll --type dll \
  --assembly RanScheduler.TestJobs \
  --handler "RanScheduler.TestJobs.Jobs.HelloWorldJob::ExecuteJob" \
  --cron "0/10 * * * * ?"
```

> `setup-test-jobs.sql` 是直接往 `RanTimeJob` 插 6 条样例任务的备用手段（跳过 CLI）。
> 它假设库结构已由引擎建好；正常验证不需要它。

## 回归

- 单节点：`rs task add` 建 DLL 任务后看执行历史与 `rs logs`；
- 集群：`scripts/test-cluster-regression.ps1 -Action dll`（要 MySQL 口令 `-MySqlPassword <pwd>`，
  建议指向验证库，避免污染开发库）覆盖 DLL 任务在多节点上的台账与落点。

更多回归脚本见仓库根 `scripts/`。
