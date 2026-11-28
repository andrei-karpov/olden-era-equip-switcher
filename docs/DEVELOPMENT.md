# Olden Era Equip Switcher development

The mod targets BepInEx 6 Unity IL2CPP BE 793 and Steam build 26640613. The patcher targets .NET 8 and compiles the mod against the installed game's generated interop assemblies.

## Build

Install .NET SDK 8.0.428. For the mod build, install BepInEx Unity IL2CPP x64 BE 793 in your own game and run it once to generate `BepInEx/interop`.

```powershell
./scripts/Test.ps1
./scripts/Build-Mod.ps1 -GameRoot 'D:\SteamLibrary\steamapps\common\Heroes of Might and Magic Olden Era'
./scripts/Package.ps1
```

`Package.ps1` creates a standalone Windows x64 patcher under `artifacts/` and a ZIP ready for a GitHub release. It downloads the .NET 6.0.36 reference pack and includes its assemblies, the mod source, a compatibility profile, notices, and installation scripts. The end user does not need a .NET SDK.

The package script updates source and reference hashes. It keeps the reviewed game API contracts intact. Changing game bindings requires reviewing those contracts as well; a successful compilation alone does not prove compatibility.

## Layout

| Path | Purpose |
| --- | --- |
| `src/ArtifactLoadouts` | Plugin, native UI controls, equipment planner, and preset state |
| `src/Patcher` | Compatibility checks, compilation, installation, recovery, and rollback |
| `compatibility/profile.json` | Supported loader hash, original game hashes, and required API contracts |
| `tests/LoadoutPlan` | Equipment movement and preset state tests without the game |
| `tests/UiPlacement` | Button placement tests without Unity |
| `tests/Patcher` | Integration tests using an isolated copy of required game files |

Game assemblies, generated interop DLLs, saves, logs, backups, and build output are excluded from Git.

## Patcher integration tests

Build a package first, then pass its extracted directory, your installed game directory, and a new fixture directory:

```powershell
dotnet run --project tests/Patcher/OldenEraLoadoutPatcher.Tests.csproj -c Release -- `
  'artifacts/release-YYYYMMDD-HHMMSSfff' `
  'D:\SteamLibrary\steamapps\common\Heroes of Might and Magic Olden Era' `
  'artifacts/integration-fixtures'
```

The tests copy required files into fixture directories and modify those copies. They do not start or patch the installed game. They cover installation, metadata-only updates, regeneration, API changes, missing reflected UI methods, rollback, package integrity, and interrupted writes. The CI job runs the game-independent tests and builds the patcher; integration tests require a local game installation.

## Runtime behavior

Each hero has two in-memory equipment definitions. The active definition follows observed manual equipment changes. The inactive definition holds item IDs and does not reserve inventory items. The game session identity prevents a definition from being reused for a different session or hero.

Switching plans item movements through the game's command queue. It pauses observation while commands are pending, verifies ownership, and tries to restore the previous layout on failure. An uncertain failure freezes preset recording instead of replacing a definition with an incomplete layout.

The UI creates Unity Button, Image, and TextMeshPro controls beneath the hero profile canvas. It uses the hero inventory initialization hook and canvas rendering callback, with an EventSystem update fallback. It does not clone a complete game button hierarchy.

## Compatibility after updates

The runtime plugin checks the exact native assembly and metadata hashes. The patcher validates the installed loader, generated assembly origin, required game types, field/property shapes, enum values, methods, and reflection-only UI entry points before rebuilding with the new hash pair.

When regenerated interop assemblies are needed, it temporarily removes the previous plugin and the generator's hash marker, retaining backups. The user starts and closes the game, then reruns the patcher. A changed API stops installation. Rollback restores an earlier plugin only if it matches the current game pair; otherwise it disables the mod and keeps the backup.

These checks reject known incompatibilities. New game updates still need runtime testing, especially changes in native behavior that retain the same managed API shape.

## Release

Publish `artifacts/OldenEraEquipSwitcher-win-x64.zip` as a release asset. Keep generated binaries out of the source repository. The public README describes player actions; debugging details belong in issue reports and development documentation.

## Credits

Code and original project documentation are MIT licensed. Third-party notices are in `licenses/`. The interface image is a generated visualization. Heroes of Might and Magic: Olden Era names, characters, and game artwork belong to their respective rights holders; the project license does not grant rights to those materials.
