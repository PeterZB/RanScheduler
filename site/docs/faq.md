# FAQ

## `rs status` 显示 `No nodes running`

CLI 通过数据目录里的 pid 文件发现节点。先确认：

1. 引擎是否真的启动；
2. `rs` 和引擎是否使用同一个 `RANSCHEDULER_DATA_DIR`；
3. 是否从不同目录运行了 `rs.exe`，以及 `rs.env` 是否和它放在一起。

Release 包推荐始终直接运行 `rs.exe`；它会自动读取同目录的 `rs.env` 来固定数据目录。

## 为什么 `status` 显示 `Active 2, Ran 3`，我只建了两个任务？

`Active` 是当前活跃任务数，`Ran` 是引擎启动以来执行过的不同任务数。删除过的任务仍会计入 `Ran`，重启引擎后归零。两个值不是“当前任务/总任务”。

## 删除任务后 `task list` 还能看到它

如果任务处于 `Inactive` 或 `Completed`，它会继续出现在列表里，便于重新启用或查看历史。真正删除请用：

```powershell
rs task rm --id <jobId>
```

删除不会清掉已经产生的执行历史。

## 任务不触发

按顺序检查：

- `task list` 里 `Next trigger` 是否在推进；
- 任务是否被 `disable`；
- `--nodes` 限定的节点是否在线；
- 节点是否具备对应运行时；
- Cron 是否是 6 段；
- 引擎日志里有没有 `No nodes available` 或 `misfire`。

## `--retry 2` 是重试两次还是总共两次？

总共 3 次：首次执行 + 2 次重试。日志里的 `attempt 1/3`、`attempt 2/3`、`attempt 3/3` 可以对应上。

重试间隔由配置 `job.retry.delay` 决定，默认 10 秒。

## Java 任务加不进去，提示没有 java runtime

节点启动时会检测 Java。没有 JDK/JRE 的节点不能执行 Java 任务。安装 JDK 17+，或用 `RANSCHEDULER_JAVA` 指定 `java.exe` 路径，然后重启节点重新检测。

如果只想让任务跑在某个有 Java 的节点：

```powershell
rs task add ... --type java --nodes node-02
```

## Go 显示 `binary mode`，是没有安装 Go 吗？

是。但 Go 任务执行的是预编译二进制，不需要节点安装 Go 工具链。只要二进制存在且平台匹配，就能运行。节点必须能看到 `--binary` 指定的文件。

## Python / Go / Java 报 artifact not found

这些任务目前不会自动分发文件。检查：

- `--script` / `--binary` / `--jar` 是否是绝对路径；
- 每个可能执行该任务的节点上是否都有这个文件；
- 路径中的盘符和大小写是否正确；
- 服务账号是否有读取权限。

## `rs logs` 报 `Raw mode is not supported`

交互式日志视图需要真实终端。在管道、CI、重定向输出里改用：

```powershell
rs logs --plain --seconds 5
```

`rs monitor` 也一样，需要真实终端；脚本里用 `rs status`。

## `rs start` 和 `rs start --wizard` 有什么区别？

- 源码运行：不带参数默认进入向导；
- 单文件打包版：不带参数默认内存模式；
- 两者都可以用 `--wizard` 显式打开向导；
- 指定了 `--config` 时不会再进向导。

## 端口被占用怎么办

默认节点端口 5001、Admin 6001。换一份配置，把 `cluster.node_address` 改成其他端口，例如：

```yaml
cluster:
  node_address: localhost:5101
```

Admin 会自动使用 6101。确认配置里的端口没有被其他引擎占用。

## `rs status` 很慢

通常是引擎连接数据库慢或超时。先确认 MySQL 正常、连接串正确，再试 `rs doctor`。CLI 单次调用有 8 秒上限，不会无限挂住。

## 任务能执行，但历史里没有记录

- 内存模式没有数据库，不产生数据库历史；
- 单机/集群模式看 `job_assignments`；
- 如果开启日志写库，`scheduler_logs` 也要检查保留策略；
- `task history` 默认只显示最近 20 条。

## 如何清空测试数据重新开始

内存模式直接停止引擎即可。数据库模式不要直接 `DROP DATABASE`，先确认没有其他环境在用；建议新建一个库、改配置，再启动引擎建表。

## 从哪里看完整配置字段

看 [配置](configuration.md) 和仓库 `docs/deployment/configuration-guide.md`。任务字段用 `rs task add --help` 或看 [任务类型](jobs.md)。
