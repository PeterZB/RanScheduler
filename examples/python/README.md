# Python 任务

Python 任务由引擎启动独立进程，通过 `--request` / `--result` 两个 JSON 文件交换数据。这个目录包含可直接使用的 SDK 和示例脚本。

## 1. 检查 Python

```powershell
python --version
```

如果引擎服务账号的 `python` 不在 PATH，在启动引擎前设置：

```powershell
$env:RANSCHEDULER_PYTHON = "C:\Python312\python.exe"
```

## 2. 本地测试（可选）

不经过引擎，直接验证脚本能处理协议：

```powershell
$req = Join-Path $env:TEMP "req.json"
$res = Join-Path $env:TEMP "res.json"
'{"jobId":1,"jobName":"local","jobCron":"0/10 * * * * ?","firingTime":0,"timeoutSeconds":30,"arguments":{"env":"local"}}' |
  Set-Content $req -Encoding ascii
python examples\python\sample_job.py --request $req --result $res
Get-Content $res
```

## 3. 创建任务

在仓库根目录执行，`--script` 必须是执行节点上的绝对路径或当前工作目录可解析的路径：

```powershell
rs task add --name py-hello --cron "0/30 * * * * ?" `
  --type python `
  --script "D:\code\Product\RanScheduler\examples\python\sample_job.py" `
  --args-json '{"env":"test","limit":10}' `
  --timeout 60 --retry 1
```

`--entry execute` 可以加，但当前 SDK 由脚本自己调用 `run(execute)` 指定入口，`--entry` 只是兼容参数，不会切换函数。

## 4. 执行并查看日志

```powershell
rs trigger --job <jobId> --wait
rs logs --job <jobId> --all --plain --seconds 10
```

预期日志：

```text
[JobOutput] [Python] job=py-hello id=... arguments={'env': 'test', 'limit': 10}
[Job] Job ... Execute True Log: External job completed
```

## 5. 写自己的脚本

```python
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ranscheduler_sdk import run

def execute(context):
    # context["arguments"] 来自 --args-json
    print(f"job={context['job_name']} args={context['arguments']}")
    return {"ok": True}

if __name__ == "__main__":
    run(execute)
```

约定：

- 进程退出码必须为 0；
- 返回的 dict 会写入结果 JSON 的 `result`；
- 抛异常会被 SDK 捕获，写成 `success: false` 并以非 0 退出；
- stdout 写成 `[JobOutput]`，stderr 写成 `[JobError]`。

## 常见错误

| 错误 | 原因 |
|---|---|
| `External job artifact not found` | `--script` 路径在运行节点不存在 |
| `python` 启动失败 | 运行时不在 PATH，或 `RANSCHEDULER_PYTHON` 指向错误 |
| 任务一直失败但脚本本地能跑 | 检查引擎服务账号的权限、工作目录和 Python 环境 |

集群模式下，每个可能执行该任务的节点都要有脚本和依赖；它不是上传工具。
