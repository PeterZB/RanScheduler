#!/bin/sh
# 把环境变量里的数据库口令渲染进引擎配置：镜像与仓库里都不出现明文口令。
# 模板/目标路径可覆盖，便于在本机做渲染测试（容器里用默认值即可）。
set -eu

: "${RANSCHEDULER_DB_PASSWORD:?RANSCHEDULER_DB_PASSWORD is required}"

template="${RANSCHEDULER_CONFIG_TEMPLATE:-/app/config/engine.template.yaml}"
target="${RANSCHEDULER_CONFIG_TARGET:-/app/config/engine.yaml}"

# sed 的替换串里 / & | 需要转义，否则口令里的这些字符会把 sed 表达式弄坏
escaped=$(printf '%s' "$RANSCHEDULER_DB_PASSWORD" | sed -e 's/[\/&|]/\\&/g')
sed "s|__DB_PASSWORD__|$escaped|g" "$template" > "$target"

exec "$@"
