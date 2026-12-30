<#
.SYNOPSIS
    用 .NET Framework 自带的 csc.exe 编译 GProBatteryTray.exe，无需安装任何 SDK。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\build.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\build.ps1 -OutDir .\bin\Debug
#>
[CmdletBinding()]
param(
    [string]$OutDir,
    [string]$SourceDir
)

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
if (-not $root) {
    $root = Split-Path -Parent $MyInvocation.MyCommand.Definition
}
if (-not $OutDir) { $OutDir = Join-Path $root 'bin\Release' }
if (-not $SourceDir) { $SourceDir = Join-Path $root 'src' }

function Find-Csc {
    $candidates = @(
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
    )
    foreach ($path in $candidates) {
        if (Test-Path -LiteralPath $path) { return $path }
    }
    throw '找不到 .NET Framework 的 csc.exe，请先启用 .NET Framework 4.x。'
}

$csc = Find-Csc
$sources = @(Get-ChildItem -LiteralPath $SourceDir -Filter *.cs -Recurse | ForEach-Object { $_.FullName })
if ($sources.Count -eq 0) { throw "在 $SourceDir 下没有找到 .cs 源码。" }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$output = Join-Path $OutDir 'GProBatteryTray.exe'
$icon = Join-Path $root 'assets\app.ico'

$arguments = @(
    '/nologo',
    '/target:winexe',
    '/optimize+',
    '/codepage:65001',
    ('/out:' + $output),
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll'
)
if (Test-Path -LiteralPath $icon) { $arguments += ('/win32icon:' + $icon) }
$arguments += $sources

Write-Host "编译器: $csc"
Write-Host "输出:   $output"
& $csc $arguments
if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }

Write-Host "编译成功: $output" -ForegroundColor Green
