# 任务类型

一条任务由 Cron、任务类型和执行参数组成。所有类型都使用同一套 `rs task add` 入口，区别在 `--type` 和该类型专属参数。

## Cron 表达式

RanScheduler 使用 6 段 Cron：

```text
秒 分 时 日 月 周
```

常用例子：

```text
0/10 * * * * ?      每 10 秒
0 0/5 * * * ?       每 5 分钟
0 0 2 * * ?         每天 02:00
0 30 9 * * MON-FRI  工作日 09:30
```

Cron 的“周”字段与 Quartz 风格一致。修改任务时如果表达式非法，`task update` 会在写入前返回错误。

## 通用执行策略

以下参数对所有任务类型生效：

| 参数 | 说明 |
|---|---|
| `--retry N` | 失败后重试次数；`--retry 2` 表示最多执行 3 次 |
| `--timeout SEC` | 单次执行超时，0 表示使用全局 `job.time_out` |
| `--concurrency allow\|forbid` | `forbid` 表示上一次未结束时跳过本次触发 |
| `--once` | 只执行一次，执行后任务进入 Completed |
| `--nodes node-02,node-03` | 限定执行节点 |
| `--description` | 任务描述 |

重试之间的间隔来自配置中的 `job.retry.delay`，默认 10 秒。注意重试链可能比 Cron 周期还长，调试时可以把 Cron 调稀一点，避免上一轮重试和下一轮触发叠在一起。

## Memory 任务

进程内执行，不写数据库。适合验证调度链路和本地演示。

```powershell
rs task add --name hello --cron "0/10 * * * * ?"
```

它默认就是 Memory 类型。引擎重启后任务消失；在单机/数据库模式下也不要把重要业务放在 Memory 任务里。

## HTTP 任务

引擎按 Cron 发送 HTTP 请求。

```powershell
rs task add --name hook --cron "0/30 * * * * ?" `
  --type http --url "https://example.com/hook" --method POST `
  --headers '{\"Content-Type\":\"application/json\"}' `
  --body '{\"event\":\"tick\"}'
```

`--headers` 和 `--body` 里的 JSON 在 Windows PowerShell 5.1 下需要把内部双引号写成 `\"`；PowerShell 7 / bash 可以直接写原始 JSON。`--headers` 必须是 JSON 对象字符串，不能写成 `Key: Value`。

认证参数：

```powershell
--auth basic --auth-user alice --auth-secret secret
--auth bearer --auth-secret <token>
--auth apikey --auth-secret <key>
```

HTTP 任务的请求配置会单独写入数据库表；删除任务时会一起清理。生产环境不要把密钥直接写进命令历史，改用受控的环境变量或部署脚本。

## DLL 任务

调用 .NET 程序集中的方法。任务需要提供程序集名和方法入口。

```powershell
rs task add --name hello-dll --cron "0/30 * * * * ?" `
  --type dll --assembly My.Jobs `
  --handler "My.Jobs.Ping::Run"
```

约定：

- 方法接收 `IJobExecuteContext`，返回 `JobExecuteResult`；
- DLL 以内容哈希命名存放在 DLL store；
- 分布式模式下 Leader 负责把 DLL 提供给 Worker；
- `--handler` 的格式必须是 `Namespace.Type::Method`。

写自己的 DLL 任务时，可以直接引用 NuGet `RanScheduler.Job` 0.2.2，不必克隆引擎源码；仓库示例使用 `ProjectReference` 引用契约工程。

如果日志报 `Dll file not found in remote store`，先检查上传的目录和引擎实际读取的存储目录是否一致。

## Python 任务

引擎启动独立 Python 进程，用 request/result 文件交换数据。

```powershell
rs task add --name py-job --cron "0/30 * * * * ?" `
  --type python --script "D:\jobs\sample.py" `
  --entry execute --args-json '{"env":"test"}'
```

脚本可以使用仓库提供的 SDK：

```python
from ranscheduler_sdk import run

def execute(ctx):
    print(f"job={ctx['job_name']} args={ctx['arguments']}")
    return {"ok": True}

if __name__ == "__main__":
    run(execute)
```

引擎实际执行的命令类似：

```text
python -u sample.py --request request.json --result result.json --entry execute
```

`RANSCHEDULER_PYTHON` 可以覆盖 Python 可执行文件。脚本和依赖必须在执行节点本地存在。

## Go 任务

Go 任务执行的是预编译二进制，不要求节点安装 Go 工具链。

```powershell
rs task add --name go-job --cron "0/30 * * * * ?" `
  --type go --binary "D:\jobs\sample-job.exe"
```

二进制需要实现：

```text
sample-job.exe --request <request.json> --result <result.json>
```

引擎不解析 Go 源码，也不负责编译。跨平台部署时要在 CI 里分别编译 Windows/Linux 版本。

## Java 任务

当前只支持进程模式：每次触发启动一个 JVM。

```powershell
rs task add --name java-job --cron "0/30 * * * * ?" `
  --type java --jar "D:\jobs\sample-job.jar"

# 指定主类（JAR 没有 Main-Class 时）
rs task add --name java-job --cron "0/30 * * * * ?" `
  --type java --jar "D:\jobs\sample-job.jar" `
  --class "com.example.SampleJob"
```

`RANSCHEDULER_JAVA` 可以覆盖 `java` 命令。JVM 启动通常需要 0.5–2 秒，高频 Java 任务要谨慎评估；当前版本还没有常驻 JVM sidecar。

## 外部任务协议

Python、Go、Java 的进程都遵循同一份约定。请求文件：

```json
{
  "jobId": 179602496972363,
  "jobName": "py-job",
  "jobCron": "0/30 * * * * ?",
  "firingTime": 1795951410000,
  "timeoutSeconds": 60,
  "arguments": { "env": "test" }
}
```

结果文件：

```json
{
  "success": true,
  "log": "processed 42 records",
  "result": { "records": 42 },
  "error": null
}
```

规则：

- 进程退出码必须为 0；
- 结果文件缺失时，退出码 0 视为成功，日志取 stdout；
- 非 0 退出码或 `success=false` 视为失败；
- stdout 写入 `[JobOutput]`，stderr 写入 `[JobError]`；
- 超时或停机时引擎会杀进程树。

## 运行时能力

节点启动时会检测 Python、Java、Go：

```text
Python 3.14.8 · Java ✗ · Go binary mode
```

- Python / Java 缺失时，对应类型的任务不会被派到该节点；
- Go 任务执行预编译二进制，没装 Go 工具链时显示 `Go binary mode`；
- AddJob 会做一次预检，所有候选节点都缺所需运行时则直接拒绝；
- `rs monitor` 节点详情会显示这些能力，`rs status` 不显示。

## 修改和启停任务

```powershell
rs task update --id <jobId> --cron "0 0/5 * * * ?"
rs task update --id <jobId> --retry 3 --timeout 120
rs task update --id <jobId> --nodes node-02,node-03
rs task disable --id <jobId>
rs task enable --id <jobId>
```

`update` 只修改传入的字段，不改变 JobId，也不会清空执行历史。`disable` 后不再产生新的触发，已经在执行的触发允许自然结束。

## 选择哪个类型

- 只是验证调度：Memory；
- 调用已有服务：HTTP；
- 已有 .NET 代码：DLL；
- 算法/数据处理：Python；
- 性能敏感、单文件部署：Go；
- 已有 Java 生态：Java 进程模式。
