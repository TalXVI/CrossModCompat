# PlantEasily

Covers PlantEasily 2.3.1 with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Multi-ingredient recipes only scale the first ingredient across the grid

Fix group: `PlantEasily.GridCost`. Runs on clients.

**What you see.** When a plantable piece needs more than one ingredient, the planting grid multiplies only the first ingredient by the number of plants. It checks every other ingredient as if you were planting one plant.

**What PlantEasily does.** `Advize_PlantEasily.GhostGrid.Update` saves `piece.m_resources[0].m_amount` and calls `UpdateGhost` for cell 0 before scaling. In its batch loop, it calls `UpdatePieceCost(piece, ghostIndex, baseCost)` before each cell's `UpdateGhost` call to set `piece.m_resources[0].m_amount = baseCost * (ghostIndex + 1)`, then resets index 0 at the end of `Update`. Every entry after `m_resources[0]` stays at its single-plant amount when `UpdateGhostStatus` calls `player.HaveRequirements(piece, RequirementMode.CanBuild)`.

**What CrossModCompat changes.** A prefix on `GhostGrid.UpdateGhost` and a finalizer on `GhostGrid.Update` extend scaling to the rest of `piece.m_resources`. On index 0, before any scaling runs, CrossModCompat snapshots every `m_amount` when `piece.m_resources` has at least two entries and no null entries. On later indices, CrossModCompat sets `m_resources[1..]` to `baseAmount * (index + 1)` and leaves index 0 to PlantEasily. The finalizer on `GhostGrid.Update` always restores every `m_resources[i].m_amount` to its original value, even if `UpdateGhost` throws halfway through.

**A fix in PlantEasily.** In `GhostGrid.Update` and `UpdatePieceCost`, save and scale every entry of `piece.m_resources`, then restore all of them in a `try` and `finally` block.

## Inventory changes let you plant the whole grid without enough seeds

Fix group: `PlantEasily.GridCost`. Runs on clients.

**What you see.** If your inventory changes while you hold the cultivator still, such as when you pick up a branch, PlantEasily resets the grid without re-checking it. Every spot shows as plantable until you move or rotate. Planting right then places the whole grid even when you have seeds for only 1 or 2 plants, and even on spots where nothing can grow.

**What PlantEasily does.** When your inventory changes, Valheim's `Player.OnInventoryChanged` calls `UpdateAvailablePiecesList()`, which calls `Player.SetupPlacementGhost()`. When the selected piece name has not changed, PlantEasily's `PlacementPatches.PlayerSetupPlacementGhost.Postfix` sets `_preservePool = true` in `DetectPieceChange` and keeps the existing `ExtraGhosts` pool. It then calls `GhostGrid.BuildGrid`, which clears `GhostPlacementStatus` and runs `GhostGrid.InitializeGhosts`. `InitializeGhosts` adds `Status.Healthy` for every cell in `GhostPlacementStatus` without incrementing `_gridVersion`. Because the reused `ExtraGhosts` still have `GhostCache.lastUpdatedVersion == _gridVersion`, `UpdateGhost` skips re-evaluating them until `UpdateGridVersion` sees a change in base position, rotation, or grid size. When you click, `PlacementPatches.PlayerPlacePiece.Postfix` plants every extra ghost whose `GhostPlacementStatus` is `Status.Healthy`.

**What CrossModCompat changes.** A postfix on `GhostGrid.InitializeGhosts` increments `GhostGrid._gridVersion` and sets every extra cell (`index >= 1`) in `GhostPlacementStatus` to `Status.LackResources`. Cell 0 has no `GhostCache` and is checked every frame. The extra cells stay unplantable until `GhostGrid.Update` finishes re-checking them in its per-frame batches. When `m_noPlacementCost` is enabled, `PlacementPatches.PlayerPlacePiece.Postfix` still accepts `Status.LackResources`.

**A fix in PlantEasily.** In `GhostGrid.InitializeGhosts` or `BuildGrid`, increment `_gridVersion` and initialize extra cells in `GhostPlacementStatus` to `Status.LackResources` or another non-plantable status until `UpdateGhostStatus` evaluates them.
