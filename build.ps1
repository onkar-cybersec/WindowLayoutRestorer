$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root "src\WindowLayoutRestorer.cs"
$out = Join-Path $root "bin"
$exe = Join-Path $out "Window Layout Restorer.exe"
$obj = Join-Path $root "obj"
$assets = Join-Path $root "assets"
$iconGeneratorSource = Join-Path $root "tools\GenerateIcon.cs"
$iconGenerator = Join-Path $obj "GenerateIcon.exe"
$icon = Join-Path $assets "app.ico"

$cscCandidates = @(
    (Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"),
    (Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe")
)

$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $csc) {
    throw "C# compiler not found. Install .NET Framework build tools or Visual Studio Build Tools."
}

if (!(Test-Path $src)) {
    throw "Source file not found at $src"
}

New-Item -ItemType Directory -Force -Path $out | Out-Null
New-Item -ItemType Directory -Force -Path $obj | Out-Null
New-Item -ItemType Directory -Force -Path $assets | Out-Null

& $csc /nologo /target:exe /out:"$iconGenerator" /reference:System.Drawing.dll "$iconGeneratorSource"
if ($LASTEXITCODE -ne 0) {
    throw "Icon generator compiler failed with exit code $LASTEXITCODE"
}
& $iconGenerator "$icon"
if ($LASTEXITCODE -ne 0) {
    throw "Icon generator failed with exit code $LASTEXITCODE"
}

& $csc `
    /nologo `
    /target:winexe `
    /platform:anycpu `
    /optimize+ `
    /win32icon:"$icon" `
    /out:"$exe" `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /reference:System.Web.Extensions.dll `
    "$src"

if ($LASTEXITCODE -ne 0) {
    throw "Compiler failed with exit code $LASTEXITCODE"
}

Write-Host "Built $exe"
