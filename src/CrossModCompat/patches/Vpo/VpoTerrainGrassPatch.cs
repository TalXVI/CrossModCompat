using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    internal static class VpoTerrainGrassPatch
    {
        private const string Name = "VPO.TerrainGrass";
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(Name);

        internal sealed class Members
        {
            internal required MethodInfo Collision { get; init; }
            internal required MethodInfo CollisionPrefix { get; init; }
            internal required MethodInfo GameReady { get; init; }
            internal required MethodInfo ReadyPostfix { get; init; }
            internal required Dictionary<Heightmap, bool> Finished { get; init; }
        }

        internal static void Prepare(Assembly? vpo)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(vpo, "ValheimPerformanceOptimizations") || Group.OnServer())
                return;

            Guard.Build(vpo, ExpectedBuilds.Vpo);
            Guard.Build(typeof(Heightmap).Assembly, ExpectedBuilds.ValheimClient);

            Type patches = Guard.Type(
                vpo,
                "ValheimPerformanceOptimizations.Patches.HeightmapGeneration.ThreadedHeightmapCollisionBakePatch"
            );

            MethodInfo target = Guard.Method(patches, "IsHeightmapReady", typeof(bool), typeof(Vector3));
            MethodInfo collision = Guard.Method(typeof(Heightmap), "RebuildCollisionMesh", typeof(void));

            MethodInfo collisionPrefix = Guard.Method(
                patches,
                "RebuildCollisionMeshPatch",
                typeof(bool),
                typeof(Heightmap)
            );

            MethodInfo gameReady = Guard.Method(typeof(ClutterSystem), "IsHeightmapReady", typeof(bool));

            MethodInfo readyPostfix = Guard.Method(
                patches,
                "IsHeightmapReadyPatch",
                typeof(void),
                typeof(ClutterSystem),
                typeof(bool).MakeByRefType()
            );

            FieldInfo field = Guard.Field(
                patches,
                "HeightmapFinished",
                typeof(Dictionary<Heightmap, bool>),
                isStatic: true
            );

            if (!target.IsStatic)
                throw new NotSupportedException("VPO's terrain readiness signature changed.");

            Group.State = new Members
            {
                Collision = collision,
                CollisionPrefix = collisionPrefix,
                GameReady = gameReady,
                ReadyPostfix = readyPostfix,
                Finished = AccessTools.StaticFieldRefAccess<Dictionary<Heightmap, bool>>(field)(),
            };

            Group.Postfix(target, WaitForGrassTerrain);
        }

        internal static void Verify()
        {
            if (!Group.Pending)
                return;

            Members m = Group.State;
            if (Harmony.GetPatchInfo(m.Collision)?.Prefixes.Any(p => p.PatchMethod == m.CollisionPrefix) != true)
            {
                Group.Inactive("VPO threaded terrain collision is inactive");
                Group.Reset();
                return;
            }

            Group.Confirm(
                "grass waits for VPO terrain colliders throughout its range.",
                () =>
                {
                    Guard.Sole(m.Collision, m.CollisionPrefix, Mods.Vpo, HarmonyPatchType.Prefix);
                    Guard.Sole(m.GameReady, m.ReadyPostfix, Mods.Vpo, HarmonyPatchType.Postfix);
                }
            );
        }

        // VPO only checks the single tile the camera is standing on, so grass happily rebuilds against a stale
        // neighboring collider mid-bake. Wait for every heightmap in grass range instead.
        private static void WaitForGrassTerrain(Vector3 __0, ref bool __result)
        {
            if (!__result)
                return;

            Members m = Group.State;
            ClutterSystem clutter = ClutterSystem.instance;
            if (clutter == null)
                return;

            Player player = Player.m_localPlayer;
            Vector3 center = !GameCamera.InFreeFly() && player != null ? player.transform.position : __0;
            foreach (Heightmap map in Heightmap.GetAllHeightmaps())
            {
                if (
                    map.IsPointInside(center, clutter.m_distance)
                    && (!m.Finished.TryGetValue(map, out bool ready) || !ready)
                )
                {
                    __result = false;
                    return;
                }
            }
        }
    }
}
