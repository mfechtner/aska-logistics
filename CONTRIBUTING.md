# Contributing

Thanks for helping! The workflow is fork → branch → pull request.

1. **Fork** this repo and clone your fork.
2. Create a branch: `git checkout -b my-change`.
3. Build and test (see below), commit, push to your fork.
4. Open a **pull request** against `main` and describe what changed and how you tested it in-game.

For bigger changes, open an issue first so we can agree on the approach.

## Building

You need your own copy of ASKA with BepInEx 6 (be.793) installed and started once – that creates the
game's interop DLLs. They are not in this repo (they are derived from the game).

```bash
dotnet build src/AskaLogistics -c Release -p:AskaGameDir="<path to ASKA>" -p:Dev=true
```

`-p:Dev=true` adds a localhost-only debug HTTP server (see [README_DEV.md](README_DEV.md)); release builds leave it out.
Copy `src/AskaLogistics/bin/Release/AskaLogistics.dll` to `<ASKA>/BepInEx/plugins/` and restart the game.

## Guidelines

- Keep the mod **save-safe**: anything it changes in the game must be undone before saving (see `Demand.RestoreAllForSave`).
- Wrap features in `Guard` so a game update switches them off instead of crashing.
- Never cache Unity objects the mod creates across frames (IL2CPP GC) and never draw game textures in IMGUI.

## License of contributions

This project is licensed under [PolyForm Noncommercial 1.0.0](LICENSE.md). By opening a pull request you agree that
your contribution is licensed under the same terms.

Sponsorships go to the maintainer. Contributing does not entitle you to a share.

Please don't report bugs to the ASKA developers from a modded game – they
[ask for that](https://steamcommunity.com/app/1898300/discussions/0/687490526750995490/). Mod bugs go to this repo's issues.
