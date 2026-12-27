using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // ValheimCommunityPatch makes the ground of two zones meet by having each zone rebuild the other one. It stops after
    // three times in a row that a zone it asked comes back with different ground, because some mods never give the same
    // ground twice. But that's also what you get when you dig along the edge of a zone, and then the step stays.
    // It can also ask a zone that it forgot about a moment ago, and that ends in an error with the ground half done.
    internal static class TerrainSeamPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("VCP.TerrainSeams");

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

            Group.Prefix(
                Guard.Method(
                    seams,
                    "Reconcile",
                    typeof(void),
                    typeof(Heightmap),
                    border,
                    typeof(Heightmap[]),
                    border.MakeArrayType(),
                    typeof(List<Heightmap>)
                ),
                LeaveOutForgotten
            );

            // Your own change, and somebody else's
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

        internal static void Verify() => Group.Confirm("the ground meets at the edge of a zone while you dig there.");

        // Only ValheimCommunityPatch can name what it keeps for a zone
        private static Func<int, object?> Find<T>(FieldInfo field)
            where T : class
        {
            AccessTools.FieldRef<Dictionary<int, T>> zones = AccessTools.StaticFieldRefAccess<Dictionary<int, T>>(
                field
            );

            return id => zones().TryGetValue(id, out T zone) ? zone : null;
        }

        // Rebuilding one neighbour right before this can make it forget that one
        private static void LeaveOutForgotten(Heightmap?[] __2)
        {
            if (!Group.Active(out Members? m))
                return;

            for (int i = 0; i < __2.Length; i++)
            {
                Heightmap? neighbour = __2[i];
                if (neighbour != null && m.Zone(neighbour.GetInstanceID()) == null)
                    __2[i] = null;
            }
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
