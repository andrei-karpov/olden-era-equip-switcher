# Olden Era Equip Switcher

[Русский](README.md)

**Olden Era Equip Switcher** is a **Heroes of Might and Magic: Olden Era mod** that adds two hero artifact loadouts. Prepare equipment for combat and for start-of-day or end-of-day effects, then switch with **I** and **II** in the hero window.

![Olden Era hero equipment window with artifact loadout buttons I and II](docs/images/hero-artifact-loadouts.png)

*Interface visualization. In-game placement and appearance may differ slightly.*

## Switch hero equipment

1. Open the hero window and select **I** above the equipment slots.
2. Equip the artifacts you want for combat.
3. Select **II** and equip your start-of-day or end-of-day artifacts.
4. Click **I** or **II** to equip that loadout.

Equip artifacts as usual. The selected loadout remembers your equipment. An artifact can belong to both loadouts, and all items remain available in the hero's inventory.

For example, select **II** before ending your turn. When the next day starts, click **I** to return to your combat equipment. You choose when to switch and when to end the day.

## Install

Requires Windows x64, the Steam edition of Olden Era, and **BepInEx 6 Unity IL2CPP x64, build BE 793**.

1. If you do not have BepInEx, download **Unity.IL2CPP-win-x64** from the [official BE 793 build](https://builds.bepinex.dev/projects/bepinex_be). Extract it beside `HeroesOldenEra.exe`. Start the game, reach the main menu, then close it.
2. Download `OldenEraEquipSwitcher-win-x64.zip` from [Releases](../../releases/latest) and extract it to a separate folder.
3. Close the game and run `Apply.cmd`.
4. Open a game and the hero window. **I** and **II** appear above the equipment slots.

If the patcher asks you to start the game again, reach the main menu, close the game, and run `Apply.cmd` once more. The patcher's prompts are currently in Russian.

## After a game update

Close the game and run `Apply.cmd` again. The patcher reinstalls the mod when the update is compatible. Larger game changes may require a new mod version.

Use `Check.cmd` to check whether installation is possible. `Rollback.cmd` undoes the last installation. After a game update, rollback may disable the mod if the previous version no longer matches the game.

## Limits

- Local single-player only, outside battles and the arena.
- Loadouts last until you load a save or restart the game. Set up your equipment again afterward.
- If an item has been sold, transferred, or lost, the full loadout cannot be equipped. Return the item to the hero, or load a save and set up both loadouts again.
- The original supported game version is Steam build **26640613**. The patcher checks compatibility with later updates.

## Source and license

The mod and patcher use the [MIT license](LICENSE). You may use, modify, and redistribute them, including commercially, while retaining the copyright notice and license.

See [the development guide](docs/DEVELOPMENT.md) to build or change the mod.
