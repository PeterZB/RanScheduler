# Go 任务

Go 任务执行预编译二进制，执行节点不需要安装 Go。构建节点才需要 Go。

## 1. 构建

```powershell
cd examples\go
go build -o sample-job.exe .
```

Linux 执行节点：

```powershell
$env:GOOS = "linux"; $env:GOARCH = "amd64"
go build -o sample-job-linux .
```

## 2. 创建任务

回到仓库根目录：

```powershell
rs task add --name go-hello --cron "0/30 * * * * ?" `
  --type go `
  --binary "D:\code\Product\RanScheduler\examples\go\sample-job.exe" `
  --args-json '{"env":"test"}' `
  --timeout 30 --retry 1
```

## 3. 执行并查看日志

```powershell
rs trigger --job <jobId> --wait
rs logs --job <jobId> --all --plain --seconds 10
```

预期日志：

```text
[JobOutput] [GoJob] job=go-hello id=... arguments={"env":"test"}
[Job] Job ... Execute True Log: External job completed
```

节点详情里 Go 通常显示 `binary mode`，这是二进制模式，不是缺少 Go 环境。

## 4. 协议

引擎调用：

```text
sample-job.exe --request request.json --result result.json
```

程序必须：

1. 读取 `--request` 指定的 JSON；
2. 把结果写到 `--result` 指定的 JSON；
3. 正常退出（退出码 0）。

结果格式：

```json
{
  "success": true,
  "log": "optional summary",
  "result": { "language": "go" },
  "error": null
}
```

## 常见错误

| 错误 | 原因 |
|---|---|
| `External job artifact not found` | `--binary` 路径不存在 |
| `cannot execute binary file` | 二进制平台不匹配（Windows/Linux） |
| 权限不足 | Linux 下二进制没有执行权限 |

集群模式下，每个执行节点都要有对应平台的二进制。
