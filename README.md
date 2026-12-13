# AskaLogistics

A [BepInEx](https://github.com/BepInEx/BepInEx) mod for **ASKA** that keeps your settlement's supply chain running.

- **Smarter gatherers:** they work close to their hut first, widen the search when nothing is near, and pick better markers.
- **Priorities follow demand:** gatherer tasks for items your crafting needs are raised to High; your setting comes back when covered.
- **Idle workers help builders** while there is construction work.
- **Warehouse balance:** one item can't fill the whole warehouse.
- **Supply chain graph (press F8 again):** raw items → crafted → products, coloured by what's short and who supplies it.
- **Problems at a glance (F8 / controller LB + View):** full huts, missing inputs, complaints in the game's own words, idle and stuck villagers.

![Problems page: issues, what the mod fixed, and what crafting needs](docs/problems.jpg)

![Chain page: raw items → crafting steps → products, short inputs in yellow and red](docs/chain.jpg)

Save-safe: every change is undone before the game saves, so saves load without the mod.
Multiplayer: only the host needs it.

## Install

Download the zip from [Releases](../../releases) and follow [INSTALL.md](INSTALL.md).

## Problems or ideas?

Open an [issue](../../issues) here. Include `BepInEx/LogOutput.log` if something breaks.

**Please don't report bugs to Sand Sailor Studio while this mod is installed.** The ASKA developers allow mods but
[ask not to receive bug reports from modded games](https://steamcommunity.com/app/1898300/discussions/0/687490526750995490/).
Remove the mod (delete `BepInEx/plugins/AskaLogistics.dll`) and check the bug still happens before reporting it to them.

## Support

AskaLogistics is free and always will be. If it saves you time, you can
[sponsor me on GitHub](https://github.com/sponsors/mfechtner).

- Sponsoring is voluntary. You get nothing extra: no features, early builds or priority support.
- The money goes to the mod's maintainer, not to Sand Sailor Studio or to contributors.

## License

[PolyForm Noncommercial 1.0.0](LICENSE.md): free to use, change and share for non-commercial purposes.
**Commercial use is not permitted** – no selling it, bundling it in paid products or monetised services.

The release zip includes BepInEx, which has its own license (LGPL-2.1).
ASKA is a game by Sand Sailor Studio; this mod is not affiliated with them.
