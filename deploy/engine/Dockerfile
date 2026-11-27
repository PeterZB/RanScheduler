# RanScheduler 引擎镜像（单机数据库模式，适合 compose 一键启动）
#
# 构建上下文是仓库根目录（见 deploy/docker-compose.yml 的 context: ..）：
#   docker build -f deploy/engine/Dockerfile -t ranscheduler/engine .
#
# 引擎宿主用的是仓库里的 RanScheduler.Console（程序集名 RanScheduler.Test），
# 它对外的角色只是"跑引擎的宿主"；操作入口仍然是 rs（CLI）或 Admin gRPC。

# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish RanScheduler.Console/RanScheduler.Test.csproj -f net8.0 -c Release -o /app --nologo

FROM mcr.microsoft.com/dotnet/runtime:8.0
WORKDIR /app
COPY --from=build /app .
COPY deploy/engine/docker-entrypoint.sh /usr/local/bin/docker-entrypoint.sh
COPY deploy/config/engine.template.yaml /app/config/engine.template.yaml
RUN chmod +x /usr/local/bin/docker-entrypoint.sh && mkdir -p /app/logs /app/dll-store

# 配置里的密码不写进镜像：启动时由 entrypoint 用环境变量渲染到 /app/config/engine.yaml
ENTRYPOINT ["/usr/local/bin/docker-entrypoint.sh"]
CMD ["dotnet", "RanScheduler.Test.dll", "--config", "/app/config/engine.yaml"]
