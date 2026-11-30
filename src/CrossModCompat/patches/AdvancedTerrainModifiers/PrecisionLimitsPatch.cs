using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // Points ATM's precision raise at Heightmap Unlimited's limits. Lives apart from PrecisionTerrainPatch so
    // a renamed HearthBelow member over there can't take this down with it
    internal static class PrecisionLimitsPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("Terrain.PrecisionLimits");

        internal sealed class CoreMembers
        {
            internal required Type Operations { get; init; }
            internal required MethodInfo Min { get; init; }
            internal required MethodInfo Max { get; init; }
            internal required MethodInfo Raise { get; init; }
        }

        internal sealed class Members
        {
            internal required MethodInfo Min { get; init; }
            internal required MethodInfo Max { get; init; }
            internal required MethodInfo UnlimitedMin { get; init; }
            internal required MethodInfo UnlimitedMax { get; init; }
        }

        private static void CheckGame() => Guard.Build(typeof(TerrainComp).Assembly, ExpectedBuilds.ValheimAllRoles);

        internal static CoreMembers Terrain(Assembly assembly)
        {
            Guard.Build(assembly, ExpectedBuilds.TerrainTools);
            CheckGame();
            Type operations = Guard.Type(assembly, "TerrainTools.Core.TerrainOperations");
            Type api = Guard.Type(assembly, "AdvancedHeightMap.API.AdvancedHeightMapAPI");
            MethodInfo min = Guard.Method(api, "GetMinHeightChange", typeof(float));
            MethodInfo max = Guard.Method(api, "GetMaxHeightChange", typeof(float));

            MethodInfo raise = Guard.Method(
                operations,
                "PreciseRaiseTerrain",
                typeof(void),
                typeof(TerrainComp),
                typeof(Vector3),
                typeof(float)
            );

            return new CoreMembers
            {
                Operations = operations,
                Min = min,
                Max = max,
                Raise = raise,
            };
        }

        internal static void Prepare(Assembly? terrain, Assembly? unlimited, Assembly? advancedHeightMap)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(terrain, "TerrainTools") || Group.Absent(unlimited, "HeightmapUnlimited"))
                return;

            if (advancedHeightMap != null)
            {
                Group.Inactive("AdvancedHeightMap sets the limits");
                return;
            }

            CoreMembers core = Terrain(terrain);
            Guard.Build(unlimited, ExpectedBuilds.HeightmapUnlimited);
            Type main = Guard.Type(unlimited, "Digitalroot.HeightmapUnlimitedJvL.Main");

            Group.State = new Members
            {
                Min = core.Min,
                Max = core.Max,
                UnlimitedMin = Guard.Method(main, "Min", typeof(float)),
                UnlimitedMax = Guard.Method(main, "Max", typeof(float)),
            };

            Group.Transpiler(core.Raise, RewriteLimits);
        }

        internal static void Verify()
        {
            Group.Confirm("precision raising uses Heightmap Unlimited JvL limits.");
        }

        private static IEnumerable<CodeInstruction> RewriteLimits(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "precision limits changed",
                code =>
                {
                    Members l = Group.State;
                    int site = Unique(code, i => code[i].Calls(l.Min));
                    if (
                        site < 0
                        || !Sequence(code, site, Calls(l.Min), Calls(l.Max))
                        || code.Count(i => i.Calls(l.Max)) != 1
                    )
                    {
                        return false;
                    }

                    code[site].operand = l.UnlimitedMin;
                    code[site + 1].operand = l.UnlimitedMax;
                    return true;
                }
            );
    }
}
