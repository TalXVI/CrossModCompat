# PlantEverything

Covers PlantEverything 1.21.4 with NoBuildDust 1.0.7 (Hexium) or NoCultivatorDust 1.0.7 (Hexium) and Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Placement dust returns on PlantEverything pieces after joining a server

Fix group: `PlantEverything.Dust`. Runs on clients. Needs NoBuildDust or NoCultivatorDust.

**What you see.** PlantEverything's bushes, pickables, and decorative pieces show placement dust again after you join a server or synced settings apply, even with NoBuildDust or NoCultivatorDust installed.

**What the mods do.** Both `NoBuildDust.ZNetSceneAwakePatch` and `NoCultivatorDust.ZNetSceneAwakePatch` strip `"vfx"` entries from `Piece.m_placeEffect.m_effectPrefabs` once in a `ZNetScene.Awake` postfix at `Priority.Last` (`0`). `NoCultivatorDust.PiecePlacePiecePatch` also strips them during `Player.PlacePiece`, but only for pieces whose name contains `"replant"` or `"cultivate"`. PlantEverything runs `Advize_PlantEverything.PluginInitUtils.InitPieces` during `ZNetScene.Awake`. It runs `InitPieces` again whenever server config sync or a config change reinitializes pieces, through `ServerSyncPatches` (`ConfigSync.RPC_FromServerConfigSync`, `RPC_FromOtherClientConfigSync`, and `resetConfigsFromServer`) and `ConfigEventHandlers` (`PieceSettingChanged` and `CoreSettingChanged`). Each call to `InitPieces` assigns a new 2-element `m_placeEffect.m_effectPrefabs` array containing `vfx_Place_wood_pole` and `sfx_build_cultivator`, which puts the dust VFX back after the dust mods have already run.

**What CrossModCompat changes.** A postfix on `Advize_PlantEverything.PluginInitUtils.InitPieces` at `Priority.Last` iterates `StaticMembers.pieceRefs` and removes any `m_placeEffect.m_effectPrefabs` entry whose prefab name contains `"vfx"`. The postfix uses the same filter that NoBuildDust and NoCultivatorDust use, so the dust stays off while `sfx_build_cultivator` still plays.

**A fix in PlantEverything or the dust mods.** In PlantEverything, populate `m_placeEffect.m_effectPrefabs` only when that piece's array is null or empty, or track initialization per piece instead of overwriting on every `InitPieces` pass. Already-initialized pieces then keep edits from other mods, while pieces added later (such as synced extra resources) still get their placement effect and sound. Alternatively, in the dust mods, strip `"vfx"` effects lazily in `Player.PlacePiece` for each mod's scope instead of only once during `ZNetScene.Awake`: all pieces for NoBuildDust, or Cultivator pieces for NoCultivatorDust.
