# AzuExtendedPlayerInventory

Covers AzuExtendedPlayerInventory 2.6.6 (Hexium) with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Character preview restarts its animation on nearby spawns and gear swaps

Fix group: `Preview.AzuEPI`. Runs on clients.

**What you see.** Whenever a nearby creature spawns or picks an attack, or when you swap your own gear, AzuExtendedPlayerInventory restarts the animation on your character preview.

**What AzuExtendedPlayerInventory does.** `AzuEPI.Game.PlayerPreview.PreviewInstantRefresh_EquipItem` and `PreviewInstantRefresh_UnequipItem` postfix `Humanoid.EquipItem` and `Humanoid.UnequipItem` without checking which `Humanoid` ran. Because creatures also equip and unequip items when they spawn or choose attacks, both postfixes fire for nearby creatures and other players as well as `Player.m_localPlayer`. Each postfix calls `PlayerPreviewManager.TryRefresh()`, which calls `PlayerPreviewManager.SetPreviewPose(Player.m_localPlayer, playerPreviewComp)`. `SetPreviewPose` resets every animator parameter on the preview clone and calls `animator.Play("Movement", 0, 0f)` to restart the idle animation from the beginning. AzuExtendedPlayerInventory already keeps the preview synced for the local player through two other postfixes: `PreviewInstantRefresh_VisEquipmentPatch` on `VisEquipment.UpdateEquipmentVisuals` and `UpdatePlayerPreviewVisuals` on `Humanoid.SetupAnimationState`. Neither of those postfixes restarts the animation. The only thing `PlayerPreviewManager.UpdatePlayerPreview` leaves out is the weapon stance (`"statei"` and `"statef"`).

**What CrossModCompat changes.** At startup, CrossModCompat checks that both local-player hooks (`PreviewInstantRefresh_VisEquipmentPatch` and `UpdatePlayerPreviewVisuals`) are in place. Once confirmed, CrossModCompat adds a `Priority.Last` postfix to `PlayerPreviewManager.UpdatePlayerPreview(Humanoid)`. That postfix copies `"statei"` and `"statef"` from the local player's `Character.m_animator` onto `AzuEPICharacterPanel.playerPreviewComp`'s `m_animator`. CrossModCompat then removes `PreviewInstantRefresh_EquipItem.Postfix` from `Humanoid.EquipItem` and `PreviewInstantRefresh_UnequipItem.Postfix` from `Humanoid.UnequipItem`. Swapping gear still updates the preview visuals and weapon stance without restarting the animation, and other characters and creatures no longer touch the preview.

**A fix in AzuExtendedPlayerInventory.** Remove `PreviewInstantRefresh_EquipItem` and `PreviewInstantRefresh_UnequipItem`. Alternatively, limit both postfixes to `Player.m_localPlayer` and skip `SetPreviewPose` during normal refreshes. In `PlayerPreviewManager.UpdatePlayerPreview`, copy `"statei"` and `"statef"` from the source `Humanoid`'s `m_animator` so weapon stance updates without calling `animator.Play("Movement", 0, 0f)`.
