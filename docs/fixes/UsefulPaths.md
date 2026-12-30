# UsefulPaths

Covers UsefulPaths 1.1.1 with Valheim 1.0.32. The cart weight entry also needs ImpactfulSkills 0.30.0.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Nearby characters prevent path effects from updating

Fix group: `UsefulPaths.Effects`. Runs on clients and the server.

**What you see.** Nearby creatures or players can stop UsefulPaths' path effect from applying to or clearing from a player or an enabled tame.

**What UsefulPaths does.** `UsefulPaths.Managers.UsefulPaths+Character_CustomFixedUpdate_Patch` postfixes `Character.CustomFixedUpdate(float dt)` and keeps a single `private static float m_timer` shared by every `Character` instance in the scene. On each tick, every character with a non-null status effect manager (`GetSEMan() != null`) adds `dt` to `m_timer`. Whichever character pushes `m_timer` past `UsefulPathsPlugin.UpdateInterval` resets `m_timer = 0f` and runs the status-effect add and remove check for itself alone. Other characters on the same update cadence keep hitting `m_timer < UpdateInterval` and returning early. That early return affects players, and it also affects tames when `UsefulPathsPlugin.ApplyToCreatures` is on (the `Tames` setting, `Off` by default).

**What CrossModCompat changes.** CrossModCompat transpiles `Character_CustomFixedUpdate_Patch.Postfix` to replace the static `m_timer` accumulation and reset with a per-character timer stored in a `ConditionalWeakTable<Character, Clock>`. Each character then checks its own timer against `UsefulPathsPlugin.UpdateInterval`.

**A fix in UsefulPaths.** Replace the static `m_timer` field in `Character_CustomFixedUpdate_Patch` with a per-character timer, such as a `ConditionalWeakTable<Character, ...>`.

## Pulling a cart onto a path wipes out Hauling weight reduction

Fix group: `UsefulPaths.Cart`. Runs on clients and the server. Needs ImpactfulSkills 0.30.0.

**What you see.** Pulling a cart onto a path or another surface that UsefulPaths modifies (such as floors, mud, or snow) clamps the cart's weight back up to its empty base weight. That clamp wipes out any part of your ImpactfulSkills Hauling reduction that lowered the cart below its base weight.

**What the two mods do.** Both mods prefix `Vagon.SetMass(float mass)`. `ImpactfulSkills.patches.Hauling+VagonMassPatch.Prefix` scales `ref float mass` by `1f - Mathf.Clamp01(skillFactor * HaulingCartMassReduction)`. `UsefulPaths.Managers.UsefulPaths+Vagon_SetMass_Patch.Prefix` calls `AirJordan.ModifyVagonMass(__instance.m_baseMass, ref mass)`, which computes `mass = Mathf.Max(mass * vagonModifier, baseMass)`. When ImpactfulSkills runs first, UsefulPaths' `Mathf.Max(..., baseMass)` floor overrides any Hauling reduction that lowered `mass` below `__instance.m_baseMass`.

**What CrossModCompat changes.** CrossModCompat adds an empty ordering prefix on `Vagon.SetMass` with `after = [UsefulPaths]` and `before = [ImpactfulSkills]`. In `Start()`, it verifies that UsefulPaths' prefix runs before ImpactfulSkills'. UsefulPaths applies its surface modifier and base-weight floor first, and Hauling scales the result afterwards.

**A fix in UsefulPaths or ImpactfulSkills.** Declare explicit Harmony ordering with `[HarmonyBefore]` or `[HarmonyAfter]` so `Vagon_SetMass_Patch.Prefix` runs before `VagonMassPatch.Prefix`. UsefulPaths then applies its surface multiplier and `baseMass` floor before Hauling scales the result.
