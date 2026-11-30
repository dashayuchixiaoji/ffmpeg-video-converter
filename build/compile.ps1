# Build VideoConverter.exe into release\VideoConverter
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe" }

$src = Join-Path $root 'src\ConverterApp.cs'
$outDir = Join-Path $root 'release\VideoConverter'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$out = Join-Path $outDir 'VideoConverter.exe'

& $csc /target:winexe /nologo /platform:anycpu /out:"$out" `
  /reference:System.dll `
  /reference:System.Core.dll `
  /reference:System.Drawing.dll `
  /reference:System.Windows.Forms.dll `
  "$src"

if ($LASTEXITCODE -ne 0) { Write-Error "Compile failed, exit code $LASTEXITCODE"; exit 1 }

# Copy ffmpeg.exe next to the exe (green package)
$ffSrc = Join-Path (Split-Path $root -Parent) 'ffmpeg.exe'
if (Test-Path $ffSrc) { Copy-Item $ffSrc (Join-Path $outDir 'ffmpeg.exe') -Force }

Write-Output "Build OK: $out"
Get-ChildItem $outDir | Select-Object Name, @{N='KB';E={[math]::Round($_.Length/1KB,1)}}
