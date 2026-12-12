# AskaLogistics – Developer Notes

How the mod is built and tested, and what we learned about the game's code.

## Goal

A BepInEx mod for **ASKA** that does two things:

1. **Smarter workers.** Today villagers pick resource markers and resources almost at random. They should pick by distance, by the walk to storage, and by how crowded the spot is.
2. **Show supply-chain problems.** Shortages, stations nobody works at, idle villagers, stuck villagers.

## Environment

| Thing | Value |
|---|---|
| OS | **Bazzite** (Fedora Atomic, read-only system) |
| Game PC | `ssh user@game-pc` (optional: a separate PC with Steam; the build machine can be the same PC) |
| Build | on the **dev machine** (`~/repos/aska`, dotnet SDK via brew), against DLLs copied to `.game/` |
| Game | ASKA, Windows build, runs under **Proton** |
| Mod loader | **BepInEx 6 IL2CPP** (Bleeding Edge, be.738+) |
| Launch option | `WINEDLLOVERRIDES="winhttp=n,b" %command%` (set ✅; note the `=`) |
| BepInEx | be.793 installed ✅ |
| Game dir (default) | `~/.local/share/Steam/steamapps/common/ASKA` |
| Interop DLLs | `<game>/BepInEx/interop/` (created on first start with BepInEx) |
| Logs | `<game>/BepInEx/LogOutput.log` |
| Mod output | `<game>/BepInEx/AskaLogistics/` |
| Config | `<game>/BepInEx/config/askalogistics.cfg` |

Build and deploy (from dev machine):

```bash
# once / after game update: copy BepInEx core + interop
rsync -a user@game-pc:.local/share/Steam/steamapps/common/ASKA/BepInEx/{core,interop} .game/BepInEx/
dotnet build src/AskaLogistics -c Release -p:AskaGameDir=$PWD/.game -p:Dev=true   # Dev=true includes the debug server; omit for a release
scp src/AskaLogistics/bin/Release/AskaLogistics.dll \
    user@game-pc:.local/share/Steam/steamapps/common/ASKA/BepInEx/plugins/
# then restart the game
```

### Debug HTTP server (in-game, localhost only, port 8765)

```bash
ssh user@game-pc 'curl -s localhost:8765/<route>'
```

| Route | What |
|---|---|
| `/audit` | run audit, print issues |
| `/villagers` | sampler stats per villager |
| `/stations` | every workstation + its tasks |
| `/methods?name=X` | find game methods by name |
| `/objects?type=Full.Name,N` | dump fields of N live objects |
| `/trace?m=Full.Type:Method` | add tracer **without restart** |
| `/tracelog` | last 200 trace lines |
| `/markers` | smart-marker picks vs vanilla, calls/changed/fallbacks/aroundStation |
| `/demand` | recompute demand + auto priority, print it |
| `/assets?type=…` | like /objects but incl. ScriptableObjects |
| `/set?x=Type,field,value` | set a field on all loaded instances (live, not saved) |

## Current state: v0.1, observe only

- ✅ Builds against real interop. ✅ Runs in game: type scan, F8 panel, audit files, debug server.
- **Phase 2 live**: `Logistics/SmartMarkers.cs` (config `[SmartMarkers] Enabled`). First run: 144 calls, 0 errors, 2 picks changed (save has few markers per station).
- HUD: always-on label at the top right. **Not clickable**: the game owns the mouse, so all UI is display-only and F8 toggles the panel.
- Panel: issues grouped, each with a "→ fix" hint. Styles: rich text + 1×1 Texture2D background (works under IL2CPP).
- Auto-fix: `EmptyMarkerRescueRadius` (60 m). When all markers are empty, the game's radius `FindResource` runs around the station. First test: Åse still found nothing → `rescued=0`.
- **Gathering without markers** (`[Gathering] IgnoreMarkers`, wood/stone/forage huts only; hunters + miners keep markers): memory spot of the last find (30 m) → around the hut (100 m, +100 m per miss, max 300 m) → markers. Uses the game's radius `FindResource`. `GatherTuning` also turns on the game's own `FSM_GatherAndHarvest.fallbackWorldSearch` (off for gatherers in vanilla).
- **Demand** (`Logistics/Demand.cs`): recipe inputs (`BlueprintInfo.parts`) of active crafting tasks × `CraftsAhead`. `AutoPriority` raises those gatherer tasks to High and restores the original once the need is met.
- **Save-safe:** prefix on `StorageManager.SaveCurrentSession/_SaveCurrentSession/WriteCurrentSession` restores every original priority before a save and pauses boosting for 60 s, so saves load fine without the mod. No save hook found → auto priority off. Backup: `priority_overrides.txt`.
- **F9 overlay:** recent finds over the world (green = near hut, cyan = memory spot, yellow = marker) + haul-distance stats in the panel.
- **IL2CPP UI lesson:** Texture2D/GUIStyle created by the mod get freed by IL2CPP's GC (`ObjectCollectedException`, even with `il2cpp_gchandle_new`). So nothing is cached: styles are built per OnGUI call, and shapes use `Texture2D.whiteTexture`. Labels get a 1 px shadow.
- **Crash lesson 2:** never draw game textures (`ItemInfo.icon.texture`) from IMGUI: a stale texture pointer gives an AccessViolation that no try/catch stops – the game dies. Icons removed in 0.2.0.
- **Haulers (open):** warehouse workers do NOT take from huts via `FindResource(SETTLEMENT)` – that only finds loose items (rare, mostly null). Hut stock is pulled by some code iterating `ResourceStorage.FindStorageInteraction(pred)` over all storages in fixed order; caller unknown (maybe shared with crafter fetch). Hook removed in 0.2.1; audit shows "Hut full" instead.
- **Bloomery products:** no task/recipe result (kiln recipe `result = null`, kiln makes "Hot Bloom Block", anvil → `Item_Iron_IronBloomHot`). Matched by asset name containing "Bloom".
- **0.3.0:** idle workers help builders (`Villager.AssignToWorkstation(new IWorkstation(ptr))`, open work = `Buildstation.buildProjects.Count`, back home after 10 min / no work / before save, `borrowed.txt` crash backup). Warehouse balance via task priority None (no safe quantity setter). Host detection: `Villager.HasStateAuthority`; clients are view-only. Container slots: `ItemContainer.capacity`, `GetUsedSlotsCount(info)`.
- **Graceful degradation:** `Guard` runs every feature by name; 3 errors (or a missing patch target) switch that feature off for the session, vanilla takes over, panel/HUD show "⚠ … is off".
- **Release:** bump `Version` in Plugin.cs, then `./release.sh .game/bepinex-be793.zip` → `dist/AskaLogistics-<version>-win.zip` (no debug server; refuses to overwrite an existing version). Dev builds: `-p:Dev=true`.
- **Crash lesson:** writing task priority while a save is loading crashed the game. Now (1) a world-ready gate runs audit/demand/tuning only after villagers have existed for 30 s, and (2) the mod uses `WorkstationTaskData.SetPriority()`, never the raw field. Verified: "restored 6 priorities before save".
- `Camera.main` can be null in ASKA → `FindCamera()` falls back to the enabled camera with the highest depth.
- "Stuck" villagers were complain quests: gather priority is 15 and complaining 13, so complaining only happens when there is nothing to gather.
- Removed my own "rescue" search (the game's fallbackWorldSearch does it).
- False alarms removed: stations with `startingWorkerCapacity == 0` (MetalPartsCollector), and idle Build/Healing/Defensive stations.

### Files

```
Directory.Build.props        game / BepInEx paths (AskaGameDir)
src/AskaLogistics/
  Plugin.cs                  entry point, config, host MonoBehaviour (Update/OnGUI)
  Discovery/TypeScanner.cs   dumps types+methods matching keywords → type_scan.txt
  Discovery/MethodTracer.cs  Harmony postfix on methods from config → trace.log
  Audit/ActivitySampler.cs   every N s: each villager's active quest, position, metres walked
  Audit/SupplyChainAudit.cs  checks → issue list + audit_<time>.md
  Audit/AuditPanel.cs        F8 on-screen panel (IMGUI)
  Audit/ToolCheck.cs         worse tool than the best in storage
  Logistics/Demand.cs        recipe-input demand, auto priority, warehouse balance
  Logistics/Trend.cs         stock of each needed item every 60 s → net change per TrendMinutes, runs-out time
README.md                    user-facing
ROADMAP.md                   phases 2–4
```

### Audit checks

- ~~Nobody makes it~~ removed: warehouse slots (Warehouse_T1 has ~300 default slots) are **storage limits, not demand**. Real demand = recipe inputs (Phase 3).
- **Markers empty** (problem): a gatherer's `FindResource` found nothing 3× in a row (from SmartMarkers)
- **Gathering** (info): gatherer stock below its own quota, one line per station
- **No workers**: a station has an active task but 0 villagers
- **Idle station**: has workers, but every task is quantity 0 or priority None
- **No job**: villager without a workstation
- **Idle villager**: idle more than `IdleWarnPercent`
- **Stuck**: same activity and not moving for 6+ samples
- **Worse tool** (#4, warning): worker holds a tool their job needs (`IsItemNeededByVillager`) while a higher `tier` of the same `category` is in storage. Unverified: inventory type found by reflection; check `/villager-items?name=X` first.
- Gap: stock in workshop storages is **not** counted, only `ResourceStorage` slots.

## Game API

Namespaces: `SSSGame`, `SSSGame.AI`, `SandSailorStudio.Inventory`.

### Known to work (used by other published mods)

```
Object.FindObjectsOfType<Villager>()
villager.GetName() / GetWorkstation() / GetSettlement() / GetInventory() / GetQuestRunner()
questRunner.GetActiveQuest()
Object.FindObjectsOfType<ResourceStorage>()   // warehouses, derive from Workstation
resourceStorage._taskDatas                     // list, TryCast<ResourceStorageTaskData>()
task.storageSupply.interaction.Container       // StorageInteraction → ItemContainer
container.GetItemCount(info) / HasSpace(info,n) / GetRemainingCapacity(info)
workstation.GetWorkstationTaskDatas()          // WorkstationTaskData list
task.itemInfoQuantity.itemInfo / .quantity
task.priority                                  // High=0, Med=1, Low=2, None=3
workstation.IsItemNeededByVillager(info, villager)
homestead.GetAgentsCount() / GetAgentsCapacity()
itemInfo.Name / .id / .category / .tier
settlement._settlementCore                     // Eye of Odin
```

### Verified in game

- csproj needs `Fusion.Runtime.dll` (Villager derives from Fusion `NetworkBehaviour`).
- `ResourceStorageTaskData` is in `SSSGame.AI`. `task.priority` is `int`.
- C# `record` and some LINQ lambdas fail: `CS0656 NullableAttribute` (an interop DLL defines a clashing one). Use plain classes and loops.
- **Gatherers are `ResourceStorage`** (Gatherer, WoodCutter, StoneCutter, Hunter…). Tell them apart by `rs.requiredMarkerType`: FORAGING / WOOD / STONE / HUNTING = gatherer, SETTLEMENT = warehouse, 0 = plain storage.
- Crafting task `priority` = position in list. Gatherer/warehouse task `priority` = High 0 … None 3.
- Hunter tasks are `HunterFiltersTaskData` with no item. Meat is not linked to a producer yet.

### Marker selection (found, task 3 ✅)

- `FSM_GatherAndHarvest` (state machine) → `SSSGame.ResourceManager.FindResource(IItemFilter itemFilter, Vector3 agentPos, List availableMarkers, int searchDepth=100, out FindResourceResult, int searchDepthCap=4, int maxTier, IWorldItemInstanceFilter, InstanceActivationContext)` → `WorldItemInstance`.
- Before it: `ResourceManager.CheckHarvestMarker(filter, agentPos, HarvestMarkerAreaType, List availableMarkers, Predicate)`.
- `FSM_GatherAndHarvest+GatherData.availableMarkers` holds the list.
- Vanilla sorts markers by distance to agent: `ResourceManager._SortMarkers(ref pos)`, `_MarkerSortEntry {marker, sqDist}`.
- Our Prefix scores markers, then calls the single-marker `FindResource(…, HarvestMarker, …)` in score order. Villager = nearest to `agentPos` (≤ 2 m). Crowd = other villagers whose last pick was that marker (90 s).
- Trace showed a forager calling `FindResource` every ~3 s and getting `null` (nothing left in its markers). That's a good "no resource" check.

### Unknown: must be found

- How workshop (non-warehouse) storage is accessed.
- Recipe inputs per station task (needed for "demand" checks).

How to find them:

1. Look in `type_scan.txt`.
2. Put candidates in `TraceMethods = Type.Full.Name:Method;...`
3. Restart, then read `trace.log`.
4. Optional: open `BepInEx/interop/Assembly-CSharp.dll` in **ILSpy** (Avalonia build runs on Linux) to read signatures. Method bodies are IL2CPP stubs, so to see the logic use **Cpp2IL** / **Il2CppDumper** + Ghidra.

## Next tasks (in order)

1. ✅ Build. 2. ✅ Runs in game. 3. ✅ Marker method found (see above).
4. **Phase 2** ✅ first version live. Open: NavMesh path length instead of straight line; check `changed` on a save with many markers; resource reservations. Original plan:
   ```
   score = walk(villager→resource) + walk(resource→storage)
         + crowdPenalty × villagersThere + emptyPenalty
   ```
   - Add resource reservations, and "stick to marker until empty".
   - Every weight goes in config, with an on/off switch.
5. Phase 3: count workshop storage, recipe-input demand, throughput per day.
   - ✅ Stock trend (#3): net change over `TrendMinutes` (real time), `runs out` when falling. Dev: `/trend`.
     Open: per game day (needs game clock API); split made vs used (needs crafting/gather patches).

## Rules for this codebase

- **Fail soft.** Every patch is wrapped in try/catch. A Prefix returns `true` (vanilla) on error. Never break a save.
- Patches are found by name. Expect game updates to rename internals.
- Rate-limit logging; never log every frame.
- Multiplayer: villager AI runs on the **host only**, so only the host needs the mod.
- IL2CPP: register MonoBehaviours with `ClassInjector.RegisterTypeInIl2Cpp<T>()`, and give them a `(IntPtr)` constructor. Use `TryCast<T>()`, not C# casts.
- Keep changes small and test in game after each step.

## Reference repos (read their code for API usage)

- https://github.com/Ranensol/Ranensol.BepInEx.Aska.Carpentry: minimal mod template
- https://github.com/mataeo-eh/Improved_Villager_Inventory_Cleanup: **best reference**. Villager FSM, quests, storage rules, diagnostics
- https://github.com/Ranensol/Ranensol.BepInEx.Aska.Villagers: villagers, homesteads
- https://github.com/Ranensol/Ranensol.BepInEx.Aska.Woodcutting: trees, loot spawning
- https://github.com/mataeo-eh/Smolkr_Pen_Gender_Targets: TaskDataPanel UI patches
- https://github.com/radekkpl/askaplus.bepinex.mod: various patches
