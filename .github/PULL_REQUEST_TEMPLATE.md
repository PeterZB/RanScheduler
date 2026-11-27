## 变更说明

<!-- 这个 PR 解决什么问题？给评审者一段能独立看懂的背景。 -->

## 变更类型

- [ ] 修复（fix）
- [ ] 功能（feat）
- [ ] 文档（docs）
- [ ] 重构 / 性能（refactor / perf）
- [ ] 构建 / CI（build / ci）

## 影响面

- [ ] 引擎（Core / 调度 / 集群 / 存储）
- [ ] CLI（`rs`）
- [ ] 文档 / 脚本

## 验证

- [ ] `powershell -ExecutionPolicy Bypass -File scripts/ci.ps1` 通过
- [ ] 相关单元测试 / 回归脚本通过（写明命令与断言数）
- [ ] 新增行为有对应断言；没有断言的改动说明了原因
- [ ] 反向验证过（撤掉修复后，对应测试或断言应当失败）

## 检查项

- [ ] `scripts/*.ps1` 仍是 UTF-8 with BOM（`scripts/check-script-encoding.ps1`）
- [ ] 没有把维护者本地文档或私有组件加入版本控制
- [ ] 提交标题符合 `type(scope): summary`
- [ ] 行为变化已更新 `README.md` / `README.zh-CN.md` 或 `CHANGELOG.md`
