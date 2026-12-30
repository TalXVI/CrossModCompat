# My Little UI

Covers My Little UI 1.2.35 with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Error when a sapling finishes growing or disappears while you look at it

Fix group: `MyLittleUI.Saplings`. Runs on clients.

**What you see.** When My Little UI's plant hover progress is enabled, a sapling or growing crop you look at can finish growing or get destroyed. My Little UI still tries to read the plant's growth time and throws an error.

**What My Little UI does.** `MyLittleUI.MyLittleUI.Plant_GetHoverText_Duration` postfixes `Plant.GetHoverText`. Unlike My Little UI's hover postfixes for `Pickable`, `Tameable`, `Character`, and `EggGrow`, this postfix never checks `m_nview.IsValid()`. After checking `modEnabled`, `hoverPlantEnabled`, `hoverPlant.Value != 0`, `!string.IsNullOrWhiteSpace(__result)`, and `__instance.GetStatus() == Plant.Status.Healthy`, the postfix calls `__instance.TimeSincePlanted()`. Inside `Plant.TimeSincePlanted()`, Valheim calls `m_nview.GetZDO().GetLong(...)`, which throws a `NullReferenceException` once Valheim clears the plant's ZDO.

**What CrossModCompat changes.** A `Priority.First` postfix on `Plant.GetHoverText` checks `m_nview.IsValid()` on the `Plant` and sets `__result` to `""` when the `ZNetView` is no longer valid. Because `Plant_GetHoverText_Duration` returns early when `__result` is empty or whitespace, `Plant_GetHoverText_Duration` skips reading the growth time.

**A fix in My Little UI.** At the start of `Plant_GetHoverText_Duration.Postfix`, check `__instance.m_nview != null && __instance.m_nview.IsValid()` before calling `__instance.TimeSincePlanted()`. That check matches the guard already used in `Pickable_GetHoverText_Duration` and `EggGrow_GetHoverText_EggGrow`.

## Hotbar ammo count rewrites the same text every update

Fix group: `MyLittleUI.AmmoCount`. Runs on clients.

**What My Little UI does.** On every `HotkeyBar.UpdateIcons` refresh for an active slot with a live player and item, `MyLittleUI.AmmoCountIcon.ElementExtraData.UpdateState` counts matching ammo. Whenever `modEnabled`, `templates.Ready`, `ammoCountEnabled`, and a positive ammo count hold, it creates `m_ammo` from `templates.Amount` if needed and calls `m_ammo.SetText(...)` with the count's `ToString()`. It never checks whether `m_ammo.text` already shows that count. Every refresh allocates a string and dirties the `TMP_Text` label even when the count has not changed.

**What CrossModCompat changes.** A transpiler on `MyLittleUI.AmmoCountIcon.ElementExtraData.UpdateState` replaces the `m_ammo.SetText(...)` call and its `int.ToString()` argument with a helper. That helper compares the ammo count's digits against `m_ammo.text` without allocating and calls `m_ammo.SetText(...)` only when the number changes. CrossModCompat leaves bait counts written to `baitAmount` on My Little UI's usual path.

**A fix in My Little UI.** Store the last displayed ammo count on `ElementExtraData`, reset that cached count in `Bind` and `Hide`, and call `m_ammo.SetText(...)` only when the count changes.

## Related fixes on other pages

- **Spell counts from MagicRevamp spellbooks.** Covered under `MagicRevamp.AmmoDisplay` (needs MagicRevamp 1.5.1 and Backpacks 1.3.10 (Hexium)) in [MagicRevamp](MagicRevamp.md#my-little-ui-misses-spells-stored-in-your-spellbook).
