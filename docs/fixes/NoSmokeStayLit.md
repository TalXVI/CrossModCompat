# NoSmokeStayLit

Covers NoSmokeStayLit 2.4.4 with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Can't toggle fireplace mode when another peer owns the fireplace

Fix group: `NoSmokeStayLit.Controls`. Runs on clients.

**What you see.** Pressing the toggle key on a fireplace or torch owned by another player or the server prints `Cannot toggle (not owner)` and leaves its mode unchanged.

**What NoSmokeStayLit does.** `NoSmokeStayLit.TastyUtils.ToggleStation` and `TastyUtils.ToggleStationOnOff`, which handle smelters and other stations, call `ZNetView.ClaimOwnership()` when `!IsOwner()` before writing to the ZDO. `TastyUtils.ToggleFireplaceMode` checks `!component.IsOwner()` and exits with `Cannot toggle (not owner)` without claiming ownership first.

**What CrossModCompat changes.** A prefix on `NoSmokeStayLit.TastyUtils.ToggleFireplaceMode` calls `ClaimOwnership()` on the fireplace's `m_nview` whenever `m_nview` is non-null and valid, matching what NoSmokeStayLit already does for smelters.

**A fix in NoSmokeStayLit.** In `TastyUtils.ToggleFireplaceMode`, call `component.ClaimOwnership()` when `!component.IsOwner()`, the same way `ToggleStationOnOff` already does.

## Loaded fires log errors when leaving a world or shutting down

Fix group: `NoSmokeStayLit.Leaving`. Runs on clients and the server.

**What you see.** Leaving a world or shutting down a dedicated server logs errors from loaded fireplaces and torches.

**What NoSmokeStayLit does.** `NoSmokeStayLit.Patches.FireplaceIsBurning_Patch.Postfix` runs on `Fireplace.IsBurning`, which fires periodically through `Fireplace.UpdateFireplace` and other fireplace checks. On its first line, the postfix reads the private `m_smoothDayFraction` field from `EnvMan.instance` through reflection. Later in the method, it calls `EnvMan.instance.GetCurrentEnvironment()` for timed torches. During world unload or server shutdown, `EnvMan.OnDestroy` can set `EnvMan.instance` to null while `Fireplace` instances still run. The first-line reflection read throws a `TargetException` right away, and the later `GetCurrentEnvironment()` call would throw a `NullReferenceException` if reached while `EnvMan.instance` is null.

**What CrossModCompat changes.** A prefix on `FireplaceIsBurning_Patch.Postfix` skips the postfix whenever `EnvMan.instance == null`.

**A fix in NoSmokeStayLit.** At the start of `FireplaceIsBurning_Patch.Postfix`, return early when `EnvMan.instance == null`.
