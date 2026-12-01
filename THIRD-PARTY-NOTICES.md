# 第三方代码与许可证声明

本项目（RanScheduler）自 v0.1.0 之后的版本以 **LGPL-3.0-or-later** 发布，见 [LICENSE](LICENSE)
与 [licenses/GPL-3.0.txt](licenses/GPL-3.0.txt)。

## 包含的第三方代码

| 位置 | 来源 | 许可证 | 说明 |
|---|---|---|---|
| `RanScheduler.Core/Cron/CronExpression.cs` | Quartz.NET（Copyright Marko Lahma） | Apache-2.0 | Cron 表达式解析，保留原版权头，未按 LGPL 重新授权 |

## 依赖的第三方库

引擎与 CLI 通过 NuGet / npm 引用第三方库，它们分别遵循各自的许可证，主要包括：

- **.NET**：SqlSugar、YamlDotNet、gRPC（Grpc.Core / Grpc.Net）、Serilog 及其 Sink、MySqlConnector、Dapper、EF Core 等；
- **CLI（Node/TypeScript）**：Ink、React、@grpc/grpc-js、@grpc/proto-loader、tsup/tsx 等。

具体版本与许可证以各包的包元数据（`.csproj` / `package.json` / lock 文件）为准。分发二进制时请保留
各依赖自带的许可证与 NOTICE 文件。

## 历史许可证

本版本起采用 LGPL-3.0-or-later；0.1.0 及更早版本以 **MIT** 发布，其 MIT 授权不可撤销，
已获得的 MIT 副本仍可按 MIT 使用。
本文件随版本更新。

## 许可说明

本项目仅以 **LGPL-3.0-or-later** 授权。`licenses/GPL-3.0.txt` 是 LGPLv3 所引用的 GPLv3 基础文本，不是第二个可选许可证。
