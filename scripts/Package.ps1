param([string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$package = Join-Path $root ('artifacts/release-' + (Get-Date -Format 'yyyyMMdd-HHmmssfff'))
$cache = Join-Path $root 'artifacts/nuget'
New-Item -ItemType Directory -Path $package -Force | Out-Null
& $Dotnet restore (Join-Path $PSScriptRoot 'ReferencePack.csproj') --packages $cache --nologo
if ($LASTEXITCODE -ne 0) { throw 'Reference pack restore failed.' }
& $Dotnet publish (Join-Path $root 'src/Patcher/OldenEraLoadoutPatcher.csproj') -c Release -r win-x64 --self-contained true '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' --output $package --nologo
if ($LASTEXITCODE -ne 0) { throw 'Patcher publish failed.' }
$source = Join-Path $package 'data/source'
$refs = Join-Path $package 'data/refs'
New-Item -ItemType Directory -Path $source, $refs -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $root 'src/ArtifactLoadouts') -Filter '*.cs' -File | Copy-Item -Destination $source
Get-ChildItem -LiteralPath (Join-Path $cache 'microsoft.netcore.app.ref/6.0.36/ref/net6.0') -Filter '*.dll' -File | Copy-Item -Destination $refs
$profile = Get-Content -LiteralPath (Join-Path $root 'compatibility/profile.json') -Raw | ConvertFrom-Json
foreach ($entry in @(@{ Property = 'Sources'; Path = $source; Filter = '*.cs' }, @{ Property = 'References'; Path = $refs; Filter = '*.dll' })) {
    $hashes = [ordered]@{}
    Get-ChildItem -LiteralPath $entry.Path -Filter $entry.Filter -File | Sort-Object Name | ForEach-Object {
        $hashes[$_.Name] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    $profile.($entry.Property) = $hashes
}
$utf8 = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText((Join-Path $package 'data/profile.json'), ($profile | ConvertTo-Json -Depth 100), $utf8)
Get-ChildItem -LiteralPath (Join-Path $root 'packaging') -Filter '*.cmd' -File | Copy-Item -Destination $package
foreach ($name in @('README.md', 'README.en.md', 'LICENSE')) {
    Copy-Item -LiteralPath (Join-Path $root $name) -Destination $package
}
Copy-Item -LiteralPath (Join-Path $root 'docs') -Destination $package -Recurse
Copy-Item -LiteralPath (Join-Path $root 'licenses') -Destination $package -Recurse
$archive = Join-Path (Split-Path $package -Parent) 'OldenEraEquipSwitcher-win-x64.zip'
Compress-Archive -Path (Join-Path $package '*') -DestinationPath $archive -Force
Write-Output $package
Write-Output $archive
