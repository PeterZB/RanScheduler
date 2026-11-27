# Docker 部署（开源引擎）

一个 compose 文件拉起 **MySQL 8 + 引擎（单机数据库模式）**，用于本地演示与单机部署。

## 快速开始

```bash
# 1) 设置数据库口令（compose 会把它同时用作 MySQL root 与引擎连接串）
export MYSQL_ROOT_PASSWORD='换成强口令'

# 2) 构建并启动
docker compose -f deploy/docker-compose.yml up -d --build

# 3) 看引擎日志（首次启动会自动建表并应用 schema 迁移）
docker compose -f deploy/docker-compose.yml logs -f engine
```

PowerShell：

```powershell
$env:MYSQL_ROOT_PASSWORD = '换成强口令'
docker compose -f deploy/docker-compose.yml up -d --build
```

停止：`docker compose -f deploy/docker-compose.yml down`；连数据一起删加 `-v`。

## 里面有什么

| 服务 | 镜像 / 构建 | 端口 | 数据 |
|---|---|---|---|
| `mysql` | `mysql:8.0` | 3306 | 命名卷 `mysql-data` |
| `engine` | `deploy/engine/Dockerfile`（多阶段，net8.0） | 6000（Admin gRPC） | `engine-logs`、`dll-store` |

引擎配置来自 `deploy/config/engine.template.yaml`，启动时由 entrypoint 把
`RANSCHEDULER_DB_PASSWORD` 渲染进 `/app/config/engine.yaml`——镜像和仓库里都没有明文口令。

## 首次启动会做什么

1. 等 MySQL 健康（`mysqladmin ping`）；
2. 引擎启动 → `schema_migrations` 建表并应用迁移（日志出现
   `[Schema] applied migration 1 (baseline-schema)`）；
3. 每 6 小时按 `assignment_retention_days` / `log_retention_days` 清理历史行（见配置模板）。

## 运维要点

- **升级**：`git pull` → `docker compose -f deploy/docker-compose.yml up -d --build`；schema 迁移在启动时自动执行。
- **备份**：`docker compose exec mysql sh -c 'exec mysqldump -uroot -p"$MYSQL_ROOT_PASSWORD" ran' > ran-backup.sql`
- **恢复**：`docker compose exec -T mysql sh -c 'exec mysql -uroot -p"$MYSQL_ROOT_PASSWORD" ran' < ran-backup.sql`
- **日志**：`docker compose logs -f engine`；文件日志在 `engine-logs` 卷里。
- **安全**：3306 只应暴露给内网；生产建议去掉 `ports` 里的 3306 映射，只让 engine 通过 compose 网络访问 MySQL。

## 已知限制

- 本组合只覆盖"引擎 + MySQL"。没有 TLS、没有反向代理；需要时由部署侧自行加一层。
- 容器内没有 `rs`（CLI 是宿主机上的操作入口，通过 Admin gRPC 连 `localhost:6000`）。
- 单机模式不支持多节点；需要 HA 时用 `config/node1-3.yaml` 的三节点拓扑（不在本 compose 范围内）。
