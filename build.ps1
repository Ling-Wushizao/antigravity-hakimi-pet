$ErrorActionPreference = 'Stop'
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$wpfDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"
$fxDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$assetsDir = Join-Path $root "assets"
$outExe = Join-Path $root "HakimiPet.exe"
$icoPath = Join-Path $root "hakimi.ico"

$spriteNames = @(
    "idle.png","idle_blink.png","thinking.png","coding.png","searching.png",
    "hissing.png","happy.png","sleepy.png","dragged.png",
    "shy.png","eating.png","startled.png","dizzy.png",
    "stretch.png","walk_r1.png","walk_r2.png","walk_l1.png","walk_l2.png","full.png"
)

$resArgs = @()
foreach ($name in $spriteNames) {
    $p = Join-Path $assetsDir $name
    if (Test-Path $p) {
        $resArgs += "/resource:$p,$name"
    }
}
if (Test-Path $icoPath) {
    $resArgs += "/resource:$icoPath,hakimi.ico"
}

$argsList = @(
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/utf8output",
    "/win32icon:$icoPath",
    "/out:$outExe",
    "/r:$wpfDir\PresentationFramework.dll",
    "/r:$wpfDir\PresentationCore.dll",
    "/r:$wpfDir\WindowsBase.dll",
    "/r:$fxDir\System.Xaml.dll",
    "/r:$fxDir\System.Drawing.dll",
    "/r:$fxDir\System.Windows.Forms.dll",
    "/r:$fxDir\System.Web.Extensions.dll"
) + $resArgs + @(
    (Join-Path $root "SettingsStore.cs"),
    (Join-Path $root "SyncEngine.cs"),
    (Join-Path $root "HakimiSpriteControl.cs"),
    (Join-Path $root "MainWindow.cs"),
    (Join-Path $root "Program.cs")
)

& $csc @argsList

if ($LASTEXITCODE -ne 0) {
    throw "csc failed with exit code $LASTEXITCODE"
}
Write-Host "Build succeeded: $outExe"
