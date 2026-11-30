# 一键编译 SysInfoDash（使用系统自带的 .NET Framework C# 编译器，无需安装任何 SDK）
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path -LiteralPath $csc)) {
    Write-Error "未找到 csc.exe：$csc"
    exit 1
}

$icon = Join-Path $root "icon.ico"
if (-not (Test-Path -LiteralPath $icon)) {
    Write-Host "未找到 icon.ico，先运行 tools/make-icon.ps1 生成..."
    & (Join-Path $root "tools\make-icon.ps1")
}

$sources = Get-ChildItem -LiteralPath (Join-Path $root "src") -Filter *.cs |
    Sort-Object Name | ForEach-Object { $_.FullName }

# 真实硬件传感器：运行时用反射加载 LibreHardwareMonitor 库（读 MSR / EC，需要管理员权限）。
# 编译期不引用该 dll，因此缺少库文件时程序仍能正常编译、启动（温度显示 N/A）。
$lhmDir = Join-Path $root "tools\LibreHardwareMonitor"

$out = Join-Path $root "SysInfoDash.exe"

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/codepage:65001",
    "/win32manifest:$(Join-Path $root 'app.manifest')",
    "/win32icon:$icon",
    "/out:$out",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Drawing.dll",
    "/r:System.Management.dll"
    # 注意：不再引用 System.Web.Extensions（原 JavaScriptSerializer）。
    # 配置/缓存读写已改用自带的 src\JsonMini.cs，少加载一个程序集，
    # 也省掉首次反射建类型的 40ms 左右启动开销。
) + $sources

Write-Host "编译中..."
& $csc $cscArgs

if ($LASTEXITCODE -eq 0) {
    # 库依赖的运行时程序集必须与 exe 同目录，否则温度读不到（缺库时其它功能照常）
    if (Test-Path -LiteralPath $lhmDir) {
        Get-ChildItem -LiteralPath $lhmDir -File |
            Where-Object { $_.Extension -eq ".dll" -or $_.Extension -eq ".sys" } |
            ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $root -Force }
    } else {
        Write-Host "警告：未找到 tools\LibreHardwareMonitor，编译出的 exe 不带传感器库（温度将显示 N/A）"
    }
    $size = (Get-Item -LiteralPath $out).Length
    Write-Host "编译成功：$out ($([math]::Round($size / 1024)) KB)"
} else {
    Write-Host "编译失败，退出码：$LASTEXITCODE"
    exit 1
}
