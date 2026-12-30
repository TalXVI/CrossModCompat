# TeleportEverything

Covers TeleportEverything 3.0.20 with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Hotkeys still fire while the configuration panel is open

Fix group: `UI.TeleportEverything`. Runs on clients.

**What you see.** TeleportEverything blocks movement and combat while its configuration panel is open. Hotkeys such as interact, the hotbar slots, the radial and emote menus, and mod hotkeys like OdinShip's still fire.

**What TeleportEverything does.** While `ConfigurationPanel.IsOpen` is true, `PlayerControllerPatches` postfixes `PlayerController.TakeInput(bool)` to return `false`, and `ZInputPatches` zeroes out the mouse wheel. Returning `false` blocks movement, attacks, blocking, jumping, crouching, and running in `PlayerController.FixedUpdate`, and blocks camera look through `TakeInput(look: true)` in `PlayerController.LateUpdate`. To block the rest of gameplay input, `CharacterPatches` postfixes `Character.TakeInput()` and sets `__result = false` when `TeleportEverythingPlugin.IsEnabled && ConfigurationPanel.IsOpen && __instance == Player.m_localPlayer`.

The problem is that `Player` overrides `Character.TakeInput()` with `Player.TakeInput()` and never calls `base.TakeInput()`. In `Player.Update`, interact, guardian power, the auto-pickup toggle, hotbar slots 1 through 8, radial menu input, and placement all gate on `Player.TakeInput()`. Actual `AutoPickup` runs in `Player.FixedUpdate`. Mods that check gameplay input hit the `Player` override too. Because the game never calls `Character.TakeInput()` for the local player, `CharacterPatches.Postfix` never runs.

**What CrossModCompat changes.** CrossModCompat attaches `TeleportEverything.Patches.CharacterPatches.Postfix` directly as a postfix on `Player.TakeInput()` with `Priority.Last`. While `ConfigurationPanel.IsOpen` is true and `TeleportEverythingPlugin.IsEnabled` is on, `Player.TakeInput()` returns `false` for the local player and blocks those gameplay hotkeys too.

**A fix in TeleportEverything.** In `CharacterPatches`, target `Player.TakeInput`, or patch `Player.TakeInput` alongside `Character.TakeInput`.
