# RanScheduler

[![License](https://img.shields.io/badge/License-LGPL--3.0--or--later-blue.svg)](LICENSE)

[简体中文](README.md) | [English](README.en.md)

RanScheduler is a .NET Cron job scheduler with a built-in CLI (`rs`): start an engine, add jobs, inspect status, stream logs and open a terminal dashboard — all from one command.

- Three modes: in-memory / single-node database / multi-node cluster
- Job types: Memory, HTTP, DLL, Python, Go, Java
- CLI + Admin gRPC for local development, single-machine deployment and distributed scheduling

---

## Quick start

### Option A: use the single-file package (Windows / Linux)

If you already have a packaged CLI, put it anywhere and run it. **The target machine does not need the .NET SDK, Node.js or a database.**

Windows:

```powershell
.\rs.exe start                 # starts in in-memory mode by default
.\rs.exe task add --name hello --cron "0/10 * * * * ?"
.\rs.exe status
.\rs.exe monitor
```

Linux (download `RanScheduler-0.2.2-linux-x64.tar.gz`):

```bash
tar -xzf RanScheduler-0.2.2-linux-x64.tar.gz
cd RanScheduler-0.2.2-linux-x64
chmod +x rs
./rs start
./rs status
```

The Linux package also loads `rs.env` automatically for the data and temp directories. Commands are the same as on Windows; use `rs` instead of `rs.exe`.

### Option B: build the single-file executable from source

Requires .NET SDK 8/9/10 and Node.js ≥ 18:

```powershell
cd RanScheduler.Cli
npm ci
npm run bundle
.\bin\rs.exe start
```

`bundle` produces a self-contained `bin\rs.exe` with the engine embedded. Use it for every command:

```powershell
.\bin\rs.exe task add --name hello --cron "0/10 * * * * ?"
.\bin\rs.exe status
```

> The examples below use `rs`. If you use `.\bin\rs.exe`, replace `rs` with that path.

### Run your first job

```powershell
rs start
rs task add --name hello --cron "0/10 * * * * ?"
rs status
rs monitor
```

> When running from source, `rs start` opens the setup wizard. The single-file build starts in memory mode by default; use `rs start --wizard` to open the wizard explicitly.

In-memory jobs and logs live only in the current engine process, so **jobs disappear after a restart**. This mode is for trying the scheduler and CI, not for production.

---

## Common commands

| What you want | Command |
|---|---|
| Start the engine | `rs start` |
| Show status | `rs status` |
| Open the live dashboard | `rs monitor` |
| Add a job | `rs task add --name hello --cron "0/10 * * * * ?"` |
| List jobs | `rs task list` |
| Trigger a job manually | `rs trigger --job <jobId>` |
| Show execution history | `rs task history <jobId>` |
| Pause / resume a job | `rs task disable --id <jobId>` / `rs task enable --id <jobId>` |
| Update a job | `rs task update --id <jobId> --cron "0/5 * * * * ?"` |
| Stream logs | `rs logs --plain --seconds 5` |
| Stop the engine | `rs stop` |

See [CLI usage](https://peterzb.github.io/RanScheduler/#/cli) for all options.

---

## Job types

```powershell
# In-memory job (default; lost on restart)
rs task add --name hello --cron "0/10 * * * * ?"

# HTTP job
rs task add --name hook --cron "0/30 * * * * ?" `
  --type http --url "https://example.com/hook" --method POST

# DLL job
rs task add --name dll-job --cron "0/30 * * * * ?" `
  --type dll --assembly My.Jobs `
  --handler "My.Jobs.Ping::Run"

# Python job
rs task add --name py-job --cron "0/30 * * * * ?" `
  --type python --script "D:\jobs\sample.py"

# Go job (precompiled binary)
rs task add --name go-job --cron "0/30 * * * * ?" `
  --type go --binary "D:\jobs\sample-job.exe"

# Java job (process mode)
rs task add --name java-job --cron "0/30 * * * * ?" `
  --type java --jar "D:\jobs\sample-job.jar"
```

The Python / Go / Java protocol, SDK and samples are available under `tools/external-jobs/` and in the [CLI docs](https://peterzb.github.io/RanScheduler/#/jobs).

---

## Three modes

| Mode | Best for | Notes |
|---|---|---|
| In-memory | First try, CI, demos | No database; jobs are lost after restart |
| Single-node database | Long-running single machine | MySQL / SQLite persists jobs and history |
| Distributed cluster | Multi-node scheduling and failover | Leader + workers; jobs are distributed automatically |

Configuration guides:

- [Getting started from scratch](https://peterzb.github.io/RanScheduler/#/getting-started)
- [Configuration reference](https://peterzb.github.io/RanScheduler/#/configuration)
- [Three-node local cluster](https://peterzb.github.io/RanScheduler/#/cluster)
- [Docker quick start](deploy/README.md)

---

## Project layout

```text
RanScheduler.Core/             scheduler engine, cluster and Admin gRPC
RanScheduler.IJob/             job plugin contract
RanScheduler.Cli/              CLI entry point `rs` (Node/TypeScript + Ink)
RanScheduler.SerilogProvider/  console / file / MySQL logging
RanScheduler.TestJobs/         sample jobs used by regression tests
deploy/                        Docker and deployment assets
docs/                          documentation
scripts/                       CI, packaging and cluster scripts
```

---

## Development and release

```powershell
# CI: build + unit tests + CLI build/tests
powershell -ExecutionPolicy Bypass -File scripts/ci.ps1

# Build NuGet packages locally
powershell -ExecutionPolicy Bypass -File scripts/release.ps1 -Version 0.2.2
```

Build the CLI separately:

```powershell
cd RanScheduler.Cli
npm ci
npm run build      # CLI only
npm run pkg        # bin/rs.exe (requires local .NET)
npm run bundle     # self-contained single-file build for Windows
npm run bundle:linux  # self-contained single-file build for Linux (bin/rs)
```

---

## Documentation

- [Runnable job examples](examples/README.md)
- [Documentation index](https://peterzb.github.io/RanScheduler/)
- [CLI usage](https://peterzb.github.io/RanScheduler/#/cli)
- [Getting started from scratch](https://peterzb.github.io/RanScheduler/#/getting-started)
- [Configuration and deployment](https://peterzb.github.io/RanScheduler/#/configuration)
- [Operations runbook](https://peterzb.github.io/RanScheduler/#/operations)
- [Architecture](https://peterzb.github.io/RanScheduler/#/architecture)
- [Job types](https://peterzb.github.io/RanScheduler/#/jobs)
- [Job examples](https://peterzb.github.io/RanScheduler/#/job-examples)
- [Web hosting](https://peterzb.github.io/RanScheduler/#/web-hosting)
- [Distributed cluster](https://peterzb.github.io/RanScheduler/#/cluster)
- [Admin API](https://peterzb.github.io/RanScheduler/#/admin-api)
- [Deployment](https://peterzb.github.io/RanScheduler/#/deployment)
- [FAQ](https://peterzb.github.io/RanScheduler/#/faq)

---

## License

This project is licensed under **LGPL-3.0-or-later only**.

- LGPLv3 text: [LICENSE](LICENSE)
- GPLv3 base text referenced by LGPLv3: [licenses/GPL-3.0.txt](licenses/GPL-3.0.txt) (**not a second, alternative license**)
- Third-party code and dependencies: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

See [docs/licensing.md](docs/licensing.md) for licensing boundaries.
