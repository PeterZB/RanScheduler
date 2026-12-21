# 开发与测试

这一页面向要改引擎或 CLI 的人。只使用调度功能的话可以跳过。

## 仓库结构

```text
RanScheduler.Core/             调度、执行、集群、Admin gRPC
RanScheduler.IJob/             任务插件契约（IJob / JobExecuteResult）
RanScheduler.Cli/              命令行入口 rs
RanScheduler.Console/          测试宿主（程序集名 RanScheduler.Test）
RanScheduler.Starter/          启动器
RanScheduler.SerilogProvider/  日志实现
RanScheduler.TestJobs/         回归用 DLL 任务
deploy/                        Docker 与部署资产
scripts/                       CI、发布、集群脚本
```

## 环境

- .NET SDK 8、9 或 10；
- Node.js 18 以上；
- MySQL 只在数据库/集群模式下需要。

## .NET 目标框架

| 项目 | 目标框架 |
|---|---|
| `RanScheduler.Core` / `RanScheduler.Job` / `RanScheduler.SerilogProvider` | `net8.0` / `net9.0` / `net10.0` |
| `RanScheduler.Console` / `RanScheduler.Starter` | `net8.0` / `net9.0` / `net10.0` |
| `RanScheduler.Core.Tests` | `net10.0` |
| `RanScheduler.TestJobs`、`examples/` | `net8.0` |
| `RanScheduler.Cli` | Node.js 18+；单文件版内嵌 `net8.0` 自包含引擎 |

CLI 的 `rs` 运行时是 Node.js（打包后是单文件可执行程序），不是 .NET 程序；它通过 Admin gRPC 连接引擎。引擎库本身同时支持 .NET 8/9/10，宿主项目按自己的目标框架选择即可。

常用命令：

```powershell
# 完整 CI：编码检查、编译、单元测试、CLI 构建与测试
powershell -ExecutionPolicy Bypass -File scripts/ci.ps1

# Core 测试
dotnet test RanScheduler.Core.Tests/RanScheduler.Core.Tests.csproj

# CLI 测试
cd RanScheduler.Cli
npm ci
npm run build
npm test
```

CLI 测试分两类：

- `test/unit`：纯逻辑、参数解析、格式化；
- `test/e2e`：真实 `dist/cli.js` + 进程内 mock Admin gRPC，不需要 .NET 或 MySQL。

`npm run test:real` 会跑真实引擎回归，需要构建好的引擎和配置。

## 执行链路

一条任务进入执行管线后大致经过：

```text
JobReader / Trigger
  → JobExecutorDispatcher
  → TaskSupervisor（并发、超时、取消）
  → 具体执行器
       Memory / Http / Dll / ExternalJobExecutor
  → JobExecuteResult
  → 日志与 assignment 结果
```

关键类：

| 类 | 作用 |
|---|---|
| `JobExecutorDispatcher` | 重试、执行分支、超时和一次任务收尾 |
| `TaskSupervisor` | 并发信号量、超时、取消、重试策略 |
| `JobOutputCapture` | 捕获 DLL 插件方法体的 Console 输出 |
| `ExternalJobExecutor` | Python / Go / Java 进程执行和 request/result 协议 |
| `JobDistributor` | 集群派单，含 AllowedNodes 和运行时能力过滤 |
| `JobRuntimeEligibility` | 任务类型所需运行时的判断 |
| `AdminGrpcService` | CLI 调用的所有 RPC |

## 加一种任务类型

不要在 `JobExecutorDispatcher` 里堆语言判断。正确顺序是：

1. 在 `JobType` 增加枚举值；
2. 增加执行器，返回 `JobExecuteResult`，不要在枚举分支里写业务；
3. 在 Admin 的 AddJob / UpdateJob 里映射字段；
4. 在 CLI 增加 `--type` 参数和帮助文本；
5. 更新 `JobRuntimeEligibility`（如果依赖外部运行时）；
6. 增加单元测试和 mock E2E 用例；
7. 更新文档和示例。

外部语言任务可以复用 `ExternalJobExecutor`：引擎负责进程、超时、日志和结果读取，语言侧只实现 request/result 协议。

## 测试的边界

写测试时先决定要验证哪一层：

- 参数解析、格式化、纯函数：单元测试；
- CLI 命令有没有调用正确的 RPC、发出去的字段对不对：mock Admin E2E；
- 引擎真实执行、数据库、集群行为：Core 测试或真机回归；
- 外部任务：用真实 Python/Go/Java 进程，或者用可执行脚本模拟协议。

不要用 mock 去证明“任务真的执行了”。mock 只能证明调用关系，不能证明执行链路。

## 提交前检查

```powershell
dotnet test RanScheduler.Core.Tests/RanScheduler.Core.Tests.csproj
cd RanScheduler.Cli
npm test
```

如果改了脚本，确认 UTF-8 BOM 要求；如果改了 proto，重新构建 CLI，确认 `dist/admin.proto` 同步。

## 发布构建

```powershell
cd RanScheduler.Cli
npm run build
npm run pkg       # 只含 CLI，需要本机 .NET 才能启动引擎
npm run bundle    # 内嵌引擎的单文件版
```

`bundle` 产物 `bin/rs.exe` 是 Windows Release 包使用的版本；Linux 使用 `npm run bundle:linux` 生成 `bin/rs`。发布包包含可执行文件、`rs.env`、配置、示例和许可证，不再包含 `.cmd` 启动脚本。

NuGet 包使用 `scripts/publish-nuget.ps1` 打包并推送，顺序是 `RanScheduler.Job` → `RanScheduler.Core` → `RanScheduler.SerilogProvider`：

```powershell
$env:NUGET_API_KEY = "<nuget-api-key>"
powershell -ExecutionPolicy Bypass -File scripts/publish-nuget.ps1 -Version 0.2.2
```

当前 NuGet 版本为 `0.2.2`。

## 文档和示例

文档放在 `site/` 会发布到 GitHub Pages；仓库里的 `docs/` 是维护者本地资料，不随站点发布。新增功能时优先更新站点文档和 README，再补维护者笔记。
