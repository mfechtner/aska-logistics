# AskaLogistics

A [BepInEx](https://github.com/BepInEx/BepInEx) mod for **ASKA** that keeps your settlement's supply chain running.

- **Smarter gatherers:** they work close to their hut first, widen the search when nothing is near, and pick better markers.
- **Priorities follow demand:** gatherer tasks for items your crafting needs are raised to High; your setting comes back when covered.
- **Idle workers help builders** while there is construction work.
- **Warehouse balance:** one item can't fill the whole warehouse.
- **Problems at a glance (F8 / controller LB + View):** full huts, missing inputs, complaints in the game's own words, idle and stuck villagers.

Save-safe: every change is undone before the game saves, so saves load without the mod.
Multiplayer: only the host needs it.

## Install

Download the zip from [Releases](../../releases) and follow [INSTALL.md](INSTALL.md).

## Problems or ideas?

Open an [issue](../../issues). Include `BepInEx/LogOutput.log` if something breaks.

## License

[PolyForm Noncommercial 1.0.0](LICENSE.md): free to use, change and share for non-commercial purposes.
**Commercial use** (selling it, bundling it in a paid product, monetised services, …) needs a separate license – open an issue or contact [@mfechtner](https://github.com/mfechtner).

The release zip includes BepInEx, which has its own license (LGPL-2.1).
ASKA is a game by Sand Sailor Studio; this mod is not affiliated with them.
