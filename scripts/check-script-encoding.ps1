# 校验 scripts/*.ps1 的编码与语法。
#
# 背景：含非 ASCII（中文注释或字符串）的 .ps1 若缺 UTF-8 BOM，Windows PowerShell 会按系统
# ANSI 代码页解码（本机 ACP=936）。中文变成乱码后引号与括号的配对随之错乱，整个脚本在
# **解析期**就失败——不是运行期错误，且报错行号会指向看似无关的位置，很难从现象反推原因。
#
# 判定方式：Parser::ParseFile 按文件自身编码读取，与运行时加载脚本的方式一致，
# 因此解析失败等价于"这个脚本在 Windows PowerShell 上跑不起来"。
#
# 解析失败、但字节是合法 UTF-8 时先补 BOM 再判一次：编辑器保存时丢掉 BOM 是这条规则最常见的
# 触发方式，补回来是唯一的修法，没必要让人手工重存一遍。补完仍失败才是真的语法错误。
#
#   powershell -ExecutionPolicy Bypass -File scripts/check-script-encoding.ps1
param(
    [string]$ScriptDirectory = $PSScriptRoot
)

$ErrorActionPreference = "Stop"

$utf8Bom = [System.Text.UTF8Encoding]::new($true)
$strictUtf8 = [System.Text.UTF8Encoding]::new($false, $true)

function Get-ParseErrors {
    param([string]$Path)

    $parseErrors = $null
    [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$null, [ref]$parseErrors) | Out-Null
    return @($parseErrors)
}

function Add-Utf8BomIfMissing {
    param([string]$Path)

    $bytes = [System.IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        return $false
    }

    try {
        # 严格解码：字节不是合法 UTF-8 时说明这个文件本来就不是 UTF-8，不能按 UTF-8 重写
        $text = $strictUtf8.GetString($bytes)
    }
    catch {
        return $false
    }

    [System.IO.File]::WriteAllText($Path, $text, $utf8Bom)
    return $true
}

$scripts = @(Get-ChildItem -Path $ScriptDirectory -Filter *.ps1)
$failures = @()
$repaired = @()

foreach ($script in $scripts) {
    $parseErrors = Get-ParseErrors $script.FullName
    if ($parseErrors.Count -eq 0) {
        continue
    }

    if (Add-Utf8BomIfMissing $script.FullName) {
        $parseErrors = Get-ParseErrors $script.FullName
        if ($parseErrors.Count -eq 0) {
            $repaired += $script.Name
            Write-Host "  [已修复] $($script.Name)：补上 UTF-8 BOM 后语法正确" -ForegroundColor Yellow
            continue
        }
    }

    $failures += $script.Name
    Write-Host "  [FAIL] $($script.Name)" -ForegroundColor Red
    $parseErrors | Select-Object -First 3 | ForEach-Object {
        Write-Host "         line $($_.Extent.StartLineNumber): $($_.Message)" -ForegroundColor Red
    }
}

if ($failures.Count -gt 0) {
    Write-Host "脚本编码/语法校验失败：$($failures.Count)/$($scripts.Count) 个" -ForegroundColor Red
    Write-Host "含非 ASCII 的脚本请存为 UTF-8 with BOM。" -ForegroundColor Yellow
    exit 1
}

if ($repaired.Count -gt 0) {
    Write-Host "脚本编码/语法校验通过（$($scripts.Count) 个），已补 BOM：$($repaired -join ', ')" -ForegroundColor Green
}
else {
    Write-Host "脚本编码/语法校验通过（$($scripts.Count) 个）" -ForegroundColor Green
}
exit 0
