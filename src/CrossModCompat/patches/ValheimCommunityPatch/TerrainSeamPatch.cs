using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // VCP has neighboring zones rebuild each other until their edges match. A zone that comes back different three
    // times in a row stops asking, because some mods never return the same ground twice. Digging along the edge looks
    // just like that, so the step stays.
    internal static class TerrainSeamPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "VCP.TerrainSeams",
            applied: "digging along the line between two zones no longer leaves a step in the ground."
        );

        internal sealed class Members
        {
            internal required Func<int, object?> Zone { get; init; }
            internal required AccessTools.FieldRef<object, bool> Asked { get; init; }
            internal required AccessTools.FieldRef<TerrainComp, Heightmap> Ground { get; init; }
        }

        internal static void Prepare(Assembly? vcp)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(vcp, "ValheimCommunityPatch"))
                return;

            Guard.Build(vcp, ExpectedBuilds.Vcp);
            Guard.Build(typeof(TerrainComp).Assembly, ExpectedBuilds.ValheimAllRoles);
            Type seams = Guard.Type(vcp, "ValheimCommunityPatch.Patches.Terrain.HeightSeamReconcilePatch");
            Type border = Guard.Type(vcp, "ValheimCommunityPatch.Patches.Terrain.HeightSeamReconcilePatch+Border");

            Group.State = new Members
            {
                Zone = AccessTools.MethodDelegate<Func<FieldInfo, Func<int, object?>>>(
                    AccessTools.DeclaredMethod(typeof(TerrainSeamPatch), nameof(Find)).MakeGenericMethod(border)
                )(
                    Guard.Field(
                        seams,
                        "Borders",
                        typeof(Dictionary<,>).MakeGenericType(typeof(int), border),
                        isStatic: true
                    )
                ),
                Asked = AccessTools.FieldRefAccess<object, bool>(
                    Guard.Field(border, "Asked", typeof(bool), isStatic: false)
                ),
                Ground = AccessTools.FieldRefAccess<TerrainComp, Heightmap>(
                    Guard.Field(typeof(TerrainComp), "m_hmap", typeof(Heightmap), isStatic: false)
                ),
            };

            // InternalDoOperation runs on the zone owner, everyone else gets the edit through Load
            Group.Postfix(
                Guard.Method(
                    typeof(TerrainComp),
                    "InternalDoOperation",
                    typeof(void),
                    typeof(Vector3),
                    typeof(Vector3),
                    typeof(TerrainOp.Settings)
                ),
                Changed
            );
            Group.Postfix(Guard.Method(typeof(TerrainComp), "Load", typeof(bool)), Loaded);
        }

        // Border is VCP's own type, so this has to be generic
        private static Func<int, object?> Find<T>(FieldInfo field)
            where T : class
        {
            AccessTools.FieldRef<Dictionary<int, T>> zones = AccessTools.StaticFieldRefAccess<Dictionary<int, T>>(
                field
            );

            return id => zones().TryGetValue(id, out T zone) ? zone : null;
        }

        private static void Loaded(TerrainComp __instance, bool __result)
        {
            if (__result)
                Changed(__instance);
        }

        private static void Changed(TerrainComp __instance)
        {
            if (!Group.Active(out Members? m))
                return;

            Heightmap ground = m.Ground(__instance);
            if (ground && m.Zone(ground.GetInstanceID()) is { } zone)
                m.Asked(zone) = false;
        }
    }
}
