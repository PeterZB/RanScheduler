# HTTP 任务

HTTP 任务按 Cron 发送 HTTP 请求。请求配置必须写入数据库，所以这个示例要求 `mode: 1` 或 `mode: 2`。

## 1. 准备接收端

仓库里带了一个不依赖第三方库的接收端：

```powershell
python examples\http\receiver.py --port 9099
```

它会监听：

```text
POST http://127.0.0.1:9099/hook
```

收到请求时在终端打印方法和 body，并返回 JSON。保持这个窗口运行。

## 2. 启动数据库模式引擎

另开一个终端，在仓库根目录：

```powershell
rs start --config config\single.yaml
rs status
```

确认状态里有 `Running`。

## 3. 创建任务

```powershell
rs task add --name http-hello --cron "0/30 * * * * ?" `
  --type http `
  --url "http://127.0.0.1:9099/hook" `
  --method POST `
  --headers '{\"Content-Type\":\"application/json\"}' `
  --body '{\"source\":\"ranscheduler\",\"job\":\"http-hello\"}' `
  --timeout 30 --retry 1
```

`--headers` 必须是 JSON 对象字符串，不能写成 `Content-Type: application/json`。Windows PowerShell 5.1 会吞掉原生参数内部的双引号，所以上面用了 `\"` 转义；PowerShell 7 / bash 可以直接写原始 JSON。

带认证时可以追加：

```powershell
--auth bearer --auth-secret "<token>"
# 或
--auth basic --auth-user alice --auth-secret "secret"
# 或
--auth apikey --auth-secret "<key>"
```

## 4. 执行并查看日志

```powershell
rs trigger --job <jobId> --wait
rs logs --job <jobId> --all --plain --seconds 10
```

接收端窗口应该打印请求；引擎日志里能看到 HTTP 调用结果和最终执行摘要。

## 5. 不用接收端时

可以把 `--url` 换成自己的接口，例如：

```powershell
--url "https://httpbin.org/post"
```

注意网络和证书环境。生产环境不要把 Token 直接写进命令历史，改用受控的环境变量或部署脚本。

## 常见错误

| 错误 | 原因 |
|---|---|
| `This node has no database` | 当前是内存模式，HTTP 配置无库可写 |
| `Http tasks need --url` | 缺少 `--url`，或不是 http/https 绝对地址 |
| 请求超时 | 接收端未启动、端口不通或接口响应慢 |
| 401 / 403 | `--auth` 参数或密钥不对 |

## 清理

```powershell
rs task rm --id <jobId>
rs stop
```

接收端用 `Ctrl+C` 停止。
