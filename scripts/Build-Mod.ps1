param(
    [Parameter(Mandatory = $true)][string]$GameRoot,
    [string]$Dotnet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
& $Dotnet build (Join-Path $root 'src/ArtifactLoadouts/ArtifactLoadoutPrototype.csproj') -c Release "-p:GameRoot=$GameRoot" --nologo
if ($LASTEXITCODE -ne 0) { throw 'Mod build failed.' }
