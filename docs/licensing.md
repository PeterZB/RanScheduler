# 许可证与合规说明

> 项目当前版本采用 **LGPL-3.0-or-later**。本文解释它覆盖什么、使用者需要做什么。
> 它不是法律意见；正式商用请咨询律师。

> **说明**：`licenses/GPL-3.0.txt` 是 LGPLv3 所引用的 GPLv3 基础文本，**不是第二个可选许可证**。

## 1. 覆盖范围

| 部分 | 许可证 |
|---|---|
| `RanScheduler.Core`、`RanScheduler.IJob`、`RanScheduler.SerilogProvider` | LGPL-3.0-or-later |
| `RanScheduler.Console`、`RanScheduler.Starter`、`RanScheduler.TestJobs` | LGPL-3.0-or-later |
| `RanScheduler.Cli`（Node/TypeScript） | LGPL-3.0-or-later |
| API 契约 `RanScheduler.Core/Proto/admin.proto` | LGPL-3.0-or-later |
| 文档（`docs/`、`README.md`、`site/`） | 随项目，除非另有说明 |

第三方代码保留原许可证：`RanScheduler.Core/Cron/CronExpression.cs` 来自 Quartz.NET，
采用 Apache-2.0，详见 [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)。

## 2. 使用者需要遵守什么

LGPL-3.0 允许商业软件**动态链接**本库，而不要求你的应用开源。你需要：

1. **保留版权与许可证声明**（本仓库的 `LICENSE`、`licenses/GPL-3.0.txt`、`THIRD-PARTY-NOTICES.md`）；
2. **允许替换/重新链接**：以 DLL/NuGet 方式引用时，用户可以改用修改后的库替换原库；
   不要把库静态合并进不可替换的单体二进制；
3. **提供对应源代码**：分发二进制时，附上本库的源代码，或提供可获取源代码的书面承诺；
4. 修改本库并分发时，修改部分同样按 LGPL-3.0 开放。

CLI 的单文件 `rs.exe` 内嵌了引擎，属于“分发组合作品”：我们同时提供完整源码，
使用者仍可重新构建、替换其中的 LGPL 部分。

## 3. 历史版本

本版本起采用 LGPL-3.0-or-later；v0.1.0 及更早版本以 **MIT** 发布，其 MIT 授权不可撤销，
已获得的 MIT 副本仍可按 MIT 使用。新版本不再提供 MIT 授权。

## 4. 为什么选 LGPL 而不是 MIT / GPL

- **MIT**：最宽松，但无法要求分发的修改回馈，也难以形成持续维护的边界；
- **GPL**：要求链接方整体开源，对商业集成的限制更强；
- **LGPL**：允许闭源应用动态链接，同时要求库本身的修改回馈，
  适合“开放引擎 + 独立应用”的集成方式（Qt、FFmpeg 的部分组件也采用类似思路）。

## 5. 常见问题

**Q：我在公司内部使用引擎，需要开源我的业务代码吗？**

不需要。内部使用不构成分发；即使分发，只要动态链接并满足第 2 节条件，业务代码仍可闭源。

**Q：我能把引擎静态编译进我的程序吗？**

技术上可以，但 LGPL 要求用户能够替换该部分；静态合并通常不满足，建议保持 DLL 引用。

**Q：修改引擎后必须公开吗？**

只修改、不对外分发时不需要。对外分发修改后的引擎，修改部分需按 LGPL-3.0 开放。

**Q：分发时源码要提供到什么程度？**

提供对应版本的引擎源码即可；如果以 DLL 形式分发，应保留可替换性，并让接收方能够取得源码。
