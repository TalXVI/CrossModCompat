# BetterMap

Covers BetterMap 1.1.1 with Valheim 1.0.32. The CartographySkill entry also needs CartographySkill 3.2.0.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Session state lingers after logout and recent discoveries miss saves

Fix group: `Map.Session`. Runs on clients and the server.

**What you see.** Opening another world without restarting Valheim can trigger errors from stale BetterMap data, and your character save can miss recent automatic pin discoveries.

**What BetterMap does.** `BetterMap.Scripts.Vehicles.VehiclePatches.Game_Logout_Postfix` hooks `Game.Logout` and calls only `VehicleRpc.Reset()` and `VehicleMemory.Forget()`. `Game.Logout` runs even when you cancel a low-disk-space exit prompt and stay in the world. Meanwhile, logout never clears most of BetterMap's static state: `PinRecord`, `VehicleTracker`, `CreatureTracker`, `VehicleIndex`, `AutoPins._holds` and `_nextSweep`, `PinNames._categories`, `PortalPins` caches, `VehicleKinds` caches, and `CreatureStars._gaveUp`. BetterMap also calls `PinRecord.Flush()` only from `AutoPins.Tick` and `PortalPins.Destroyed`, not before `PlayerProfile.SavePlayerData`, so discoveries made since the last tick can miss a save.

**What CrossModCompat changes.** CrossModCompat suppresses `VehiclePatches.Game_Logout_Postfix`. Before `PlayerProfile.SavePlayerData(Player)` runs, CrossModCompat flushes `PinRecord` if the saved player matches the player `PinRecord.Load` bound to, and blocks `PinRecord.Flush` if `Player.m_localPlayer` changed. `PinRecord.Load` and `VehicleMemory.Load` also reset when `Player.m_localPlayer` changes. When `Game.Shutdown` finishes with `m_shuttingDown` set, or when Valheim constructs a new `ZDOMan`, CrossModCompat resets all of BetterMap's session caches and clears `Map.Persistence`'s session state. CrossModCompat leaves `AutoPins._forgotten` untouched so `Forget Pinned Places` still runs once per launch.

**A fix in BetterMap.** Call `PinRecord.Flush()` before `PlayerProfile.SavePlayerData`. Move session cleanup from `Game.Logout` to world initialization and `Game.Shutdown` when `m_shuttingDown` is true, and reset all static pin, portal, vehicle, and creature caches there.

## Saved pins change categories and shared auto-pins duplicate

Fix group: `Map.Persistence`. Runs on clients.

**What you see.** Custom BetterMap pins can load under the wrong category the next time you play or after you share them at a cartography table. Visiting a place where you already received an automatic BetterMap pin from a cartography table also adds a second pin on top of the first.

**What BetterMap does.** `BetterMap.Scripts.Pins.PinLegend.Build` assigns custom `Minimap.PinType` integer values starting after the current `m_visibleIconTypes.Length` or the vanilla `PinType` count. Valheim's `Minimap.GetMapData` and `GetSharedMapData` write `(int)pin.m_type` directly. If those slot numbers shift between sessions or mod lists, saved pins load under the wrong category. `AutoPins.Restore` tries to recover icons by guessing from pin names. Meanwhile, `AutoPins.Sweep`, `AutoPins.Inside` (before calling `AutoPins.Place`), and `AutoPins.Portal` check only `PinRecord.Has`. Because `PinRecord` has no entry for automatic pins received from a cartography table, walking near that location places a duplicate pin.

**What CrossModCompat changes.** CrossModCompat postfixes `Minimap.GetMapData` and `Minimap.GetSharedMapData` to append a binary trailer (`Magic = 0x444E4D50`, `"DNMP"`, version 2, kept from DeepNorthCompat so older saves load). The trailer records each saved pin's `PinCategory`, automatic flag, and legacy flag. Vanilla Valheim and readers without CrossModCompat stop at the end of the native payload. On `Minimap.SetMapData` and `Minimap.AddSharedMapData`, CrossModCompat reads the trailer and resolves pre-trailer legacy pins against `PinRules` and `BetterMap.pinned` only when name and position produce a single unambiguous category. Before Valheim parses the bytes, CrossModCompat translates each saved `PinType` slot, using `PortalPins.PinType` for portals and `PinLegend.TypeOf(category)` for boss altars and allocated legend categories. Unavailable categories stay untouched until `PinLegend` allocates a slot. During load, CrossModCompat keeps hidden filter toggles intact, suppresses `AutoPins.Restore`, and updates pin types and icons once `PinLegend` is ready. Prefixes on `AutoPins.Place` and `AutoPins.Portal` skip placement when an automatic pin of the same category already exists within the merge distance. Those prefixes record discovery only for your own pins so reading a cartography table again doesn't block re-discovery. Manual `Minimap.RemovePin(Vector3, float)` calls still record discovery so pins you delete yourself stay gone.

**A fix in BetterMap.** Save each pin's `PinCategory` and automatic flag alongside map and shared-map data, and remap `PinType` slots on load. In `AutoPins.Place` and `AutoPins.Portal`, check for existing automatic pins within `Plugin.autoPinMergeDistance` (`Merge Distance`) before adding a new pin.

## Portal renames drop pin data and shared portal pins stay after destruction

Fix group: `Map.Portals`. Runs on clients (requires `Map.Persistence`).

**What you see.** Renaming a portal removes and recreates its pin, losing the pin's author, owner, and check mark, and doesn't update another player's map. Destroying a portal whose automatic pin came from a cartography table leaves that pin behind. If you also placed a manual portal pin at that portal, destroying the portal can delete your manual pin instead.

**What BetterMap does.** `BetterMap.Scripts.Pins.NamedPins.Retag` runs only when the local player retags a portal. It finds the nearest pin of `PortalPins.PinType` within 2 m, deletes that pin with `RemovePin`, and adds a new pin with `PinFilters.AddQuietly`. `PortalPins.Destroyed` calls `PinRecord.Remove(PinCategory.Portal, position, 2f)` first and returns early if it finds no discovery record for that category within 2 m. Automatic portal pins received from a cartography table normally have no discovery record unless your character already has a local portal discovery record within 2 m. When `PortalPins.Destroyed` continues, it scans every pin in `MapPins.Of(instance)` matching `PortalPins.PinType`, including manually placed portal pins.

**What CrossModCompat changes.** CrossModCompat suppresses `NamedPins.Retag` and prefixes `AutoPins.Portal`. Whenever either player renames a portal in auto-pin range, the prefix renames any automatic portal pin within 0.1 m in place. It rebuilds the `PinNameData` marker on the same `PinData` instance, keeping the author, owner, and check mark intact. On `PortalPins.Destroyed`, a prefix seeds a `PinRecord` entry whenever an automatic portal pin exists within 2 m so shared automatic pins pass `PinRecord.Remove`. A transpiler also replaces `MapPins.Of` so `Destroyed` considers only automatic portal pins tracked by `Map.Persistence` and leaves manual pins alone.

**A fix in BetterMap.** Rename existing automatic portal pins in place inside `AutoPins.Portal` instead of deleting and recreating them in `NamedPins.Retag`. Track automatic portal pins separately from manual pins so `PortalPins.Destroyed` removes shared automatic pins without touching manual pins.

## Moving distant vehicles and turning vehicles don't redraw the map

Fix group: `Map.VehicleUpdates`. Runs on clients.

**What you see.** When a distant tracked vehicle moves, or a nearby vehicle turns in place without moving, its pin on the map keeps showing the old position or heading.

**What BetterMap does.** `BetterMap.Scripts.Vehicles.VehicleTracker.Reconcile` updates `Pin.m_pos` and `Heading` for distant vehicles (`value.Instance == null`) without calling `MapPins.RequestRedraw()`. `VehicleTracker.UpdatePositions` updates both `Pin.m_pos` and `Heading` for loaded nearby vehicles, but it sets its dirty flag to call `MapPins.RequestRedraw()` only when `m_pos` changes, not when `Heading` changes. Because `VehicleTracker.RestylePins` runs during `Minimap.UpdatePins`, the icon stays frozen until something else forces a pin redraw.

**What CrossModCompat changes.** CrossModCompat transpiles `VehicleTracker.Reconcile` and `VehicleTracker.UpdatePositions` so writes to `PinData.m_pos` and `Tracked.Heading` set `Minimap.m_pinUpdateRequired = true` whenever the position or heading changes.

**A fix in BetterMap.** In `VehicleTracker.Reconcile`, call `MapPins.RequestRedraw()` whenever a distant vehicle's position or heading changes. In `VehicleTracker.UpdatePositions`, call `MapPins.RequestRedraw()` when `Heading` changes as well.

## BetterMap overrides CartographySkill's explore radius

Fix group: `Map.Cartography`. Runs on clients. Needs CartographySkill.

**What you see.** With BetterMap and CartographySkill both installed, leveling CartographySkill doesn't increase how much of the map you reveal around you.

**What the two mods do.** `BetterMap.Scripts.Map.MapPatches.Minimap_UpdateExplore_Prefix` runs before `Minimap.UpdateExplore` and overwrites `__instance.m_exploreRadius = Plugin.explorationRadius.Value` on every call. That overwrite replaces the radius that `Advize_CartographySkill.CartographySkill.UpdateExploreRadius` computes from `BaseExploreRadius + ExploreRadiusIncrease * skillFactor * 100`.

**What CrossModCompat changes.** CrossModCompat prefixes `MapPatches.Minimap_UpdateExplore_Prefix`. While CartographySkill's `EnableSkill` is on, CrossModCompat skips BetterMap's overwrite and calls `CartographySkill.UpdateExploreRadius()` whenever your skill factor, `BaseExploreRadius`, `ExploreRadiusIncrease`, or `Minimap.m_exploreRadius` changes. CrossModCompat caches those last values so `UpdateExploreRadius` doesn't run and format its debug string on every tick. When `EnableSkill` is off, BetterMap's `Plugin.explorationRadius` (`Exploration Radius`) applies normally.

**A fix in BetterMap.** When CartographySkill is present and `EnableSkill` is on, skip setting `m_exploreRadius` in `Minimap_UpdateExplore_Prefix`, or add a toggle to leave `m_exploreRadius` alone.
