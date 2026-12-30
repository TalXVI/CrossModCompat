# ValPerfMonitor

Covers ValPerfMonitor 1.0.4 and 1.6.1 with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Measuring generic hooks breaks ZDO text saving

Fix group: `ValPerfMonitor.GenericHooks`. Runs on clients and the server.

**What you see.** Whenever ValPerfMonitor measures your mods in any mode except Baseline, measuring ValheimPerformanceOptimizations breaks how the game saves text on anything new, such as a sign, a portal, or your own character. That measurement starts either a few seconds after you spawn when `Record on launch` is on, or when you start a recording yourself. If you leave a world and join again without restarting Valheim, your character keeps respawning over and over.

**What ValPerfMonitor does.** To time other mods' Harmony patches, `ValPerfMonitor.Instrumenter` walks `Harmony.GetAllPatchedMethods()`, checks `CanPatch(patchMethod)`, and attaches timing probes (`PatchProbe`) to each patch method in `Attach(SourceInfo)`. Before attaching a probe or rebuilding a target, `Instrumenter` checks `SafetyGuard.IsSkipped(method)`. `CanPatch` filters out open generic definitions (`ContainsGenericParameters` and `IsGenericMethodDefinition`), but it allows closed generic methods constructed with concrete type arguments, such as `ValheimPerformanceOptimizations.Patches.ZDOHelperInitAndSetPatch.InitAndSetPrefix<string>` and `InitAndSetPrefix<byte[]>`. On Mono, closed generic methods whose type arguments are all reference types share one compiled native implementation. Detouring one reference-type instantiation, such as `InitAndSetPrefix<byte[]>`, overwrites the shared entry point used by other reference-type instantiations, such as `InitAndSetPrefix<string>`. After that detour, saving a string on a new ZDO enters the wrong generic type context and throws `ArrayTypeMismatchException`.

**What CrossModCompat changes.** CrossModCompat postfixes `ValPerfMonitor.SafetyGuard.IsSkipped(MethodBase)` and sets `__result = true` whenever a method has generic type arguments and none of those arguments is a value type (`!argument.IsValueType`). The check covers generic arguments on the declaring type, on the method itself, or on both. The postfix stays active both while the group is pending and after the group is enabled, because ValPerfMonitor can start instrumenting in its own `Start` before CrossModCompat's verification runs. Value-type instantiations, such as `InitAndSetPrefix<int>` or `InitAndSetPrefix<Vector3>`, get separate compiled code on Mono. Along with non-generic hooks, those instantiations remain eligible for ValPerfMonitor's normal selection, subject to ValPerfMonitor's own exclusions and safety checks.

**A fix in ValPerfMonitor.** In `Instrumenter.CanPatch` or `SafetyGuard.IsSkipped`, reject closed generic methods whose generic arguments on the declaring type and the method are all reference types so ValPerfMonitor never detours Mono's shared generic code.
