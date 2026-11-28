param([string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
foreach ($project in @('tests/LoadoutPlan/LoadoutPlan.Tests.csproj', 'tests/UiPlacement/UiPlacement.Tests.csproj')) {
    & $Dotnet run --project (Join-Path $root $project) -c Release
    if ($LASTEXITCODE -ne 0) { throw "Tests failed: $project" }
}
& $Dotnet build (Join-Path $root 'src/Patcher/OldenEraLoadoutPatcher.csproj') -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Patcher build failed.' }
