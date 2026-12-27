using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    internal static class GridCostPatch
    {
        internal sealed class Grid
        {
            internal required AccessTools.FieldRef<int> Version { get; init; }
            internal required AccessTools.FieldRef<IList> Cells { get; init; }
            internal required object LackResources { get; init; }
        }

        internal static readonly PatchGroup<Grid> Group = new PatchGroup<Grid>("PlantEasily.GridCost");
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
            Type status = Guard.Type(assembly, "Advize_PlantEasily.Status");
            Type cells = typeof(List<>).MakeGenericType(status);

            Group.State = new Grid
            {
                Version = AccessTools.StaticFieldRefAccess<int>(
                    Guard.Field(grid, "_gridVersion", typeof(int), isStatic: true)
                ),
                Cells = AccessTools.StaticFieldRefAccess<IList>(
                    Guard.Field(grid, "GhostPlacementStatus", cells, isStatic: true)
                ),
                LackResources = Enum.Parse(status, "LackResources"),
            };

            Group.Prefix(update, Begin);
            Group.Finalizer(update, End);
            // UpdatePieceCost is tiny and Mono can inline it, so scale the rest of m_resources in UpdateGhost instead
            Group.Prefix(ghost, Scale);
            Group.Postfix(Guard.Method(grid, "InitializeGhosts", typeof(void), typeof(GameObject)), CheckAgain);
        }

        internal static void Verify()
        {
            Group.Confirm("the planting grid checks every ingredient, and again whenever your inventory changes.");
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

        // PlantEasily sets up the grid again whenever your inventory changes. That marks every cell as healthy, but it
        // only checks a cell after the grid has moved, so picking up a branch let you plant the whole grid with 2 seeds.
        private static void CheckAgain()
        {
            if (!Group.Active(out Grid? grid))
                return;

            grid.Version()++;
            IList cells = grid.Cells();

            // It checks a few cells per frame, don't plant the others until it gets to them. It checks cell 0 every frame.
            for (int i = 1; i < cells.Count; i++)
                cells[i] = grid.LackResources;
        }
    }
}
