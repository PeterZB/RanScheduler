# DLL 传输测试配置

## 目录结构

```
dll-store/
├── node1/          # Leader 节点目录（存放原始 DLL）
│   └── RanScheduler.TestJobs/
│       └── {hash}.dll
├── node2/          # Worker 节点目录（从 Leader 接收 DLL）
└── node3/          # Worker 节点目录（从 Leader 接收 DLL）
```

## 快速测试流程

### 1. 编译并部署 DLL（一步完成）

```powershell
cd RanScheduler.TestJobs
.\build.ps1
```

脚本会自动：
- 编译项目
- 生成文件哈希
- 复制到 `../dll-store/node1/RanScheduler.TestJobs/{hash}.dll`
- 同时复制依赖项 `RanScheduler.Job.dll`

### 2. 启动集群

```powershell
cd ..
.\scripts\start-cluster.ps1
```

### 3. 插入测试 Job

```powershell
mysql -u root -p ran < RanScheduler.TestJobs\setup-test-jobs.sql
```

### 4. 观察 DLL 传输

```powershell
# 查看 node1 (Leader) 日志 - DLL 提供端
type logs\node1.log | findstr "DLL|download|transfer"

# 查看 node2/node3 (Worker) 日志 - DLL 接收端  
type logs\node2.log | findstr "DLL|download|cache|GrpcClient"
type logs\node3.log | findstr "DLL|download|cache|GrpcClient"
```

Worker 节点日志中应出现：
- `[GrpcClient] Downloading {AssemblyName} from Leader...`
- `[GrpcClient] Successfully downloaded {AssemblyName} ({N} chunks)`
- `[Worker] Executing job {JobId}`
- `[DllManager] Downloaded {AssemblyName} to {path}`

## 工作原理

```
┌─────────────────┐         ┌─────────────────┐
│   Leader        │         │   Worker        │
│   (node1)       │         │   (node2/3)     │
├─────────────────┤         ├─────────────────┤
│ dll-store/node1 │         │ dll-cache/      │
│ └── TestJobs/   │         │ └── node2/      │
│     └── X.dll   │◄───────►│     └── X.dll   │
│                 │  gRPC   │                 │
│ [ClusterService]│         │ [WorkerExecutor]│
│ DownloadDll()   │         │ RemoteLeader    │
│                 │         │ DllStore        │
└─────────────────┘         └─────────────────┘
```

1. **Leader** 启动 gRPC 服务，暴露 `DownloadDll` 接口
2. **Worker** 执行 Dll Job 时，发现本地没有该 DLL
3. **Worker** 通过 `RemoteLeaderDllStore` 调用 gRPC 下载

Leader 在 `{AssemblyName}/` 目录里按程序集元数据认出属于该程序集的那一份（同一目录通常还放着
`RanScheduler.Job.dll` 这类依赖），再按它的内容哈希发给 Worker：Worker 只会拿到任务程序集本身。
4. **Worker** 保存到本地缓存目录 `dll-cache/{nodeId}/`
5. **Worker** 加载 DLL 并执行 Job

## 手动复制（可选）

如果 build.ps1 不适合你的场景，可以手动复制：

```powershell
# 手动创建目录结构
# 文件名是内容哈希的完整 64 位小写十六进制：引擎按 {assemblyName}/{hash}.dll 取文件，
# 截断的哈希会变成一份它永远找不到的文件
$hash = (Get-FileHash .\RanScheduler.TestJobs\bin\Release\net8.0\RanScheduler.TestJobs.dll -Algorithm SHA256).Hash.ToLowerInvariant()
mkdir -Force .\dll-store\node1\RanScheduler.TestJobs

# 复制 DLL
copy .\RanScheduler.TestJobs\bin\Release\net8.0\RanScheduler.TestJobs.dll ".\dll-store\node1\RanScheduler.TestJobs\$hash.dll"

# 复制依赖
copy .\RanScheduler.IJob\bin\Release\net8.0\RanScheduler.Job.dll .\dll-store\node1\RanScheduler.TestJobs\
```

## 清理

```powershell
# 停止集群
.\scripts\stop-cluster.ps1

# 清空 Worker DLL 缓存
Remove-Item .\dll-cache\* -Recurse -Force

# 清空 Leader DLL 存储（谨慎操作）
Remove-Item .\dll-store\node1\* -Recurse -Force
```

## 故障排查

| 问题 | 解决方法 |
|------|----------|
| Worker 无法下载 DLL | 检查 Leader gRPC 服务是否启动 (`logs\node1.log`) |
| DLL 找不到 | 确认 DLL 已复制到 `dll-store\node1\{AssemblyName}\` 目录 |
| 哈希不匹配 | 删除 Worker 缓存 `dll-cache\{nodeId}\{AssemblyName}\` 强制重新下载 |
