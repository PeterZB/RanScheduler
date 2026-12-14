# 任务范例

这一页按任务类型给出完整流程：准备文件、创建任务、加入引擎、触发一次、查看日志。命令都使用 `rs`，复制后把路径和 Cron 换成自己的即可。

## 开始之前

先确认引擎在运行：

```powershell
rs status
```

对于 HTTP、DLL、Python、Go、Java 任务，建议使用带数据库的单机模式；内存模式下 HTTP 任务无法保存请求配置，其他类型能跑但不保留执行历史。一个可用的启动方式是：

```powershell
rs start --config config\single.yaml
```

Release 包把 `rs` 换成 `.\rs.cmd`，把 `start` 换成 `.\start.cmd`。下面的示例仍写 `rs`。

任务创建成功后，输出里会有一个 Job ID，例如：

```text
Job 179602496972363 (hello-python) added.
```

后面所有 `<jobId>` 都替换成这个数字。

## 通用操作

| 操作 | 命令 |
|---|---|
| 查看任务 | `rs task list` |
| 立即触发 | `rs trigger --job <jobId>` |
| 触发并等待结果 | `rs trigger --job <jobId> --wait` |
| 看某个任务的日志 | `rs logs --job <jobId> --all --plain --seconds 10` |
| 看执行历史 | `rs task history <jobId>` |
| 暂停 / 恢复 | `rs task disable --id <jobId>` / `rs task enable --id <jobId>` |
| 删除 | `rs task rm --id <jobId>` |

`--wait` 最多等 30 秒，返回本次执行是 `Completed` 还是 `Failed`。`--plain` 适合脚本和重定向；不加它会进入交互式日志视图。

## Memory 任务

Memory 任务在引擎进程里执行，执行体只写一条日志，不创建数据库记录。适合先确认调度链路是否正常。

```powershell
rs task add --name mem-hello --cron "0/10 * * * * ?" `
  --type memory --description "memory demo"
```

触发一次：

```powershell
rs trigger --job <jobId> --wait
```

查看日志：

```powershell
rs logs --job <jobId> --all --plain --seconds 10
```

预期会看到类似：

```text
[mem-hello] executed at 2026-12-13 20:15:10.123 (job 179602496972363)
```

Memory 任务没有数据库历史，`rs task history` 不会返回执行记录；验证它主要看日志。引擎重启后这个任务会消失。

## HTTP 任务

HTTP 任务按 Cron 向一个绝对 URL 发送请求。它必须有数据库，因为请求配置单独存放在 `http_job_configs`。

```powershell
rs task add --name http-hello --cron "0/30 * * * * ?" `
  --type http `
  --url "https://httpbin.org/post" `
  --method POST `
  --headers "Content-Type: application/json" `
  --body '{"source":"ranscheduler"}' `
  --timeout 30 --retry 1
```

需要认证时追加：

```powershell
--auth bearer --auth-secret "<token>"
# 或
--auth basic --auth-user alice --auth-secret "secret"
# 或
--auth apikey --auth-secret "<key>"
```

触发并看结果：

```powershell
rs trigger --job <jobId> --wait
rs logs --job <jobId> --all --plain --seconds 10
```

日志里会看到 HTTP 请求结果和最终执行摘要。如果创建时报：

```text
This node has no database, so an Http job cannot be configured.
```

说明当前是内存模式，换单机数据库配置后重启。

## DLL 任务

DLL 任务反射调用 .NET 程序集里的方法。先写一个实现 `IJobHandler` 的类。

### 1. 创建项目

在仓库外新建一个类库，目标框架与引擎一致（示例用 net8.0）：

```powershell
dotnet new classlib -n My.Jobs -f net8.0
cd My.Jobs
dotnet add reference D:\code\Product\RanScheduler\RanScheduler.IJob\RanScheduler.Job.csproj
```

把 `Class1.cs` 换成：

```csharp
using RanScheduler.Job;

namespace My.Jobs;

public class PingJob : IJobHandler
{
    public JobExecuteResult ExecuteJob(IJobExecuteContext context)
    {
        var message = $"[PingJob] job={context.JobName} id={context.JobId} at {DateTime.Now:O}";
        Console.WriteLine(message);

        return new JobExecuteResult
        {
            IsSuccess = true,
            ExecuteLog = message,
            ExecuteResult = new { language = "csharp", ok = true }
        };
    }
}
```

### 2. 构建并放进 DLL 存储

```powershell
dotnet build -c Release
```

单机模式默认从引擎工作目录下的 `dll-store\node1\<程序集名>\` 查找文件。源码运行时工作目录就是仓库根目录：

```powershell
$store = "D:\code\Product\RanScheduler\dll-store\node1\My.Jobs"
New-Item -ItemType Directory -Force $store | Out-Null
Copy-Item ".\bin\Release\net8.0\My.Jobs.dll" $store
```

如果使用 Release 包或不确定工作目录，先看引擎日志里的 `AssemblyExecutor` 搜索路径，再用绝对路径放置。不要把 DLL 放到用户临时目录。

单机模式下也可以直接把 `--assembly` 指向 DLL 的绝对路径，跳过 DLL store：

```powershell
rs task add --name dll-hello --cron "0/30 * * * * ?" `
  --type dll --assembly "D:\jobs\My.Jobs\bin\Release\net8.0\My.Jobs.dll" `
  --handler "My.Jobs.PingJob::ExecuteJob"
```

集群模式仍建议使用配置好的共享 DLL 存储，否则其他节点拿不到文件。

### 3. 创建并执行

```powershell
rs task add --name dll-hello --cron "0/30 * * * * ?" `
  --type dll `
  --assembly My.Jobs `
  --handler "My.Jobs.PingJob::ExecuteJob" `
  --timeout 30 --retry 1

rs trigger --job <jobId> --wait
rs logs --job <jobId> --all --plain --seconds 10
```

`--handler` 的格式固定为 `命名空间.类型::方法`。日志里会看到 `[JobOutput] [PingJob] ...`，最后是 `[Job] Job ... Execute True ...`。

常见错误：

- `Cannot find assembly 'My.Jobs'`：程序集没放到 DLL store，或放错目录；
- `Type ... not found`：`--handler` 的类型名写错；
- `Method ... not found`：方法必须是 `public` 或可通过反射找到，参数为 `IJobExecuteContext`，返回 `JobExecuteResult`。

## Python 任务

Python 任务由引擎启动独立进程执行，脚本使用 request/result 文件通信。仓库里有现成模板：

```text
tools/external-jobs/python/sample_job.py
tools/external-jobs/python/ranscheduler_sdk.py
```

### 1. 准备脚本

```python
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ranscheduler_sdk import run

def execute(context):
    print(f"[Python] job={context['job_name']} id={context['job_id']}")
    print(f"[Python] arguments={context['arguments']}")
    time.sleep(0.2)
    return {"language": "python", "message": "hello from Python"}

if __name__ == "__main__":
    run(execute)
```

确认 Python 可用：

```powershell
python --version
```

如果引擎服务账号的 `python` 不在 PATH，启动引擎前设置：

```powershell
$env:RANSCHEDULER_PYTHON = "C:\Python312\python.exe"
```

### 2. 添加并执行

```powershell
rs task add --name py-hello --cron "0/30 * * * * ?" `
  --type python `
  --script "D:\jobs\sample_job.py" `
  --args-json '{"env":"test","limit":10}' `
  --timeout 60 --retry 1

rs trigger --job <jobId> --wait
rs logs --job <jobId> --all --plain --seconds 10
```

日志里的 stdout 会以 `[JobOutput]` 开头。脚本返回的 `result` 会进入执行结果；抛异常或非 0 退出会记为失败。

注意：脚本路径必须存在于执行节点本地。`--script` 不是上传命令，不会自动分发文件。

## Go 任务

Go 任务执行预编译二进制，不要求执行节点安装 Go 工具链。模板在：

```text
tools/external-jobs/go/sample_job.go
```

### 1. 编写并编译

```go
package main

import (
    "encoding/json"
    "flag"
    "fmt"
    "os"
)

type Request struct {
    JobID     int64           `json:"jobId"`
    JobName   string          `json:"jobName"`
    Arguments json.RawMessage `json:"arguments"`
}

type Result struct {
    Success bool        `json:"success"`
    Log     string      `json:"log"`
    Result  interface{} `json:"result"`
    Error   string      `json:"error"`
}

func main() {
    requestPath := flag.String("request", "", "request JSON path")
    resultPath := flag.String("result", "", "result JSON path")
    flag.Parse()

    raw, err := os.ReadFile(*requestPath)
    if err != nil {
        writeResult(*resultPath, Result{Success: false, Error: err.Error()})
        os.Exit(1)
    }

    var request Request
    if err := json.Unmarshal(raw, &request); err != nil {
        writeResult(*resultPath, Result{Success: false, Error: err.Error()})
        os.Exit(1)
    }

    fmt.Printf("[GoJob] job=%s id=%d\n", request.JobName, request.JobID)
    writeResult(*resultPath, Result{
        Success: true,
        Result:  map[string]string{"language": "go", "message": "hello from Go"},
    })
}

func writeResult(path string, result Result) {
    data, _ := json.MarshalIndent(result, "", "  ")
    _ = os.WriteFile(path, data, 0o644)
}
```

编译：

```powershell
cd tools\external-jobs\go
go build -o sample-job.exe sample_job.go
```

Linux 执行节点要交叉编译：

```powershell
$env:GOOS = "linux"; $env:GOARCH = "amd64"
go build -o sample-job-linux sample_job.go
```

### 2. 添加并执行

```powershell
rs task add --name go-hello --cron "0/30 * * * * ?" `
  --type go `
  --binary "D:\code\Product\RanScheduler\tools\external-jobs\go\sample-job.exe" `
  --args-json '{"env":"test"}' `
  --timeout 30 --retry 1

rs trigger --job <jobId> --wait
rs logs --job <jobId> --all --plain --seconds 10
```

引擎显示的 Go 运行时通常是 `binary mode`，这表示二进制模式，不是缺少 Go 环境。

## Java 任务

Java 任务在进程模式执行，每次触发启动一个 JVM。模板在：

```text
tools/external-jobs/java/SampleJob.java
```

### 1. 编译 JAR

需要 JDK 17+：

```powershell
cd tools\external-jobs\java
javac --release 17 SampleJob.java
jar --create --file sample-job.jar --main-class SampleJob SampleJob.class
```

如果引擎服务账号找不到 `java`，启动前设置：

```powershell
$env:RANSCHEDULER_JAVA = "C:\Program Files\Java\jdk-17\bin\java.exe"
```

### 2. 添加并执行

```powershell
rs task add --name java-hello --cron "0/30 * * * * ?" `
  --type java `
  --jar "D:\code\Product\RanScheduler\tools\external-jobs\java\sample-job.jar" `
  --timeout 60 --retry 1

rs trigger --job <jobId> --wait
rs logs --job <jobId> --all --plain --seconds 10
```

如果 JAR 没有 `Main-Class`，用 `--class` 指定主类：

```powershell
--class "com.example.SampleJob"
```

JVM 启动通常需要 0.5–2 秒，高频 Java 任务要评估延迟和内存开销。

## 查看日志的几种方式

### 只看一个任务

```powershell
rs logs --job <jobId> --all --plain --seconds 10
```

### 只看任务日志，忽略系统日志

```powershell
rs logs --job <jobId> --type job --all --plain --seconds 10
```

### 实时跟随

```powershell
rs logs --job <jobId> --all
```

按 `Q` 退出交互式视图；脚本里用 `--plain --seconds N`。

### 执行历史

```powershell
rs task history <jobId> --limit 20
```

历史来自数据库，适合单机/集群模式。Memory 任务没有数据库记录，只能看日志。

### 理解日志行

| 日志 | 含义 |
|---|---|
| `[Job] Job ... attempt 1 started` | 一次执行开始 |
| `[JobOutput] ...` | 任务 stdout |
| `[JobError] ...` | 任务 stderr |
| `[Job] Job ... attempt 1 completed` | 本次执行成功 |
| `[Job] Job ... failed after N attempt(s)` | 重试耗尽，最终失败 |
| `[Job] Job ... timed out` | 单次执行超时 |
| `Cannot find assembly` / `artifact not found` | DLL 或外部文件不在执行节点 |

## 选择哪一种

| 类型 | 适合 | 数据库 | 需要额外运行时 |
|---|---|---|---|
| Memory | 验证调度、本地演示 | 不需要 | 否 |
| HTTP | 调已有服务 | 必须 | 否 |
| DLL | 已有 .NET 业务代码 | 建议（持久化） | .NET 运行时 |
| Python | 数据处理、脚本 | 建议（持久化） | Python |
| Go | 单文件、高性能 | 建议（持久化） | 无（执行二进制） |
| Java | 已有 Java 生态 | 建议（持久化） | JVM |

## 排错顺序

1. `rs status` 看节点是否 Running；
2. `rs task list` 看任务是否存在、Cron 和 Next trigger 是否正常；
3. `rs trigger --job <id> --wait` 先手动触发，排除 Cron 问题；
4. `rs logs --job <id> --all --plain --seconds 10` 看 `[JobOutput]` / `[JobError]`；
5. 外部任务再确认 artifact、运行时和路径；
6. DLL 任务确认程序集在 DLL store；
7. 仍然没有头绪时执行 `rs doctor`，检查节点、运行时和 DLL storage。
