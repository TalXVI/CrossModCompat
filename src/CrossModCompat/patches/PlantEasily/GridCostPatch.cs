using System;
using System.Linq;
using System.Reflection;

namespace CrossModCompat
{
    internal static class GridCostPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup("PlantEasily.GridCost");
        private static Piece.Requirement[]? resources;
        private static int[] amounts = [];
        private static bool updating;

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(assembly, "PlantEasily"))
                return;

            if (Group.OnServer())
                return;

            Guard.Build(assembly, ExpectedBuilds.PlantEasily);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);
            Type grid = Guard.Type(assembly, "Advize_PlantEasily.GhostGrid");
            MethodInfo update = Guard.Method(grid, "Update", typeof(void), typeof(Player));

            MethodInfo ghost = Guard.Method(
                grid,
                "UpdateGhost",
                typeof(void),
                typeof(Player),
                typeof(Piece),
                typeof(int),
                typeof(int),
                typeof(int)
            );

            Guard.Method(grid, "UpdatePieceCost", typeof(void), typeof(Piece), typeof(int), typeof(int));
            Group.Prefix(update, Begin);
            Group.Finalizer(update, End);
            // UpdatePieceCost is tiny and Mono can inline it, so scale the rest of m_resources in UpdateGhost instead
            Group.Prefix(ghost, Scale);
        }

        internal static void Verify()
        {
            Group.Confirm("grid placement checks every ingredient of a multi-ingredient recipe.");
        }

        private static void Begin()
        {
            resources = null;
            updating = true;
        }

        private static void Scale(Piece __1, int __4)
        {
            if (!updating)
                return;

            Piece.Requirement[]? current = __1 != null ? __1.m_resources : null;

            if (resources == null)
            {
                // Cell 0 runs before any scaling, grab the base recipe amounts here
                if (__4 != 0 || current == null || current.Length < 2 || Array.Exists(current, r => r == null))
                {
                    updating = false;
                    return;
                }

                resources = current;
                amounts = current.Select(r => r.m_amount).ToArray();
                return;
            }

            if (current != resources)
                return;

            // PlantEasily already scales index 0, we just handle the rest
            for (int i = 1; i < resources.Length; i++)
                resources[i].m_amount = amounts[i] * (__4 + 1);
        }

        // Always put recipe amounts back even if UpdateGhost throws halfway through
        private static void End()
        {
            if (resources != null)
            {
                for (int i = 0; i < resources.Length; i++)
                    resources[i].m_amount = amounts[i];
            }

            resources = null;
            updating = false;
        }
    }
}
