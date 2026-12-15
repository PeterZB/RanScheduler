#!/usr/bin/env bash
# Build a single-file CLI with the self-contained engine embedded.
#   npm run bundle:linux
#
# Requires: .NET SDK, Node.js/npm, and (on the build host) the matching pkg target.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

RID="${RANSCHEDULER_RID:-linux-x64}"
FRAMEWORK="${RANSCHEDULER_ENGINE_FRAMEWORK:-net8.0}"

case "$RID" in
  linux-x64) PKG_TARGET="node22-linux-x64"; ENGINE_NAME="RanScheduler.Test"; CLI_OUT="bin/rs" ;;
  linux-arm64) PKG_TARGET="node22-linux-arm64"; ENGINE_NAME="RanScheduler.Test"; CLI_OUT="bin/rs" ;;
  *) echo "Unsupported RID: $RID (supported: linux-x64, linux-arm64)" >&2; exit 2 ;;
esac

echo "==> publish engine ($RID, $FRAMEWORK, self-contained single file)"
dotnet publish '../RanScheduler.Console/RanScheduler.Test.csproj' \
  -c Release -f "$FRAMEWORK" -r "$RID" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -o 'artifacts/engine' --nologo -v q

echo "==> build CLI bundle"
npm run build

echo "==> package CLI ($PKG_TARGET)"
npx pkg dist/cli.js --targets "$PKG_TARGET" --output "$CLI_OUT" --fallback-to-source

echo "==> append engine payload"
node scripts/append-engine.mjs "$CLI_OUT" "artifacts/engine/$ENGINE_NAME"
chmod +x "$CLI_OUT"

echo "==> done: $CLI_OUT"
