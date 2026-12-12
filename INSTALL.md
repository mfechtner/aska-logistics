# Install AskaLogistics on Windows

Takes about 5 minutes. Saves stay compatible: you can remove the mod at any time.

**Got the ready zip (`AskaLogistics-…-win.zip`)?** It already contains BepInEx. Unzip **everything** into the ASKA folder (step 1), start the game, done. The first start takes a few minutes. Steps 2–3 are only for installing by hand.

## 1. Find the ASKA folder

- Steam → right-click **ASKA** → **Manage** → **Browse local files**
- Usually `C:\Program Files (x86)\Steam\steamapps\common\ASKA`

## 2. Install BepInEx (mod loader)

1. Download **exactly this version** (newer builds may not work):
   https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip
2. Unzip it **into the ASKA folder**, so `ASKA.exe`, `winhttp.dll` and the `BepInEx` folder sit side by side.
3. Start ASKA once and wait for the main menu.
   - The first start takes several minutes, and a console window opens.
   - BepInEx downloads Unity files once from `unity.bepinex.dev`. That is the "curl" line you'll see in the console.
4. Quit the game.

## 3. Install the mod

1. Copy `AskaLogistics.dll` into `ASKA\BepInEx\plugins\`.
2. Start ASKA and load your save.

## Use

| Key | What it does |
|---|---|
| — | Small status line next to the hotbar |
| **F8** | Full panel: problems, crafting needs, smart fixes |
| **Controller: hold LB + press View** | Opens/closes the panel (change in config: `ControllerCombo`) |
| **Esc** / controller **B** | Closes the panel (it also closes itself when a game menu opens) |

- Config: `ASKA\BepInEx\config\askalogistics.cfg`. Edit it while the game is closed.
- Reports: `ASKA\BepInEx\AskaLogistics\audit_*.md`
- Log: `ASKA\BepInEx\LogOutput.log`

## Multiplayer

- Only the **host** needs the mod: the host's game runs the villagers, so the smart fixes work for everyone.
- If a player who isn't the host has the mod, it only shows information and changes nothing ("view only").

## Safe by design

- **Saves:** before the game saves, the mod undoes everything it changed (priorities, borrowed workers), so saves load without the mod.
- **Game updates:** if a game update breaks a feature, only that feature turns off. The game plays normally, and F8 shows "⚠ … is off".
- **No internet:** the mod sends nothing anywhere and opens no ports.

## Found a bug?

- Report it in this mod's GitHub issues, not to the ASKA developers.
- Before reporting anything to Sand Sailor Studio, remove the mod and check the bug still happens – they
  [ask not to get bug reports from modded games](https://steamcommunity.com/app/1898300/discussions/0/687490526750995490/).

## Remove

- **Mod only:** delete `BepInEx\plugins\AskaLogistics.dll`.
- **All mods:** delete `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, and the `BepInEx` and `dotnet` folders.

## Build from source (optional)

Requires the [.NET SDK](https://dotnet.microsoft.com/download) 6 or newer, and BepInEx started once (step 2).

```powershell
dotnet build src\AskaLogistics -c Release -p:AskaGameDir="C:\Program Files (x86)\Steam\steamapps\common\ASKA"
```

The DLL ends up in `src\AskaLogistics\bin\Release\AskaLogistics.dll`.
