using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Unity.Jobs;

namespace CrossModCompat
{
    // VPO hands changed ground to another thread, and the game can change the same ground again later in that frame.
    // Then the thread reads heights that are being overwritten, and Unity keeps the half-baked collider because it
    // thinks it's up to date. You sink into the ground until somebody touches it again. Zone edges get it the most.
    internal static class VpoTerrainBakePatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("VPO.TerrainBaking");

        internal sealed class Members
        {
            internal required MethodInfo Collision { get; init; }
            internal required MethodInfo CollisionPrefix { get; init; }
            internal required AccessTools.FieldRef<object?> Baker { get; init; }
            internal required AccessTools.FieldRef<object, IList> Baking { get; init; }
            internal required AccessTools.FieldRef<object, Heightmap> Ground { get; init; }
            internal required AccessTools.FieldRef<object, JobHandle> Job { get; init; }
        }

        internal static void Prepare(Assembly? vpo)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(vpo, "ValheimPerformanceOptimizations"))
                return;

            Guard.Build(vpo, ExpectedBuilds.Vpo);
            Guard.Build(typeof(Heightmap).Assembly, ExpectedBuilds.ValheimAllRoles);

            const string Patches = "ValheimPerformanceOptimizations.Patches.HeightmapGeneration.";
            Type baker = Guard.Type(vpo, Patches + "VPOTerrainCollisionBaker");
            Type bake = Guard.Type(vpo, Patches + "VPOTerrainCollisionBaker+BakeData");

            MethodInfo rebuild = Guard.Method(
                Guard.Type(vpo, Patches + "ThreadedHeightmapCollisionBakePatch"),
                "RebuildCollisionMeshPatch",
                typeof(bool),
                typeof(Heightmap)
            );

            Group.State = new Members
            {
                Collision = Guard.Method(typeof(Heightmap), "RebuildCollisionMesh", typeof(void)),
                CollisionPrefix = rebuild,
                Baker = AccessTools.StaticFieldRefAccess<object?>(
                    Guard.Field(baker, "_instance", baker, isStatic: true)
                ),
                Baking = AccessTools.FieldRefAccess<object, IList>(
                    Guard.Field(baker, "pendingHeightmaps", typeof(List<>).MakeGenericType(bake), isStatic: false)
                ),
                Ground = AccessTools.FieldRefAccess<object, Heightmap>(
                    Guard.Field(bake, "Heightmap", typeof(Heightmap), isStatic: false)
                ),
                Job = AccessTools.FieldRefAccess<object, JobHandle>(
                    Guard.Field(baker, "pendingBake", typeof(JobHandle), isStatic: false)
                ),
            };

            Group.Prefix(rebuild, FinishFirst, Priority.First);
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

            Group.Confirm("ground that changes twice in one frame doesn't keep its old collider.");
        }

        private static void FinishFirst(Heightmap __0)
        {
            if (!Group.Active(out Members? m) || m.Baker() is not { } baker)
                return;

            // A foreach would make garbage on every change
            IList baking = m.Baking(baker);
            for (int i = 0; i < baking.Count; i++)
            {
                if (!ReferenceEquals(m.Ground(baking[i]), __0))
                    continue;

                m.Job(baker).Complete();
                return;
            }
        }
    }
}
