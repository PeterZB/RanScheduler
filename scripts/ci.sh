#!/usr/bin/env bash
# RanScheduler CI 门禁（Linux / macOS）：还原 → 编译主解决方案 → 跑单元测试。
# 与 scripts/ci.ps1 的主解决方案判定一致；任一步失败即以非 0 退出。
#
#   bash scripts/ci.sh [Debug|Release]
set -euo pipefail

configuration="${1:-Debug}"
repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
main_solution="$repo_root/RanScheduler.sln"

cd "$repo_root"
echo "dotnet $(dotnet --version)"

echo "==> 还原 RanScheduler.sln"
dotnet restore "$main_solution"

echo "==> 编译 RanScheduler.sln"
dotnet build "$main_solution" -c "$configuration" --no-restore

echo "==> 单元测试 RanScheduler.Core.Tests"
dotnet test "$repo_root/RanScheduler.Core.Tests/RanScheduler.Core.Tests.csproj" \
    -c "$configuration" --no-build

echo "CI 通过"
