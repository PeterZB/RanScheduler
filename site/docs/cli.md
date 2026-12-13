# CLI 命令

`rs` 是引擎的操作入口。它通过 Admin gRPC 连接本机或远程节点，不直接操作数据库。

## 启动与停止

```powershell
rs start                          # 源码模式进向导；单文件版默认内存启动
rs start --wizard                 # 显式打开交互式向导
rs start --config config\single.yaml
rs start single.yaml              # 位置参数与 --config 等价
rs start config\single.yaml --foreground
rs stop
rs stop --all
rs stop --node node-02
```

`--foreground` 会让引擎占用当前终端，日志直接刷屏，适合排查启动问题。普通启动是后台模式，CLI 退出后引擎继续运行。

`rs restart --config FILE` 或 `rs restart --node NODE` 会先停再启动，使用节点启动时记录的配置路径。

## 查看状态

```powershell
rs status
rs status --json
```

状态表的字段：

| 字段 | 含义 |
|---|---|
| `Active` | 当前活跃任务数 |
| `Ran` | 本进程启动以来执行过的不同任务数，包含已删除任务 |
| `State` | 引擎状态，绿色表示 Running |
| `PID` | 引擎进程 ID |

`Ran` 不是任务总数。删除任务后 `Active` 会减少，但 `Ran` 不会回退，直到引擎重启。

## 日志

```powershell
rs logs
rs logs --plain --seconds 5
rs logs --all --plain --seconds 5
rs logs --type job --plain --seconds 5
rs logs --type system --plain --seconds 5
rs logs --job 179602496972363 --all --plain --seconds 10
rs logs --node node-02
```

- 不带 `--all` 时只连第一个发现的节点；
- `--all` 聚合所有本地发现的节点，每行加 `[node-id]`；
- `--job` 按 JobId 过滤，适合排查重试任务；
- `--type` 只取 `system` 或 `job`；
- 非 TTY 环境（脚本、CI、重定向）必须加 `--plain`，否则 Ink 会因为没有 raw mode 报错；
- `--seconds` 控制跟随时长，到点自动退出。

## 任务管理

```powershell
rs task list
rs task list --json
rs task show <jobId>
rs task history <jobId> --limit 20
rs task add --name hello --cron "0/10 * * * * ?"
rs task update --id <jobId> --cron "0 0/5 * * * ?"
rs task enable --id <jobId>
rs task disable --id <jobId>
rs task rm --id <jobId>
```

`task list` 会同时显示 `Active`、`Inactive`（已暂停）和 `Completed`（一次性任务已执行）状态。窄终端会自动改成多行卡片布局。

`task history` 显示最近 20 条执行记录，包括状态、节点和错误摘要。

## 手动触发

```powershell
rs trigger --job <jobId>
rs trigger --job <jobId> --wait
rs trigger --job <jobId> --node node-02
```

不带 `--wait` 时只确认引擎已接受触发。带 `--wait` 时会轮询执行历史，最多等 30 秒，返回本次执行的 Completed/Failed、耗时和结果摘要。

## 诊断

```powershell
rs doctor
```

检查：

- 本机发现的节点数；
- 每个节点的 Admin gRPC 是否可达；
- Python / Java / Go 能力检测结果；
- DLL storage 配置和路径。

有任何节点不可达时命令仍会显示其余节点，只有全部不可达才返回非 0。

## 交互式界面

```powershell
rs monitor
rs
```

`monitor` 是实时面板：Nodes、Jobs、Logs、System 四个标签。需要真实终端，按 `Q` 退出。

不带子命令的 `rs` 进入 REPL，可以连续输入命令。REPL 里 `start` 不支持前台模式，需要前台时退出 REPL 执行 `rs start ... --foreground`。

## 退出码

| 情况 | 退出码 |
|---|---|
| 命令成功 | `0` |
| 参数错误、连接失败、任务操作失败 | `1` |
| `--foreground` 缺少配置（用法错误） | `2` |

一次性 Ink 面板（如 `task add`）现在也会把失败映射为非 0，适合放进脚本和 CI。

## 数据目录与配置发现

源码运行和单文件运行的目录规则不同：

- 源码运行：仓库根目录下的 `config/`、`logs/`；
- 单文件运行：默认 `%USERPROFILE%\.ranscheduler`，可用 `RANSCHEDULER_DATA_DIR` 覆盖；
- Release 包：`rs.exe` 自动读取同目录的 `rs.env`，默认把数据目录设为解压目录下的 `data\`。

`rs start --config` 支持绝对路径、`config/xxx.yaml` 和裸文件名。传给引擎前 CLI 会解析成绝对路径，并记录到 `logs/<nodeId>.config`，供 `restart` 复用。
