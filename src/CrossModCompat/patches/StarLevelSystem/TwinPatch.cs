using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // The game never puts wild creatures inside a base. StarLevelSystem's extra ones land up to 12 m from the
    // original, and it doesn't look where that is, so they pop up next to your workbench.
    internal static class TwinPatch
    {
        internal static readonly PatchGroup<Func<Vector3, bool>> Group = new PatchGroup<Func<Vector3, bool>>(
            "StarLevelSystem.Twins",
            applied: "extra creatures stay out of your base."
        );

        private static readonly MethodInfo refuses = AccessTools.DeclaredMethod(typeof(TwinPatch), nameof(Refuses));
        private static MethodInfo? isArea;

        internal static void Prepare(Assembly? stars, Assembly? vcp)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(stars, "StarLevelSystem"))
                return;

            Guard.Build(stars, ExpectedBuilds.StarLevelSystem);
            Guard.Build(typeof(EffectArea).Assembly, ExpectedBuilds.ValheimAllRoles);

            Group.State = vcp == null ? _ => false : ReadBases(vcp);

            isArea = Guard.Method(
                Guard.Type(stars, "StarLevelSystem.modules.Exclusion.WorldProtection"),
                "IsArea",
                typeof(bool),
                typeof(Vector3),
                Guard.Type(stars, "StarLevelSystem.modules.Exclusion.Protect")
            );

            Group.Transpiler(
                Guard.Method(
                    Guard.Type(stars, "StarLevelSystem.modules.Spawnrate"),
                    "CheckSetApplySpawnrate",
                    typeof(bool),
                    typeof(Character),
                    Guard.Type(stars, "StarLevelSystem.common.DataObjects+CharacterCacheEntry")
                ),
                Rewrite
            );
        }

        // ValheimCommunityPatch also knows the bases that aren't loaded yet
        private static Func<Vector3, bool> ReadBases(Assembly vcp)
        {
            Guard.Build(vcp, ExpectedBuilds.Vcp);
            Type bases = Guard.Type(vcp, "ValheimCommunityPatch.Patches.Correctness.SpawnInsideBasePatch");
            Type setting = Guard.Type(vcp, "ValheimCommunityPatch.FixToggle");

            Func<Vector3, bool> isBase = AccessTools.MethodDelegate<Func<Vector3, bool>>(
                Guard.Method(bases, "IsUnderUnloadedBase", typeof(bool), typeof(Vector3))
            );

            AccessTools.FieldRef<object?> enabled = AccessTools.StaticFieldRefAccess<object?>(
                Guard.Field(bases, "Enabled", setting, isStatic: true)
            );

            Func<object?, bool> isOn = ModAccess.Call<Func<object?, bool>>(
                Guard.Getter(setting, "Value", typeof(bool))
            );

            return place => enabled() is { } value && isOn(value) && isBase(place);
        }

        private static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "StarLevelSystem's extra creatures changed",
                code =>
                {
                    int ask = Unique(
                        code,
                        i =>
                            Sequence(
                                code,
                                i,
                                step => step.IsLdloc(),
                                Is(OpCodes.Ldc_I4_1), // Protect.Spawns
                                step => step.Calls(isArea)
                            )
                    );

                    if (ask < 0)
                        return false;

                    CodeInstruction place = code[ask];
                    code.InsertRange(
                        code.FindIndex(ask, step => step.Calls(isArea)) + 1,
                        [
                            new CodeInstruction(place.opcode, place.operand),
                            new CodeInstruction(OpCodes.Ldarg_0),
                            new CodeInstruction(OpCodes.Call, refuses),
                        ]
                    );

                    return true;
                }
            );

        // Tames get twins too, and they can have them at home. Same for creatures that spawned in the base themselves.
        private static bool Refuses(bool isProtected, Vector3 place, Character original) =>
            isProtected
            || (Group.Enabled && !original.IsTamed() && InBase(place) && !InBase(original.transform.position));

        private static bool InBase(Vector3 place) =>
            EffectArea.IsPointInsideArea(place, EffectArea.Type.PlayerBase) != null || Group.State(place);
    }
}
