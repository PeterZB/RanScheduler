# RanScheduler 任务示例

这个目录放的是可以直接运行的示例：每种任务都有独立子目录，说明怎么准备、怎么创建、怎么执行、怎么看日志。

| 目录 | 任务类型 | 需要什么 |
|---|---|---|
| [`memory/`](memory/README.md) | Memory | 一个运行中的引擎 |
| [`http/`](http/README.md) | HTTP | 数据库模式的引擎，以及一个 HTTP 接收端 |
| [`dll/`](dll/README.md) | DLL / C# | .NET SDK |
| [`python/`](python/README.md) | Python 进程 | Python 3 |
| [`go/`](go/README.md) | Go 二进制 | 构建时需要 Go，运行节点不需要 |
| [`java/`](java/README.md) | Java 进程 | JDK 17+ |
| [`webapi/`](webapi/README.md) | ASP.NET Core 宿主 | .NET SDK |

## 通用流程

先启动一个带数据库的单机引擎（HTTP 和需要持久化历史的示例都依赖它）：

```powershell
rs start --config config\single.yaml
rs status
```

然后在对应的示例目录里按 README 创建任务。任务添加成功后会返回 Job ID，例如：

```text
Job 179602496972363 (http-hello) added.
```

用它触发和看日志：

```powershell
rs trigger --job 179602496972363 --wait
rs logs --job 179602496972363 --all --plain --seconds 10
rs task history 179602496972363 --limit 20
```

如果没有 `rs` 命令，在 `RanScheduler.Cli` 目录执行过 `npm link`，或者直接用：

```powershell
node RanScheduler.Cli\dist\cli.js status
```

## 日志看什么

```text
[Job] Job ... attempt 1 started             一次执行开始
[JobOutput] ...                             任务 stdout
[JobError] ...                              任务 stderr
[Job] Job ... attempt 1 completed           本次执行成功
[Job] Job ... failed after N attempt(s)     重试耗尽，最终失败
[Job] Job ... timed out                     单次执行超时
```

Memory 任务没有数据库记录，只能看日志；其他类型在单机/集群模式下可以用 `rs task history` 查看历史。

## 任务路径

CLI 创建外部任务时，`--script`、`--binary`、`--jar` 是执行节点本地路径，不是上传命令。先在对应节点准备好文件，再添加任务。

每个子目录的 README 都写了 Windows 下的完整命令；Linux 节点把路径和可执行文件名相应替换即可。
