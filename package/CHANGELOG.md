# Changelog

## 1.0.6

- Supports ValPerfMonitor 1.0.4 and 1.6.1.
- Fixes an issue where your character got stuck respawning after joining a world again with ValPerfMonitor and ValheimPerformanceOptimizations installed.

## 1.0.5

- Supports AdvancedTerrainModifiers 1.6.2.
- Supports BetterMap 1.1.1. BetterMap fixed the crash when joining a server, so this mod no longer needs to fix trader pins.
- Supports FarLands 1.7.0.
- Supports ImpactfulSkills 0.29.0.
- Supports ReforgedPotential 2.0.13.
- Supports SteadyFrame 1.3.9.
- Supports Valheim Visuals 1.5.1.
- Supports ValheimCommunityPatch 0.51.0.
- Supports ValheimPerformanceOptimizations 2.5.1.
- Fixes an issue where the Forge of Potential showed two different sets of upgrade chances with ImpactfulSkills and ReforgedPotential installed.
- Fixes an issue where ValheimPerformanceOptimizations could make buildings in newly explored areas show up again after FarLands had already hidden them.

## 1.0.4

- Fixes a conflict between OdinArchitect and ImpactfulSkills that could leave plants in planters ignoring heat and cold after the farming bonus was turned off.

## 1.0.3

- Supports ValheimCommunityPatch 0.49.0.
- Fixes a crash in BetterMap 1.1.0 that left players stuck on a black screen when joining a server and broke trader pins on the map, even when `Reveal Traders` is off. Turning `Reveal Traders` on works again too.

## 1.0.2

- Supports Network 1.1.1. If you also have Zen.ModLib installed, dedicated servers will no longer have both mods sending world updates at the same time.
- The Decorative Ship Construction fix works with OdinShip 0.8.8 again. OdinShip 0.8.8 added collision to the hull, which caused the fix to turn itself off.

## 1.0.1

- Supports Zen.ModLib 1.15.3.

## 1.0.0

- First release of CrossModCompat, the successor to DeepNorthCompat, rewritten with all of the same fixes under a new name. Remove DeepNorthCompat when you install this so you don't run both at once.
- Existing worlds and map pins from DeepNorthCompat carry over, so filled pickaxe holes stay filled and pins keep their categories.
- Settings are now read from `BepInEx/config/CrossModCompat.cfg`.
- The `/dnc_mark` and `/dnc_report` diagnostics commands moved to a separate DiagLayer mod.
- Supports Valheim 1.0.32 and the mod versions listed in the README.
