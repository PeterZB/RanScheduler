# Java 任务

Java 任务当前是进程模式：每次触发启动一个 JVM，读取 request JSON，写 result JSON。

## 1. 编译 JAR

需要 JDK 17+：

```powershell
cd examples\java
javac --release 17 SampleJob.java
jar --create --file sample-job.jar --main-class SampleJob SampleJob.class
```

如果引擎服务账号找不到 `java`，在启动引擎前设置：

```powershell
$env:RANSCHEDULER_JAVA = "C:\Program Files\Java\jdk-17\bin\java.exe"
```

## 2. 创建任务

回到仓库根目录：

```powershell
rs task add --name java-hello --cron "0/30 * * * * ?" `
  --type java `
  --jar "D:\code\Product\RanScheduler\examples\java\sample-job.jar" `
  --timeout 60 --retry 1
```

JAR 没有 `Main-Class` 时用 `--class` 指定主类：

```powershell
rs task add --name java-hello --cron "0/30 * * * * ?" `
  --type java `
  --jar "D:\...\sample-job.jar" `
  --class "com.example.SampleJob"
```

## 3. 执行并查看日志

```powershell
rs trigger --job <jobId> --wait
rs logs --job <jobId> --all --plain --seconds 10
```

预期日志：

```text
[JobOutput] [JavaJob] request={...}
[Job] Job ... Execute True Log: External job completed
```

## 4. 协议

引擎调用：

```text
java -jar sample-job.jar --request request.json --result result.json
```

JVM 启动通常需要 0.5–2 秒，高频任务要评估延迟和内存开销。当前版本没有常驻 JVM sidecar。

## 常见错误

| 错误 | 原因 |
|---|---|
| `java` 启动失败 | JRE/JDK 不在 PATH，或 `RANSCHEDULER_JAVA` 错误 |
| `no main manifest attribute` | JAR 没有 Main-Class，改用 `--class` |
| `External job artifact not found` | `--jar` 路径不存在 |
| 任务超时 | JVM 启动 + 业务执行超过 `--timeout` |

集群模式下每个执行节点都需要 JRE/JDK 和 JAR 文件。
