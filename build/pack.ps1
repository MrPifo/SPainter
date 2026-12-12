# Builds a self-contained Release and packs a Windows installer + update feed with Velopack.
# Usage: ./build/pack.ps1 [-Version 0.1.0]
param([string]$Version = "0.1.0")
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$publish = Join-Path $root "artifacts/publish"
$releases = Join-Path $root "artifacts/releases"
dotnet tool restore
dotnet publish (Join-Path $root "src/SPainter.App/SPainter.App.csproj") -c Release -r win-x64 --self-contained -p:Version=$Version -o $publish
dotnet vpk pack --packId SPainter --packVersion $Version --packDir $publish --mainExe SPainter.exe --packTitle SPainter --outputDir $releases
Write-Host "Installer: $releases"
