# RanScheduler CI 门禁：还原 → 编译（主解决方案 + 付费 WebAPI + CLI）→ 跑单元测试与 CLI 测试。
# 本地与任意 CI 平台共用同一份判定逻辑；任一步骤失败即以非 0 退出。
#
#   pwsh -File scripts/ci.ps1
#
# 参数：
#   -Configuration  生成配置，默认 Debug
#   -WebApiOnly     只编译 WebAPI 解决方案（WebAPI 目录不在本仓库时跳过）
#   -SkipCli        跳过 CLI 编译与 CLI 测试（没装 Node 的机器上用它绕过）
#   -SkipCliTests   只跳过 CLI 测试，仍编译 CLI（想快速验证"能构建"时用）
param(
    [string]$Configuration = "Debug",
    [switch]$WebApiOnly,
    [switch]$SkipCli,
    [switch]$SkipCliTests
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$mainSolution = Join-Path $repoRoot "RanScheduler.sln"
$webApiSolution = Join-Path $repoRoot "RanScheduler.WebAPI/src/RanScheduler.WebAPI.slnx"
$cliDirectory = Join-Path $repoRoot "RanScheduler.Cli"

function Invoke-Step {
    param([string]$Name, [scriptblock]$Body)

    Write-Host "==> $Name" -ForegroundColor Cyan
    & $Body
    if ($LASTEXITCODE -ne 0) {
        throw "$Name 失败（退出码 $LASTEXITCODE）"
    }
}

Push-Location $repoRoot
try {
    Write-Host "dotnet $(dotnet --version)"

    # 先跑静态门禁：脚本编码问题会让脚本在解析期整体失效，代价最低也最容易被漏掉
    Invoke-Step "校验 scripts/*.ps1 的编码与语法" {
        & (Join-Path $PSScriptRoot "check-script-encoding.ps1")
    }

    # CLI 的包版本与仓库版本是两处手写的数字，容易漂：这里钉住，发布前就会失败。
    Invoke-Step "校验 CLI 包版本与仓库版本一致" {
        $cliPackage = Join-Path $cliDirectory "package.json"
        if (Test-Path $cliPackage) {
            $cliVersion = (Get-Content $cliPackage -Raw | ConvertFrom-Json).version
            $repoVersion = ([xml](Get-Content (Join-Path $repoRoot "Directory.Build.props") -Raw)).Project.PropertyGroup.Version
            if ($cliVersion -ne $repoVersion) {
                throw "RanScheduler.Cli/package.json 的版本 $cliVersion 与 Directory.Build.props 的 $repoVersion 不一致"
            }
        }
    }

    if (-not $WebApiOnly) {
        Invoke-Step "还原 $([IO.Path]::GetFileName($mainSolution))" {
            dotnet restore $mainSolution
        }
        Invoke-Step "编译 $([IO.Path]::GetFileName($mainSolution))" {
            dotnet build $mainSolution -c $Configuration --no-restore
        }
        Invoke-Step "单元测试 RanScheduler.Core.Tests" {
            dotnet test (Join-Path $repoRoot "RanScheduler.Core.Tests/RanScheduler.Core.Tests.csproj") `
                -c $Configuration --no-build
        }
    }

    if (Test-Path $webApiSolution) {
        Invoke-Step "编译 RanScheduler.WebAPI.slnx" {
            dotnet build $webApiSolution -c $Configuration
        }

        # WebAPI 的测试项目在被忽略的目录里：开源仓库里没有它，干净克隆时整段跳过。
        $webApiTests = Join-Path $repoRoot "RanScheduler.WebAPI/tests/RanScheduler.WebAPI.Tests/RanScheduler.WebAPI.Tests.csproj"
        if (Test-Path $webApiTests) {
            Invoke-Step "单元测试 RanScheduler.WebAPI.Tests" {
                dotnet test $webApiTests -c $Configuration --no-build
            }
        }
    }
    else {
        Write-Host "==> 跳过 WebAPI：$webApiSolution 不存在（企业组件不随本仓库分发）" -ForegroundColor Yellow
    }

    # CLI 是开源框架的操作入口，编不过就等于发不出 rs；编译之后接着跑 CLI 测试
    # （test/unit 纯逻辑 + test/e2e 的 mock Admin gRPC），两层都不依赖真引擎。
    # 测试入口统一在 scripts/test-cli.ps1，这里刚 build 完，所以用 -SkipBuild 省一次重复构建。
    if ($SkipCli) {
        Write-Host "==> 跳过 CLI（-SkipCli）" -ForegroundColor Yellow
    }
    elseif (-not (Test-Path $cliDirectory)) {
        Write-Host "==> 跳过 CLI：$cliDirectory 不存在" -ForegroundColor Yellow
    }
    elseif (-not (Get-Command npm -ErrorAction SilentlyContinue)) {
        Write-Host "==> 跳过 CLI：本机没有 npm（需要 Node.js >= 18）" -ForegroundColor Yellow
    }
    else {
        Push-Location $cliDirectory
        try {
            if (-not (Test-Path (Join-Path $cliDirectory "node_modules"))) {
                Invoke-Step "安装 CLI 依赖（npm ci）" { npm ci --no-audit --no-fund }
            }
            Invoke-Step "编译 RanScheduler.Cli（tsup）" { npm run build }

            # 编译之后、仍在 cli 目录内跑测试（-SkipBuild：上面刚构建过）。
            # 失败语义交给 Invoke-Step：测试脚本非 0 退出即整条 CI 失败。
            if ($SkipCliTests) {
                Write-Host "==> 跳过 CLI 测试（-SkipCliTests）" -ForegroundColor Yellow
            }
            else {
                Invoke-Step "测试 RanScheduler.Cli（单元 + mock E2E）" {
                    & (Join-Path $PSScriptRoot "test-cli.ps1") -SkipBuild
                }
            }
        }
        finally {
            Pop-Location
        }
    }

    Write-Host "CI 通过" -ForegroundColor Green
}
finally {
    Pop-Location
}
