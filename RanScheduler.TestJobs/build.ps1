# RanScheduler.TestJobs Build Script
# Usage: .\build.ps1 [-Configuration <Debug|Release>] [-OutputPath <path>] [-BuildTag <tag>]

param(
    [string]$Configuration = "Release",
    [string]$OutputPath = "..\dll-store\node1",  # Default output to Leader's DLL storage
    [string]$BuildTag = "",                       # Written into this assembly's metadata; the regression tells versions apart by it
    [switch]$Clean
)

$ColorInfo = "Cyan"
$ColorSuccess = "Green"
$ColorWarning = "Yellow"
$ColorError = "Red"

function Write-Info($message) { Write-Host $message -ForegroundColor $ColorInfo }
function Write-Success($message) { Write-Host $message -ForegroundColor $ColorSuccess }
function Write-Warning($message) { Write-Host $message -ForegroundColor $ColorWarning }
function Write-Error($message) { Write-Host $message -ForegroundColor $ColorError }

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectDir = $ScriptDir
Set-Location $ProjectDir

Write-Info "====================================="
Write-Info "  Building RanScheduler.TestJobs"
Write-Info "====================================="
Write-Info ""

# Clean
if ($Clean) {
    Write-Warning "Cleaning previous builds..."
    Remove-Item -Path "$ProjectDir\bin" -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path "$ProjectDir\obj" -Recurse -Force -ErrorAction SilentlyContinue
    Write-Success "Clean completed"
}

# Restore NuGet packages
Write-Info "Restoring NuGet packages..."
dotnet restore
if ($LASTEXITCODE -ne 0) {
    Write-Error "Package restore failed!"
    exit 1
}
Write-Success "Packages restored"

# Build project
Write-Info ""
Write-Info "Building project ($Configuration)..."
$buildArgs = @("build", "-c", $Configuration, "--no-restore")
if (-not [string]::IsNullOrWhiteSpace($BuildTag)) {
    $buildArgs += "-p:BuildTag=$BuildTag"
    Write-Info "BuildTag: $BuildTag (used by the version pinning regression)"
}
dotnet @buildArgs
if ($LASTEXITCODE -ne 0) {
    Write-Error "Build failed!"
    exit 1
}
Write-Success "Build completed successfully"

# Get output file
$dllPath = "$ProjectDir\bin\$Configuration\net8.0\RanScheduler.TestJobs.dll"
if (-not (Test-Path $dllPath)) {
    Write-Error "Output DLL not found: $dllPath"
    exit 1
}

$dllInfo = Get-Item $dllPath
Write-Info ""
Write-Info "Output: $dllPath"
Write-Info "  Size: $([math]::Round($dllInfo.Length / 1KB, 2)) KB"
Write-Info "  Modified: $($dllInfo.LastWriteTime)"

# Copy to output directory
if (-not [string]::IsNullOrWhiteSpace($OutputPath)) {
    Write-Info ""
    Write-Info "Copying to Leader's DLL storage: $OutputPath"
    
    try {
        # Ensure target directory exists
        if (-not (Test-Path $OutputPath)) {
            New-Item -ItemType Directory -Path $OutputPath -Force | Out-Null
        }
        
        # File name follows the store rule: the full lowercase SHA256 of the content.
        # The engine fetches a DLL as {assemblyName}/{hash}.dll, so a truncated hash
        # is a file it can never serve.
        $fileHash = (Get-FileHash $dllPath -Algorithm SHA256).Hash.ToLowerInvariant()
        $targetDir = Join-Path $OutputPath "RanScheduler.TestJobs"
        $targetPath = Join-Path $targetDir "$fileHash.dll"
        
        New-Item -ItemType Directory -Path $targetDir -Force | Out-Null
        
        Copy-Item $dllPath $targetPath -Force
        Write-Success "Copied to: $targetPath"
        
        # Also copy dependencies (RanScheduler.Job.dll)
        $deps = @(
            "$ProjectDir\bin\$Configuration\net8.0\RanScheduler.Job.dll"
        )
        
        foreach ($dep in $deps) {
            if (Test-Path $dep) {
                $depName = [System.IO.Path]::GetFileName($dep)
                $depTarget = Join-Path $targetDir $depName
                Copy-Item $dep $depTarget -Force
                Write-Info "  Also copied: $depName"
            }
        }
        
        Write-Info ""
        Write-Success "DLL is ready for cluster testing!"
        Write-Info "  - Leader (node1) will serve this DLL via gRPC"
        Write-Info "  - Workers (node2/node3) will download and execute it"
    }
    catch {
        Write-Error "Failed to copy: $_"
        exit 1
    }
}

Write-Info ""
Write-Success "====================================="
Write-Success "  Build completed successfully!"
Write-Success "====================================="
Write-Info ""
Write-Info "Next steps:"
Write-Info "  1. Start cluster: .\scripts\start-cluster.ps1"
Write-Info "  2. Insert test jobs: mysql -u root -p ran < RanScheduler.TestJobs\setup-test-jobs.sql"
Write-Info ""
Write-Info "Test Job Configuration:"
Write-Info "  JobAddress: RanScheduler.TestJobs"
Write-Info "  JobFuncName: RanScheduler.TestJobs.Jobs.HelloWorldJob::ExecuteJob"
Write-Info ""
