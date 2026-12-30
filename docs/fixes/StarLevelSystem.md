# StarLevelSystem

Covers StarLevelSystem 1.38.1 with Valheim 1.0.32. The Love Potion entry also needs ValheimCommunityPatch 0.54.0.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Extra creatures appear inside your base

Fix group: `StarLevelSystem.Twins`. Runs on clients and the server.

**What you see.** StarLevelSystem can add extra creatures next to one that has just appeared, and more than one when a spawn multiplier is above 2x. Any of those extra creatures can land inside your base, right next to your workbench.

**What StarLevelSystem does.** When `ccEntry.SpawnRateModifier` is above `1f`, `Spawnrate.CheckSetApplySpawnrate` loops once per extra spawn and rolls `Random.value <= spawnRateModifier`. For each extra spawn outside dungeons (`transform.position.y < 3000f`), it picks a spot with `DetermineOffsetPosition(position, 15f)`. That method chooses a random point up to 12 m from the original (the 15 m radius times 0.8) and places it at the new spot's ground height. If the original position was more than 2 m below ground, the method also adds a vertical offset equal to that depth below ground. Before placing the creature, `CheckSetApplySpawnrate` checks only `WorldProtection.IsArea(spot, Protect.Spawns)`, which covers areas that other mods register with StarLevelSystem. Valheim's `SpawnSystem.IsSpawnPointGood` refuses spots inside a player base whenever `!spawn.m_insidePlayerBase`. This path never runs that check, so wild extra spawns can still land inside a base.

**What CrossModCompat changes.** Right after the `IsArea` call, CrossModCompat also rejects the spot when it falls inside a player base. Loaded bases match when `EffectArea.IsPointInsideArea(spot, EffectArea.Type.PlayerBase) != null`. When ValheimCommunityPatch is installed and its `SpawnInsideBasePatch.Enabled.Value` toggle is on, CrossModCompat also checks `SpawnInsideBasePatch.IsUnderUnloadedBase` so unloaded bases count too. CrossModCompat skips this check when the original creature is tamed or when the original creature already stood inside the base. Tames can still get extra spawns at home when StarLevelSystem's `SpawnMultiplicationAppliesToTames` is on.

**A fix in StarLevelSystem.** In `CheckSetApplySpawnrate`, check `EffectArea.IsPointInsideArea(spot, EffectArea.Type.PlayerBase)` next to `IsArea` for loaded bases, and check unloaded bases or delegate to ValheimCommunityPatch's unloaded-base check when that mod is installed. Skip the base check when the creature is tamed or when the original position is already inside a base.

## Missing Woodcutting drops with ImpactfulSkills

Fix group: `StarLevelSystem.Woodcutting`. Runs on clients and the server. Needs ImpactfulSkills 0.30.0.

**What you see.** Felling a tree gives you its regular drops but none of the extra drops from your Woodcutting skill.

**What the mods do.** In `TreeBase.RPC_Damage`, ImpactfulSkills inserts `Woodcutting.IncreaseTreeDrops` after `DropTable.GetDropList`. StarLevelSystem replaces that loop with `TreebaseDropDestroyedItems`. If StarLevelSystem runs first, ImpactfulSkills can't find the call. If it runs second, it removes the bonus along with the loop.

**What CrossModCompat changes.** After the two mods edit the method, CrossModCompat calls `IncreaseTreeDrops` with the tree and the original hit just after `TreebaseDropDestroyedItems`. ImpactfulSkills still decides whether the attacker earns a bonus and rolls the extra drops.

**A fix in ImpactfulSkills.** When StarLevelSystem replaces the loop, look for its drop call and add the bonus there.

## Love Potion trolls spawn without a star

Fix group: `StarLevelSystem.LovePotion`. Runs on clients and the server (vanilla `SpawnSystem.UpdateSpawning` requires a local player, and ValheimCommunityPatch skips `LovePotionSpawnPatch` on headless dedicated servers unless `Patch Every Side` is on). Needs ValheimCommunityPatch.

**What you see.** The trolls a Love Potion attracts are supposed to have at least one star. With StarLevelSystem installed, some arrive with none.

**What the two mods do.** When ValheimCommunityPatch's `Fix Love Potion Spawns` toggle is enabled (on by default), its `LovePotionSpawnPatch` wraps `SpawnSystem.UpdateSpawnList` in a prefix and finalizer. While the potion is active, `Raise` lifts each matching spawner's `m_spawnChance`, `m_maxSpawned`, and `m_minLevel`, and bumps `m_maxLevel` to at least `m_minLevel + 1`. Once the spawn list finishes, `Restore` puts the original values back. That temporary lift is how vanilla's level roll gets a floor of one star.

StarLevelSystem breaks that floor in two places. First, `LevelPatches.SpawnSystemSpawnPatch.Prefix` resets `critter.m_minLevel = 1` at the start of `SpawnSystem.Spawn`, so vanilla's roll starts back at level 1. Second, `LevelSelection.DetermineLevel` rolls from StarLevelSystem's own biome and creature settings and never reads the spawner's `m_minLevel` or `m_maxLevel`, so a troll that the potion promised a star can roll level 1. `SpawnSystemSpawnPatch.Transpiler` also injects an early `LevelSelection.SetCharacterLevelControl` call right after `Instantiate`, via `SpawnSystemSetCharacterWithoutZoneLimits`, with a hard-coded `1` before vanilla rolls. It then replaces vanilla's `Character.SetLevel` call with a second `SetCharacterLevelControl` call that receives vanilla's roll after `critter.m_minLevel` was already reset to `1`. That path handles creatures excluded from StarLevelSystem's level control and spawns with `ControlSpawnerLevels` turned off.

**What CrossModCompat changes.** When `LovePotionSpawnPatch.Raise` lifts a spawner's `m_minLevel`, CrossModCompat records the new minimum for that `SpawnSystem.SpawnData`. While `SpawnSystem.Spawn` runs for one of those spawners, CrossModCompat raises both the result of `LevelSelection.DetermineLevel` and the fallback level passed to `LevelSelection.SetCharacterLevelControl` to that minimum. CrossModCompat leaves a `DetermineLevel` result of `0` unchanged. StarLevelSystem returns `0` when `allowRoll` is false and the creature has no level yet, because another player's game will roll it. `LovePotionSpawnPatch.Restore` clears the recorded minimums.

**A fix in StarLevelSystem.** Stop resetting `critter.m_minLevel = 1` in `SpawnSystemSpawnPatch.Prefix`. Pass `critter.m_minLevel` into the early `SpawnSystemSetCharacterWithoutZoneLimits` call to `LevelSelection.SetCharacterLevelControl`, which runs right after `Instantiate` before vanilla rolls. Because the later call already receives vanilla's rolled level, excluded creatures and spawns with `ControlSpawnerLevels` disabled keep the floor. Also pass `critter.m_minLevel` through `CreatureSpawnerSetup` into `DetermineLevel` so `critter.m_minLevel` acts as a minimum whenever it is above the configured floor.
