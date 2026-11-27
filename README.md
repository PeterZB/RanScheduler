**English** | [简体中文](README.zh-CN.md)

# RanScheduler

A .NET distributed job scheduler: Cron scheduling, Memory / SingleDb / Distributed modes, leader election with job distribution, and a terminal CLI (`rs`) that drives engines over Admin gRPC.

[![License: LGPL-3.0-or-later](https://img.shields.io/badge/license-LGPL--3.0--or--later-blue.svg)](LICENSE)
[![.NET 8 | 9 | 10](https://img.shields.io/badge/.NET-8%20%7C%209%20%7C%2010-512BD4.svg)](https://dotnet.microsoft.com)
[![Node.js >= 18](https://img.shields.io/badge/Node.js-%3E%3D18-339933.svg)](https://nodejs.org)

**Version 0.2.0** · Windows-first, runs on Linux and macOS · [LGPL-3.0-or-later](LICENSE)

## Table of contents
- [Features](#features)
- [Repository layout](#repository-layout)
- [Prerequisites](#prerequisites)
- [Quick start](#quick-start)
- [CLI reference](#cli-reference)
- [Configuration](#configuration)
- [Job types](#job-types)
- [Operations](#operations)
- [Development and testing](#development-and-testing)
- [Troubleshooting](#troubleshooting)
- [License and community](#license-and-community)

## Features
| Capability | Details |
|---|---|
| Cron scheduling | 6-field Cron (`second minute hour day month weekday`) with second-level precision. |
| Three run modes | `0` Memory (no database), `1` SingleDb (one process + database), `2` Distributed (Leader/Worker cluster). |
| Leader election & distribution | Leader elected with an optimistic lock in the shared database; jobs distributed with `RoundRobin`, `LeastTasks`, `ConsistentHash` or `Random`. |
| Job types | In-process **memory** jobs, remote **HTTP** calls, and **DLL** entry points loaded from a shared store. |
| Admin gRPC | Every engine exposes an admin service on `node port + 1000` for status, log streaming, task management and shutdown. |
| `rs` CLI | Ink/TypeScript terminal UI: `start`, `monitor`, `status`, `stop`, `logs`, `task`, `trigger`, plus a REPL. |
| Logging | Serilog provider (console + rolling file + optional MySQL sink) and a 1000-entry ring buffer for `rs logs`. |

## Repository layout
| Path | What it is |
|---|---|
| `RanScheduler.Core/` | Engine: scheduling, execution, cluster, Admin gRPC, configuration. |
| `RanScheduler.IJob/` | Job contract (`RanScheduler.Job.dll`) for custom jobs. |
| `RanScheduler.SerilogProvider/` | Serilog logging provider and sinks. |
| `RanScheduler.Console/` | Console host the CLI launches (assembly name `RanScheduler.Test`). |
| `RanScheduler.Starter/` | Alternative starter host; not the main entry point. |
| `RanScheduler.TestJobs/` | Sample jobs and `build.ps1` to publish them into `dll-store/`. |
| `RanScheduler.Core.Tests/` | xUnit test suite for the engine. |
| `RanScheduler.Cli/` | The `rs` CLI (Node.js/TypeScript + Ink). |
| `config/` / `deploy/` / `scripts/` | Ready-to-run YAML configs, Docker assets, CI and regression scripts. |

## Prerequisites
| Requirement | Version | Needed for |
|---|---|---|
| .NET SDK | 8, 9 or 10 | Building/running the engine from source, `scripts/ci.ps1`, bundled `rs.exe`. |
| Node.js | >= 18 | Building and running the `rs` CLI. The CLI test suite needs >= 22.15 (`node:test` glob + `module.registerHooks`). |
| MySQL | 8 (or SQL Server / PostgreSQL / SQLite / Oracle for mode `1`) | Modes `1` and `2` only; memory mode needs no database. |
| Docker + Compose | any recent version | The optional Docker path. |

All examples use PowerShell from the repository root. In bash, replace `$env:NAME = "value"` with `export NAME=value` and use forward slashes.

## Quick start

### 1. Build and install the CLI
```powershell
cd RanScheduler.Cli
npm ci
npm run build      # tsup -> dist/cli.js (admin.proto is inlined)
npm link           # same as: npm run link; puts `rs` on PATH
cd ..
rs status
```
`npm run build` alone does **not** put `rs` on PATH. If `rs` is still not found, put the npm global prefix (usually `%APPDATA%\npm` on Windows) on PATH and reopen the terminal. Without linking, use `npm run dev -- status` (runs the TypeScript sources through tsx) or `npm run rs -- status` (runs the built `dist/cli.js`).

### 2. Memory mode (no database)
```powershell
rs start config/memory.yaml
rs status
rs task add --name hello --cron "0/10 * * * * ?" --type memory
rs task list
rs logs --plain --seconds 5
rs stop
```
`rs start` without a config opens the interactive setup wizard on a source checkout; pass a config file in scripts. Memory tasks live in the engine process and disappear on restart. Jobs created with `rs task add` go through Admin gRPC and are scheduled immediately — no restart needed.

### 3. Single-database mode (MySQL)
Create the database once (`mysql -u root -p -e "CREATE DATABASE IF NOT EXISTS ran CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;"`); the engine creates and migrates its own tables at startup. Set `db.conn_str` in `config/single.yaml` (it ships empty):
```yaml
mode: 1
db:
  log_enabled: false
  type: MySql
  conn_str: "Server=localhost;Port=3306;Database=ran;Uid=root;Pwd=<password>;"
```
```powershell
rs start config/single.yaml
rs status
rs task add --name demo --type http --url https://example.com/hook --cron "0/10 * * * * ?"
rs logs --plain --seconds 5
rs stop
```
Schema migrations run automatically; the log shows `[Schema] applied migration ...`.

### 4. Three-node distributed cluster
All three nodes must reach the same MySQL database. `config/node1.yaml`–`config/node3.yaml` use the placeholder `Pwd=your_password`; edit them or let the cluster script inject a temporary copy:
```powershell
powershell -ExecutionPolicy Bypass -File scripts/start-cluster.ps1 -MySqlPassword "<db-password>" -NoSeedDemo
rs status
rs monitor
powershell -ExecutionPolicy Bypass -File scripts/stop-cluster.ps1
```
Or start each node yourself: `rs start config/node1.yaml`, then `node2.yaml` and `node3.yaml` in other terminals; stop everything with `rs stop --all`.
- Ports: node `5001`/`5002`/`5003`, Admin `6001`/`6002`/`6003`.
- Every node runs its own time wheel for local memory jobs; only the Leader schedules and distributes DLL/HTTP jobs, and Workers execute the assignments.
- Keep `cluster.nodes` identical on every node, and make each `node_address` reachable by the others.
- `-NoSeedDemo` starts with an empty scheduler; omit it to seed three built-in demo jobs.

### 5. Optional: single-file `rs.exe` and Docker
Build a self-contained Windows x64 `rs.exe` (~189 MB) that embeds the engine:
```powershell
cd RanScheduler.Cli
npm run bundle      # needs .NET SDK; pkg also needs `patch` on PATH (ships with Git)
.\bin\rs.exe start  # first run extracts the engine to %USERPROFILE%\.ranscheduler
.\bin\rs.exe status
.\bin\rs.exe stop
```
The target machine needs no .NET SDK, runtime or repository. First start extracts ~137 MB and takes about 13 seconds; later starts reuse the cache (about 4 seconds). `npm run pkg` builds a smaller (~60 MB) CLI-only exe whose `start` still needs a repository checkout and .NET SDK.

Docker runs MySQL 8 plus one single-database engine:
```powershell
$env:MYSQL_ROOT_PASSWORD = "<strong-password>"
docker compose -f deploy/docker-compose.yml up -d --build
docker compose -f deploy/docker-compose.yml logs -f engine
docker compose -f deploy/docker-compose.yml down
```
The compose file publishes MySQL `3306` and engine Admin gRPC `6000` (node port `5000` + 1000); the engine config is rendered from `deploy/config/engine.template.yaml`. See [deploy/README.md](deploy/README.md) for backup, restore and upgrade.

## CLI reference

### Commands
| Command | What it does | Main flags |
|---|---|---|
| `rs start [CONFIG]` | Start an engine in the background (detached). | `--config FILE`, `-c FILE`; `--foreground` / `--attach` / `-f` keeps it in the terminal |
| `rs restart [CONFIG]` | Stop and start one node again. | `--config FILE`, `-c FILE` |
| `rs status` | One-shot table of running local nodes (role, state, uptime, jobs, PID). | — |
| `rs monitor` | Full-screen dashboard: nodes, jobs, logs, system metrics. | Keys `1`–`4`, `Q` to quit |
| `rs stop` | Stop one running node; with several nodes, choose explicitly. | `--node NODE`, `--all`, `--force` |
| `rs logs` | Stream the engine log (Admin gRPC buffer). | `--node`/`-n NODE`, `--plain`, `--seconds N` |
| `rs task add` | Create a job through Admin gRPC; the engine schedules it at once. | `--name`/`-n`, `--cron`/`-c`, `--type`/`-t`, `--description`/`-d`, `--nodes`, `--retry`, `--node`; HTTP/DLL flags below |
| `rs task list` | List jobs the engine would schedule now. | `--node NODE` |
| `rs task rm` | Delete a job and its HTTP config row. | `--id`/`-j JOBID`, `--node NODE` |
| `rs trigger` | Fire a job once immediately. | `--job`/`-j ID`, `--node`/`-n NODE` |
| `rs` | Interactive REPL (type `help` for the built-in command list). | — |

`--config` and a positional path are equivalent (`rs start config/single.yaml` = `rs start --config config/single.yaml`); bare names resolve under `config/`, then the repository root, then the current directory. `-c` means “config” for `start`/`restart` and “cron” for `task add`. `rs stop` refuses to guess when several nodes run: use `--node` or `--all`.

### Examples
```powershell
rs start config/single.yaml
rs start config/single.yaml --foreground
rs status
rs monitor
rs logs --node node-01
rs logs --plain --seconds 30 > node01.log
rs task list --node node-01
rs task add --name hello --cron "0/10 * * * * ?" --type memory
rs trigger --job 179103898639743
rs restart --config config/node1.yaml
rs stop --node node-02
rs stop --all --force
```

### Admin gRPC port convention
The Admin service listens on **node port + 1000**:

| Node port | Admin gRPC |
|---|---|
| 5000 | 6000 |
| 5001 | 6001 |
| 5002 | 6002 |
| 5003 | 6003 |

`rs status`, `rs monitor`, `rs logs`, `rs task`, `rs trigger` and `rs stop` all use that port. The server binds `0.0.0.0` with insecure credentials, so expose it only on a trusted network or behind a firewall.

## Configuration

### Top-level sections
| Section | Purpose |
|---|---|
| `mode` | Engine mode: `0` Memory, `1` SingleDb, `2` Distributed. |
| `job` | Execution policy: concurrency, timeout, deadlock detection, retry, retention, failure webhook. |
| `db` | Database type and connection string (modes `1`/`2`). |
| `cluster` | Node identity, node list, election and distribution tuning, DLL storage. |

### `job`, `db` and `cluster` fields
| Key | Default | Meaning |
|---|---|---|
| `job.max_concurrency` | `20` | Maximum concurrent job executions. |
| `job.time_out` | `300` | Per-execution timeout, seconds. |
| `job.dead_lock_detection` | `600` | Deadlock threshold, seconds; `0` disables it. |
| `job.retry` | `3` retries / `10` s delay / backoff on | Retry count, delay and exponential backoff (`retries`, `delay`, `exponential_backoff`). |
| `job.failure_webhook_url` | empty | POST target for a job that finally fails; empty disables notifications. |
| `job.assignment_retention_days` / `log_retention_days` | `30` | Keep finished assignment rows and `scheduler_logs` this long; `0` = forever. |
| `job.cleanup_interval_hours` / `cleanup_batch_size` | `6` / `1000` | Retention cleanup loop interval and rows deleted per batch. |
| `db.type` | `MySql` | `MySql`, `SqlServer`, `PostgreSQL`, `Sqlite` or `Oracle`; SQLite is accepted in mode `1` only. |
| `db.log_enabled` | `false` | Enable database log handling where supported. |
| `db.conn_str` | empty | Connection string; required for modes `1` and `2`. |
| `cluster.node_id` | — | Unique node id (letters, digits, `_`, `-`); required in mode `2`. |
| `cluster.node_address` | — | This node as `host:port`; also fixes the Admin port (`+1000`). |
| `cluster.nodes` | — | All cluster members as `host:port`; required in mode `2`. |
| `cluster.heartbeat_interval` | `5` | Heartbeat interval, seconds. |
| `cluster.election_timeout` | `30` | Leader lock TTL, seconds; must exceed the heartbeat. |
| `cluster.distribution_strategy` | `LeastTasks` | `RoundRobin`, `LeastTasks`, `ConsistentHash` or `Random`. |
| `cluster.dll_storage.type` | — | Only `SharedFolder` is implemented. |
| `cluster.dll_storage.config.path` | — | Shared directory holding `<assembly>/<hash>.dll`; `./dll-store/node1` in the samples. |

Additional optional keys: `node_offline_seconds` (15), `assignment_lease_seconds` (300), `max_assignment_retries` (3), `assignment_misfire_grace_seconds` (300), `grpc_call_timeout_seconds` (10), `dll_download_timeout_seconds` (300), `dll_versions_to_keep` (5).

### Compact example
```yaml
mode: 2                  # 0 = memory, 1 = single DB, 2 = distributed
job:
  max_concurrency: 100
  time_out: 300
  dead_lock_detection: 600
  retry:
    retries: 3
    delay: 10
    exponential_backoff: false
db:
  log_enabled: false
  type: MySql
  conn_str: "Server=localhost;Port=3306;Database=ran;Uid=root;Pwd=your_password;"
cluster:
  node_id: "node-01"
  node_address: "localhost:5001"
  nodes:
    - "localhost:5001"
    - "localhost:5002"
    - "localhost:5003"
  heartbeat_interval: 5
  election_timeout: 30
  distribution_strategy: "LeastTasks"
  dll_storage:
    type: "SharedFolder"
    config:
      path: "./dll-store/node1"
```
Use `mode: 0` and omit `db`/`cluster` for memory mode, or `mode: 1` with `db` for single-database mode. Ready-made files: [config/memory.yaml](config/memory.yaml), [config/single.yaml](config/single.yaml), [config/node1.yaml](config/node1.yaml)–[config/node3.yaml](config/node3.yaml), and the fully commented [config/schedule.example.yaml](config/schedule.example.yaml).

### Jobs are not declared in YAML
Configuration only covers the four sections above. **Jobs do not live in YAML**: create them with `rs task add` through Admin gRPC, or insert rows into the `RanTimeJob` table directly. HTTP request settings are stored next to the job, and DLL jobs reference an assembly already present in the DLL store.

## Job types
HTTP and DLL jobs are meant for database-backed modes (`1`/`2`); memory mode runs in-process jobs only.
- **memory** — in-process delegate, no persistence: `rs task add --name hello --cron "0/10 * * * * ?" --type memory`.
- **http** — remote call, method defaults to `GET`: `rs task add --name ping --cron "0/30 * * * * ?" --type http --url https://example.com/health --method GET` (add `--headers`, `--body`, or `--auth basic|bearer|apikey --auth-user ... --auth-secret ...`; authenticated secrets require `RANSCHEDULER_HTTP_AUTH_KEYS` on the engine).
- **dll** — assembly entry point: `rs task add --name dlljob --cron "0/0 * * * * ?" --type dll --assembly RanScheduler.TestJobs --handler RanScheduler.TestJobs.Jobs.HelloWorldJob::ExecuteJob`; the assembly must already be in the configured DLL store (see `RanScheduler.TestJobs/build.ps1` and [dll-store/README.md](dll-store/README.md)).

## Operations
| Item | Where |
|---|---|
| Config and logs (source checkout) | `<repo>/config`, `<repo>/logs` (`<nodeId>.log`, `.err`, `.pid`, `.config`). |
| Data directory (packaged `rs.exe`, no repo) | `%USERPROFILE%\.ranscheduler`; override with `RANSCHEDULER_DATA_DIR`. The embedded engine extracts to `engine/0.2.0/`. |
| CLI log stream | Admin gRPC ring buffer (last 1000 entries); `rs logs --plain --seconds N` is the script-friendly form. |
| Engine file logs | Serilog daily rolling file `logs/ranscheduler-YYYYMMDD.log`, 7 files retained. |
| Slow-start diagnostics | `RANSCHEDULER_TIMING=1` prints `[timing]` phases to stderr (`$env:RANSCHEDULER_TIMING = "1"` in PowerShell, `export RANSCHEDULER_TIMING=1` in bash). |

**Stop order:** stop the CLI/monitor (`Ctrl+C` or `Q`), then the engines (`rs stop`, `rs stop --all`, or `rs stop --node NODE`), then MySQL or `docker compose down`. `rs stop` requests a graceful shutdown, waits up to 15 seconds, then kills the process tree so no orphan keeps the Admin port busy.

For database backup/restore and upgrades, follow the commands in [deploy/README.md](deploy/README.md) (and the Docker section above: `up -d --build` re-applies schema migrations on start).

## Development and testing
One gate runs what CI runs — script encoding/version checks, solution restore/build, engine unit tests, then CLI build and CLI tests:
```powershell
powershell -ExecutionPolicy Bypass -File scripts/ci.ps1
```
CLI tests can also run directly; the suite needs Node.js >= 22.15:
```powershell
cd RanScheduler.Cli
npm ci
npm run build
npm test        # node --import tsx --test "test/unit/**/*.test.ts" "test/e2e/**/*.test.ts"
```
The equivalent PowerShell entry point is `powershell -ExecutionPolicy Bypass -File scripts/test-cli.ps1` (`-UnitOnly`, `-E2EOnly`, `-RealEngine`). Package scripts are `test`, `test:unit`, `test:e2e` and `test:real`; the last one runs the real-engine regression in `scripts/test-cli-engine.ps1`.

## Troubleshooting
| Symptom | Likely cause / fix |
|---|---|
| `EADDRINUSE` / “address already in use” on start | Node or Admin port is taken. Check `netstat -ano \| findstr :6001`; stop the old node (`rs status`, `rs stop --all`) or change `cluster.node_address`. |
| `Config file not found` | Path/name is wrong. Bare names resolve under `config/`; packaged builds use the data directory. Check the `.yaml` extension and quote paths with spaces. |
| `No nodes running` | The CLI only sees local `logs/*.pid` files. Start an engine first, or make the CLI and engine use the same data directory. |
| MySQL `Connection refused` / access denied | Check `Get-Service MySQL80`, the host/port/password in `db.conn_str`, that the database exists, and firewall rules. |
| `rs status` is slow | Usually the engine cannot reach MySQL. Admin calls have an 8-second deadline and report it; fix the database rather than the CLI. |
| `admin.proto not found` when launching `rs.exe` | Old pkg build. Rebuild with `npm run pkg` or `npm run bundle`; the proto is now inlined into the bundle. |
| Paste does nothing in the REPL/wizard | Old `dist/cli.js`. Run `npm run build` and retry; make sure the terminal does not intercept bracketed paste. |
| `rs logs` reports “Raw mode is not supported” | It needs a TTY. Use `rs logs --plain --seconds 30`. |
| DLL task rejected: `Assembly '...' is not in the DLL store` | The engine looks under `cluster.dll_storage.config.path/<assemblyName>/<hash>.dll`. Point the path at the real shared folder or publish with `RanScheduler.TestJobs/build.ps1`. |

## License and community
RanScheduler is released under **LGPL-3.0-or-later**; version 0.1.0 was published under MIT and that grant cannot be revoked.
- License texts: [LICENSE](LICENSE), [LICENSE.GPL-3.0](LICENSE.GPL-3.0); third-party code and dependencies: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)
- Changes: [CHANGELOG.md](CHANGELOG.md)
- Contributing: [CONTRIBUTING.md](CONTRIBUTING.md) and [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)
- Security: report vulnerabilities privately as described in [SECURITY.md](SECURITY.md), not in a public issue.
