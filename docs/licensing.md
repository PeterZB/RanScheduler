# 许可证与合规说明

> 项目当前版本起采用 **LGPL-3.0-or-later**。本文解释它覆盖什么、使用者需要做什么，
> 以及企业版组件的授权边界。它不是法律意见，正式商用请咨询律师。

> **说明**：`licenses/GPL-3.0.txt` 是 LGPLv3 所引用的 GPLv3 基础文本，**不是第二个可选许可证**。

## 1. 覆盖范围

| 部分 | 许可证 |
|---|---|
| `RanScheduler.Core`、`RanScheduler.IJob`、`RanScheduler.SerilogProvider` | LGPL-3.0-or-later |
| `RanScheduler.Console`、`RanScheduler.Starter`、`RanScheduler.TestJobs` | LGPL-3.0-or-later |
| `RanScheduler.Cli`（Node/TypeScript） | LGPL-3.0-or-later |
| API 契约 `RanScheduler.Core/Proto/admin.proto` | LGPL-3.0-or-later |
| 文档（`docs/`、`README.md`、`website/`） | 随项目，除另有说明 |
| 企业版 WebAPI / Web 控制台（不随本仓库分发） | 商业授权，见采购合同 |

第三方代码保留原许可证：`RanScheduler.Core/Cron/CronExpression.cs` 来自 Quartz.NET，
采用 Apache-2.0，详见 [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)。

## 2. 使用者需要遵守什么

LGPL-3.0 允许商业软件**动态链接**本库而不要求你的应用开源。你需要：

1. **保留版权与许可证声明**（本仓库的 `LICENSE`、`licenses/GPL-3.0.txt`、`THIRD-PARTY-NOTICES.md`）；
2. **允许替换/重新链接**：以 DLL/NuGet 方式引用时，用户可以用修改后的库替换原库；
   不要把库静态合并进不可替换的单体二进制；
3. **提供对应源码**：分发二进制时，附上本库的源码（或提供可获取源码的书面承诺）；
4. 修改本库并分发时，修改部分同样按 LGPL-3.0 开放。

CLI 的单文件 `rs.exe` 内嵌了引擎，属于"分发组合作品"：我们同时提供完整源码，
使用者仍可重新构建/替换其中的 LGPL 部分。

## 3. 企业版与 LGPL 的关系

企业版 WebAPI / Web 控制台是**独立程序**，通过引用方式使用 LGPL 许可的引擎库，本身保持商业授权。
按 LGPL 的通常理解，这属于"使用库的应用"，只要满足第 2 节的替换与源码条件，企业版无需开源。
若企业版对引擎做了修改并对外分发，修改部分需按 LGPL 开放；建议在合同中明确边界，并由律师复核。

## 4. 历史版本

本版本起采用 LGPL-3.0-or-later；0.1.0 及更早版本以 **MIT** 发布，其 MIT 授权不可撤销，
已获得的 MIT 副本仍可按 MIT 使用。新版本不再提供 MIT 授权。

## 5. 为什么选 LGPL 而不是 MIT / GPL

- **MIT**：最宽松，但无法阻止闭源商用不分发修改（企业版授权难以形成商业闭环）；
- **GPL**：要求链接方整体开源，对商业集成过于激进；
- **LGPL**：允许闭源应用动态链接，同时要求库本身的修改回馈社区，是"开源核心 + 商业企业版"
  的常见折中（Qt、FFmpeg 部分组件等采用类似思路）。

## 6. 常见问题

**Q：我在公司内部使用引擎，需要开源我的业务代码吗？**
不需要。内部使用不构成分发；即使分发，只要动态链接并满足第 2 节条件，业务代码仍可闭源。

**Q：我能把引擎静态编译进我的程序吗？**
技术上可以，但 LGPL 要求用户能够替换该部分；静态合并通常不满足，建议保持 DLL 引用。

**Q：企业版客户需要额外获得什么授权？**
企业版组件按商业合同授权；LGPL 只覆盖开源引擎与 CLI。两者可以同时存在于同一部署中。
企业版合同模板见 [legal/enterprise-eula-template.md](legal/enterprise-eula-template.md)（含席位、试用、SLA 与开源条款）。
