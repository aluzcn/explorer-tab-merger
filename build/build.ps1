# 编译主程序 TabMerger.exe（托盘常驻的标签合并工具）
# 用法： powershell -ExecutionPolicy Bypass -File .\build\build.ps1
#
# 依赖：Windows 自带的 .NET Framework 4.x csc.exe，不需要装 SDK。

$ErrorActionPreference = 'Stop'
$build = Split-Path -Parent $MyInvocation.MyCommand.Path
$root  = Split-Path -Parent $build
$csc   = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $csc)) { throw "找不到 csc.exe: $csc" }

$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Path $bin -Force | Out-Null

$out = Join-Path $bin 'TabMerger.exe'
$ico = Join-Path $root 'assets\app.ico'

$iconArg = @()
if (Test-Path $ico) { $iconArg = @("/win32icon:$ico") }

& $csc /nologo /target:winexe /platform:anycpu /optimize+ `
    "/out:$out" `
    $iconArg `
    /r:System.dll `
    /r:System.Core.dll `
    /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll `
    (Join-Path $root 'src\TabMerger.cs') `
    (Join-Path $root 'src\PreviewFix.cs')

if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }

Write-Host ("OK -> " + $out)
