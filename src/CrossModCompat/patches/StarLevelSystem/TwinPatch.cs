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
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("StarLevelSystem.Twins");

        private static readonly MethodInfo refuses = AccessTools.DeclaredMethod(typeof(TwinPatch), nameof(Refuses));
        private static MethodInfo? isProtected;

        internal sealed class Members
        {
            // ValheimCommunityPatch also knows the bases that aren't loaded yet
            internal Func<Vector3, bool>? IsUnloadedBase { get; init; }
            internal AccessTools.FieldRef<object?>? Setting { get; init; }
            internal Func<object?, bool>? IsOn { get; init; }
        }

        internal static void Prepare(Assembly? stars, Assembly? vcp)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(stars, "StarLevelSystem"))
                return;

            Guard.Build(stars, ExpectedBuilds.StarLevelSystem);
            Guard.Build(typeof(EffectArea).Assembly, ExpectedBuilds.ValheimAllRoles);

            Group.State = vcp == null ? new Members() : ReadBases(vcp);

            isProtected = Guard.Method(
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

        private static Members ReadBases(Assembly vcp)
        {
            Guard.Build(vcp, ExpectedBuilds.Vcp);
            Type bases = Guard.Type(vcp, "ValheimCommunityPatch.Patches.Correctness.SpawnInsideBasePatch");
            Type setting = Guard.Type(vcp, "ValheimCommunityPatch.FixToggle");

            return new Members
            {
                IsUnloadedBase = AccessTools.MethodDelegate<Func<Vector3, bool>>(
                    Guard.Method(bases, "IsUnderUnloadedBase", typeof(bool), typeof(Vector3))
                ),
                Setting = AccessTools.StaticFieldRefAccess<object?>(
                    Guard.Field(bases, "Enabled", setting, isStatic: true)
                ),
                IsOn = ModAccess.Call<Func<object?, bool>>(Guard.Getter(setting, "Value", typeof(bool))),
            };
        }

        internal static void Verify() => Group.Confirm("extra creatures stay out of your base.");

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
                        i => Sequence(code, i, step => step.IsLdloc(), IsReason, step => step.Calls(isProtected))
                    );

                    if (ask < 0)
                        return false;

                    CodeInstruction place = code[ask];
                    code.InsertRange(
                        code.FindIndex(ask, step => step.Calls(isProtected)) + 1,
                        [
                            new CodeInstruction(place.opcode, place.operand),
                            new CodeInstruction(OpCodes.Ldarg_0),
                            new CodeInstruction(OpCodes.Call, refuses),
                        ]
                    );

                    return true;
                }
            );

        // Protect.Spawns
        private static bool IsReason(CodeInstruction step) => step.opcode == OpCodes.Ldc_I4_1;

        // Tames get twins too, and they can have them at home. Same for creatures that spawned in the base themselves.
        private static bool Refuses(bool isProtected, Vector3 place, Character original) =>
            isProtected
            || (Group.Enabled && !original.IsTamed() && InBase(place) && !InBase(original.transform.position));

        private static bool InBase(Vector3 place) =>
            EffectArea.IsPointInsideArea(place, EffectArea.Type.PlayerBase) != null || InUnloadedBase(place);

        private static bool InUnloadedBase(Vector3 place) =>
            Group.State is { IsUnloadedBase: { } isBase, Setting: { } setting, IsOn: { } isOn }
            && setting() is { } value
            && isOn(value)
            && isBase(place);
    }
}
