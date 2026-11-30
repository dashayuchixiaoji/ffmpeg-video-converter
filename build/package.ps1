# Package green zip into dist\
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$releaseDir = Join-Path $root 'release\VideoConverter'
$distDir = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

# Compile first
& (Join-Path $PSScriptRoot 'compile.ps1')

# Remove leftover self-test files (keep only shipped files)
Get-ChildItem $releaseDir -File | Where-Object {
    $_.Name -ne 'VideoConverter.exe' -and $_.Name -ne 'ffmpeg.exe' -and $_.Name -ne 'README.md'
} | Remove-Item -Force

$version = '1.0.0'
$zip = Join-Path $distDir ("VideoConverter-green-v" + $version + ".zip")
if (Test-Path $zip) { Remove-Item $zip -Force }

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$fs = [System.IO.File]::Open($zip, [System.IO.FileMode]::Create)
$arch = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create)
try
{
    Get-ChildItem $releaseDir -File | ForEach-Object {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($arch, $_.FullName, ("VideoConverter/" + $_.Name)) | Out-Null
    }
}
finally
{
    $arch.Dispose()
    $fs.Dispose()
}

Write-Output "Package OK: $zip"
Get-Item $zip | Select-Object Name, @{N='MB';E={[math]::Round($_.Length/1MB,1)}}
