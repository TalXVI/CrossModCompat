using System;
using System.Reflection;

namespace CrossModCompat
{
    internal static class GpuGrassTerrainPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup("Grass.ColliderGround");

        internal static void Prepare(Assembly? hearth, Assembly? steadyFrame, Assembly? farLands)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(hearth, "HearthBelow"))
                return;

            if (steadyFrame == null && farLands == null)
            {
                Group.Inactive("optional mod absent");
                return;
            }

            if (Group.OnServer())
                return;

            Guard.Build(typeof(ClutterSystem).Assembly, ExpectedBuilds.ValheimClient);
            Guard.Build(hearth, ExpectedBuilds.HearthBelow);
            Guard.Method(Guard.Type(hearth, "HearthBelow.VoxelMagic.VoxelZone"), "Swap", typeof(void));
            Add(steadyFrame, ExpectedBuilds.SteadyFrame);
            Add(farLands, ExpectedBuilds.FarLands);
        }

        private static void Add(Assembly? assembly, string build)
        {
            if (assembly == null)
                return;

            Guard.Build(assembly, build);

            MethodInfo target = Guard.Method(
                Guard.Type(assembly, "ValheimMods.Shared.GpuGrass"),
                "ForeignBuild",
                typeof(bool),
                typeof(ClutterSystem)
            );

            if (!target.IsStatic)
                throw new NotSupportedException("GPU grass provider methods must be static.");

            Group.Prefix(target, ColliderGround);
        }

        internal static void Verify()
        {
            Group.Confirm("GPU grass follows HearthBelow ground height.");
        }

        // HearthBelow modifies the collider without touching the worker's heightmap copy, so force grass builds
        // through the collider path (both SteadyFrame and FarLands already honor this gate)
        private static bool ColliderGround(ref bool __result)
        {
            __result = true;
            return false;
        }
    }
}
