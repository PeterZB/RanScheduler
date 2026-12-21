# 部署

## 选部署方式

| 方式 | 适用场景 | 依赖 |
|---|---|---|
| Release 单文件 zip（Windows） | Windows 上快速起一个节点 | 无 .NET / Node / 数据库 |
| Release 单文件 tar.gz（Linux） | Linux 上快速起一个节点 | 无 .NET / Node / 数据库 |
| 源码构建 | 需要改代码、定制平台、CI | .NET SDK + Node |
| Docker Compose | 引擎 + MySQL 一起跑 | Docker |

## Release 单文件包

GitHub Release 提供 Windows x64 和 Linux x64 单文件包（当前版本 `0.2.2`）。Windows 解压后的目录：

```text
RanScheduler-0.2.2-win-x64\
  rs.exe
  rs.env
  README.txt
  config\memory.yaml
  config\single.yaml
  config\cluster.yaml
  examples\
  licenses\
  LICENSE
```

启动：

```powershell
.\rs.exe start
.\rs.exe status
```

`rs.env` 和 `rs.exe` 放在同一目录，`rs.exe` 启动时自动加载。默认内容：

```text
RANSCHEDULER_DATA_DIR=.\data
TEMP=.\data\tmp
TMP=.\data\tmp
```

相对路径按 `rs.env` 所在目录解析，数据写入解压目录的 `data\`。需要向导：

```powershell
.\rs.exe start --wizard
```

需要单机数据库时，先修改 `config\single.yaml` 里的 `db.conn_str`，然后：

```powershell
.\rs.exe start --config .\config\single.yaml
```

需要三节点集群时，先修改 `config\cluster.yaml` 的 `db.conn_str`；启动 node-01：

```powershell
.\rs.exe start --config .\config\cluster.yaml
```

启动 node-02 / node-03 时，复制 `cluster.yaml`，修改其中的 `node_id` 和 `node_address`，`nodes` 列表保持不变。

## Linux 单文件包

Linux 使用对应的 tar.gz 包，目录结构相同，入口从 `rs.exe` 换成 `rs`：

```bash
tar -xzf RanScheduler-0.2.2-linux-x64.tar.gz
cd RanScheduler-0.2.2-linux-x64
chmod +x rs
./rs start
./rs status
```

`rs.env` 和 `rs` 放在同一目录，启动时自动加载。Linux 的默认内容包含 `TMPDIR`：

```text
RANSCHEDULER_DATA_DIR=./data
TEMP=./data/tmp
TMP=./data/tmp
TMPDIR=./data/tmp
```

单机数据库、集群和配置向导的用法与 Windows 相同，把 `.\rs.exe` 换成 `./rs` 即可。Linux 包是 x64 的，需要目标机器是 x86_64 架构。

## 从源码构建

```powershell
cd RanScheduler.Cli
npm ci
npm run build
npm run bundle          # Windows: bin\rs.exe
npm run bundle:linux    # Linux:   bin/rs
```

`bundle` 会：

1. `dotnet publish` 生成自包含引擎；
2. `npm run build` 生成 CLI bundle；
3. `npm run pkg` / `npm run pkg:linux` 生成对应平台的 CLI；
4. 把引擎作为 footer 追加到 CLI 文件。

产出约 190 MB。首次启动会把内嵌引擎解压到数据目录，之后按版本缓存复用。

在 Linux 上构建时，`npm run bundle:linux` 需要 `bash`、.NET SDK 和 Node.js；产物是可执行的 `bin/rs`。

只想给本机开发用：

```powershell
npm link
rs start --config config\memory.yaml
```

这种方式需要本机有 .NET SDK，因为引擎从仓库源码构建/运行。

## Docker

仓库提供引擎 + MySQL 的 compose 文件：

```powershell
$env:MYSQL_ROOT_PASSWORD = "<strong-password>"
docker compose -f deploy/docker-compose.yml up -d --build
docker compose -f deploy/docker-compose.yml logs -f engine
```

首次启动日志应出现 schema 迁移。停止：

```powershell
docker compose -f deploy/docker-compose.yml down
```

加 `-v` 会连数据卷一起删除，只在确认不要数据时使用。

Docker 部署的细节（端口、卷、备份）以仓库 `deploy/README.md` 为准。

## 端口

| 用途 | 默认端口 |
|---|---|
| 节点 gRPC | 5001 |
| Admin gRPC | 6001 |
| MySQL | 3306 |

集群多节点时按 5001、5002、5003 递增，Admin 对应 6001、6002、6003。

## 生产部署建议

1. 用一个专门的数据库账号，只授予所需库的读写权限，不用 root；
2. 把数据库密码放在环境变量或受控的启动脚本里，不提交到仓库；
3. 把 `logs`、`dll-store`、配置和数据库纳入备份；
4. 只在内网开放 Admin 端口；
5. 外部任务使用独立运行账号，限制可访问目录；
6. 单机模式也要保留配置文件备份，不然升级后很难恢复同样的调度参数。

## 升级

1. 先备份数据库和 DLL 存储；
2. 替换 `rs.exe` 或镜像；
3. 启动时引擎会自动应用未执行的 schema 迁移；
4. 执行 `rs status`、`task list` 和一次手动触发做冒烟；
5. 观察日志中的 `[ERR]` 和迁移记录。

迁移没有自动回滚。需要回滚时，恢复旧二进制并恢复升级前的数据库备份。

## 从内存模式迁到数据库模式

内存模式的任务没有持久化，无法直接“切换”过去。做法是：

1. 准备 MySQL 和单机配置；
2. 用数据库模式启动引擎；
3. 重新用 `task add` 创建任务，或从旧环境导出任务定义后重新导入；
4. 确认新任务执行正常后停止旧的内存实例。

不要指望把 `memory.yaml` 的 `mode` 改成 `1` 就能把已有任务带过去，任务本来就不在文件里。

## 卸载

单文件版没有安装过程，停止引擎后删除目录即可。数据库模式和 Docker 部署需要额外清理数据库/卷；删除前先确认不再需要执行历史。
