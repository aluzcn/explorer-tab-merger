# 编译预览处理器 TabMergerPreview.dll（图片 / SVG / docx / zip 等，交给 prevhost.exe 加载）
# 用法： powershell -ExecutionPolicy Bypass -File .\build\build-preview.ps1
#
# 产物必须和 TabMerger.exe 放在同一目录：注册表里的 CodeBase 指向 exe 同目录。
# 注意是 x64 —— prevhost.exe 是 64 位，DLL 也必须是 64 位。

$ErrorActionPreference = 'Stop'
$build = Split-Path -Parent $MyInvocation.MyCommand.Path
$root  = Split-Path -Parent $build

$fw  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'

if (-not (Test-Path $csc)) { throw "找不到 csc.exe: $csc" }

$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Path $bin -Force | Out-Null

$out = Join-Path $bin 'TabMergerPreview.dll'

& $csc /nologo /target:library /platform:x64 /optimize+ `
    "/out:$out" `
    /r:System.dll `
    /r:System.Core.dll `
    /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll `
    /r:System.Xml.dll `
    /r:System.IO.Compression.dll `
    /r:System.IO.Compression.FileSystem.dll `
    "/r:$(Join-Path $fw 'System.Xaml.dll')" `
    "/r:$(Join-Path $fw 'WPF\WindowsBase.dll')" `
    "/r:$(Join-Path $fw 'WPF\WindowsFormsIntegration.dll')" `
    "/r:$(Join-Path $fw 'WPF\PresentationCore.dll')" `
    "/r:$(Join-Path $fw 'WPF\PresentationFramework.dll')" `
    (Join-Path $root 'src\TabMergerPreview.cs')

if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }

Write-Host ("OK -> " + $out)
