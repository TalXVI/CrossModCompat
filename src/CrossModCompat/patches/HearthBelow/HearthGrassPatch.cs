using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // Once somebody has dug a cave in a zone, HearthBelow builds that zone's ground itself, a few ms per frame.
    // The game only waits for its own ground before it puts the grass back, so after a big change
    // the grass lands on the old ground and ends up buried or floating.
    internal static class HearthGrassPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "Grass.HearthBelow",
            applied: "grass waits for HearthBelow's ground to finish updating."
        );

        internal sealed class Members
        {
            internal required Func<Heightmap, object?> Zone { get; init; }
            internal required Func<object, int> Waiting { get; init; }
            internal required AccessTools.FieldRef<object, HashSet<Vector3Int>> Baking { get; init; }
            internal required Func<object, bool> ShowsGamesGround { get; init; }
        }

        internal static void Prepare(Assembly? hearth)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(hearth, "HearthBelow") || Group.OnServer())
                return;

            Guard.Build(hearth, ExpectedBuilds.HearthBelow);
            Guard.Build(typeof(ClutterSystem).Assembly, ExpectedBuilds.ValheimClient);
            Type zone = Guard.Type(hearth, "HearthBelow.VoxelMagic.VoxelZone");
            Type world = Guard.Type(hearth, "HearthBelow.VoxelMagic.VoxelWorld");

            Group.State = new Members
            {
                Zone = ModAccess.Call<Func<Heightmap, object?>>(
                    Guard.Method(world, "GetZone", zone, typeof(Heightmap))
                ),
                Waiting = ModAccess.Call<Func<object, int>>(Guard.Getter(zone, "DirtyChunkCount", typeof(int))),
                Baking = AccessTools.FieldRefAccess<object, HashSet<Vector3Int>>(
                    Guard.Field(zone, "_baking", typeof(HashSet<Vector3Int>), isStatic: false)
                ),
                ShowsGamesGround = ModAccess.Call<Func<object, bool>>(
                    Guard.Getter(zone, "IsSwapPending", typeof(bool))
                ),
            };

            Group.Postfix(Guard.Method(typeof(ClutterSystem), "IsHeightmapReady", typeof(bool)), WaitForGround);
        }

        private static void WaitForGround(ClutterSystem __instance, ref bool __result)
        {
            if (!__result || !Group.Active(out Members? m))
                return;

            Player player = Player.m_localPlayer;

            Vector3 center =
                !GameCamera.InFreeFly() && player != null
                    ? player.transform.position
                    : Utils.GetMainCamera().transform.position;

            foreach (Heightmap map in Heightmap.GetAllHeightmaps())
            {
                if (!map.IsPointInside(center, __instance.m_distance) || m.Zone(map) is not { } zone)
                    continue;

                // A new cave keeps showing the game's ground until all of it is built
                if (!m.ShowsGamesGround(zone) && (m.Waiting(zone) > 0 || m.Baking(zone).Count > 0))
                {
                    __result = false;
                    return;
                }
            }
        }
    }
}
