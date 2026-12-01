# MoonCast 编译脚本（在装了 .NET Framework 的 Windows 上跑）
# 用法：.\build.ps1  [-Out MoonCast.exe]
param([string]$Out = "MoonCast.exe")

$ErrorActionPreference = "Stop"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "找不到 .NET Framework csc.exe（$csc）" }

foreach ($dll in @("Microsoft.Web.WebView2.Core.dll","Microsoft.Web.WebView2.WinForms.dll","WebView2Loader.dll")) {
    if (-not (Test-Path $dll)) { throw "缺少 $dll —— 见 README「取 WebView2 SDK」" }
}

& $csc /nologo /target:winexe /platform:x64 /optimize+ /out:$Out `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /r:Microsoft.Web.WebView2.Core.dll /r:Microsoft.Web.WebView2.WinForms.dll `
    MoonCast.cs
if ($LASTEXITCODE -ne 0) { throw "编译失败（exit $LASTEXITCODE）" }
"OK -> $Out ({0} bytes)" -f (Get-Item $Out).Length
