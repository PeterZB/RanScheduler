# 贡献指南

## 环境

- .NET SDK 8 / 9 / 10（引擎库与 Starter 都是多目标 `net8.0;net9.0;net10.0`）
- Node.js ≥ 18（CLI 构建；跑 CLI 测试需要 ≥ 22.15）
- MySQL 8（只有持久化 / 集群的真机回归需要，纯单元测试不需要）

## 本地门禁

改完先跑与 CI 完全相同的门禁，任一步失败即非 0 退出：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/ci.ps1
```

顺序是：脚本编码与语法门禁 → 版本号一致性 → 编译 `RanScheduler.sln` → 跑 `RanScheduler.Core.Tests` →
编译 CLI → 跑 CLI 单元 / mock-gRPC E2E 测试。

Linux / macOS 上至少保证下面这条通过（不含 CLI 部分）：

```bash
bash scripts/ci.sh
```

## 约定

- **不要提交真实口令 / 密钥。** 数据库口令走环境变量（见 `SECURITY.md`），配置样例一律用占位符。
- **`scripts/*.ps1` 含非 ASCII 时必须存为 UTF-8 with BOM。** Windows PowerShell 5.1
  会按系统 ANSI 代码页解码无 BOM 的脚本，中文乱码后引号配错，整个脚本在解析期失败。
  `scripts/check-script-encoding.ps1` 是 CI 的第一步，专门拦这个。
- **本仓库只发布开源引擎、宿主、CLI 与回归资产。** 维护者本地的文档与私有组件不随仓库分发，
  不要把它们加入版本控制。
- **正确性修复要留证据。** 先写清缺陷与触发条件，再写修法，最后给出可复现的验证
  （单元测试或回归脚本）。反向验证（撤掉修复后测试应失败）比正向通过更有说服力。
- 提交信息用 `类型(范围): 简短描述`，例如 `fix(cluster): resolve the live leader and drop stale leader rows`。
- **许可证：LGPL-3.0-or-later。** 提交代码即表示同意按仓库当前的 [LICENSE](LICENSE) 授权；
  历史版本曾以 MIT 发布，其授权不可撤销。若不同意当前许可证，请不要提交。

## Issue 与 PR

- 提交 Issue 前先看模板（`.github/ISSUE_TEMPLATE/`）：Bug 报告要求写清版本、目标框架与运行模式，
  日志请去掉口令、JWT 密钥与完整连接串。
- PR 模板在 `.github/PULL_REQUEST_TEMPLATE.md`，其中"验证"一节要求给出命令与断言数，
  并尽量做反向验证（撤掉修复后对应断言应当失败）。
- 参与社区前请阅读 [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)；安全问题的报告方式见 [SECURITY.md](SECURITY.md)。

## 提交前检查

1. `scripts/ci.ps1` 通过；
2. 新增行为有对应测试或回归脚本断言；
3. `README.md` / `README.zh-CN.md` 与代码一致，不写代码里不存在的路径或命令。
