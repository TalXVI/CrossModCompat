using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace CrossModCompat
{
    // The Love Potion promises trolls with at least one star. ValheimCommunityPatch raises their lowest level for that,
    // and StarLevelSystem sets it straight back to 1 because it rolls every level itself.
    internal static class LovePotionPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup("StarLevelSystem.LovePotion", clearState: Clear);

        private static readonly Dictionary<SpawnSystem.SpawnData, int> promised = [];
        private static int lowest;

        internal static void Prepare(Assembly? stars, Assembly? vcp)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(stars, "StarLevelSystem") || Group.Absent(vcp, "ValheimCommunityPatch"))
                return;

            Guard.Build(stars, ExpectedBuilds.StarLevelSystem);
            Guard.Build(vcp, ExpectedBuilds.Vcp);
            Guard.Build(typeof(SpawnSystem).Assembly, ExpectedBuilds.ValheimAllRoles);

            Type potion = Guard.Type(vcp, "ValheimCommunityPatch.Patches.Correctness.LovePotionSpawnPatch");
            MethodInfo raise = Guard.Method(potion, "Raise", typeof(void), typeof(SpawnSystem.SpawnData));
            Group.Prefix(raise, Before);
            Group.Postfix(raise, After);
            Group.Prefix(Guard.Method(potion, "Restore", typeof(void)), Clear);

            MethodInfo spawn = Guard.Method(
                typeof(SpawnSystem),
                "Spawn",
                typeof(void),
                typeof(SpawnSystem.SpawnData),
                typeof(Vector3),
                typeof(bool)
            );

            Group.Prefix(spawn, Begin);
            Group.Postfix(spawn, End);

            Type levels = Guard.Type(stars, "StarLevelSystem.modules.LevelSystem.LevelSelection");
            Group.Postfix(
                Guard.Method(
                    levels,
                    "DetermineLevel",
                    typeof(int),
                    typeof(Character),
                    typeof(ZDO),
                    Guard.Type(stars, "StarLevelSystem.common.DataObjects+CreatureSpecificSetting"),
                    Guard.Type(stars, "StarLevelSystem.common.DataObjects+BiomeSpecificSetting"),
                    typeof(Heightmap.Biome),
                    typeof(int),
                    typeof(bool)
                ),
                Raise
            );

            // The game's own roll, for creatures StarLevelSystem was told to keep its hands off
            Group.Prefix(
                Guard.Method(levels, "SetCharacterLevelControl", typeof(void), typeof(Character), typeof(int)),
                RaiseRoll
            );
        }

        internal static void Verify() => Group.Confirm("trolls that come for the Love Potion have at least one star.");

        private static void Clear()
        {
            promised.Clear();
            lowest = 0;
        }

        private static void Before(SpawnSystem.SpawnData? __0, out int __state) => __state = __0?.m_minLevel ?? 0;

        private static void After(SpawnSystem.SpawnData? __0, int __state)
        {
            if (Group.Enabled && __0 != null && __0.m_minLevel > __state)
                promised[__0] = __0.m_minLevel;
        }

        private static void Begin(SpawnSystem.SpawnData __0) =>
            lowest = Group.Enabled && promised.TryGetValue(__0, out int level) ? level : 0;

        private static void End() => lowest = 0;

        // 0 means another PC rolls this one
        private static void Raise(ref int __result)
        {
            if (Group.Enabled && __result > 0 && __result < lowest)
                __result = lowest;
        }

        private static void RaiseRoll(ref int __1)
        {
            if (Group.Enabled && __1 < lowest)
                __1 = lowest;
        }
    }
}
