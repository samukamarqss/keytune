# Gera dist\KeyTune.exe (um arquivo só, não precisa instalar .NET)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
dotnet publish "$root\src\KeyTune\KeyTune.csproj" -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none -o "$root\dist"
Write-Host "`nPronto: $root\dist\KeyTune.exe"
