using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // The owner of a zone makes everybody's changes to its ground, so none get lost. ATM hands the zone to whoever
    // swings, because the values you scrolled to only exist on your PC, and then two players digging both save their
    // own version of the ground. So leave the zone with its owner and send the scrolled values along.
    internal static class SharedGroundPatch
    {
        internal static readonly PatchGroup<AccessTools.FieldRef<float>[]> Group =
            new PatchGroup<AccessTools.FieldRef<float>[]>(
                "Terrain.SharedGround",
                applied: "players using terrain tools next to each other no longer undo each other's work."
            );

        private const int Marker = 0x434D4347;
        private const int Size = sizeof(int) + 4 * sizeof(float);

        private static readonly MethodInfo isOwner = Guard.Method(typeof(ZNetView), "IsOwner", typeof(bool));

        private static readonly MethodInfo keepsOwner = AccessTools.DeclaredMethod(
            typeof(SharedGroundPatch),
            nameof(KeepsOwner)
        );

        internal static void Prepare(Assembly? terrain)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(terrain, "TerrainTools"))
                return;

            Guard.Build(terrain, ExpectedBuilds.TerrainTools);
            Guard.Build(typeof(TerrainComp).Assembly, ExpectedBuilds.ValheimAllRoles);
            Type radius = Guard.Type(terrain, "TerrainTools.Core.RadiusModifier");
            Type sharpness = Guard.Type(terrain, "TerrainTools.Core.SharpnessModifier");
            Type spinner = Guard.Type(terrain, "TerrainTools.Core.GroundLevelSpinner");

            // They get sent in this order. DO NOT change
            Group.State =
            [
                Value(radius, "lastTotalDelta"),
                Value(sharpness, "lastTotalRaiseDelta"),
                Value(sharpness, "lastTotalSmoothDelta"),
                Value(spinner, "<Value>k__BackingField"),
            ];

            MethodInfo takeover = Guard.Method(
                Guard.Type(terrain, "TerrainTools.Core.PreciseTerrainModifier"),
                "ApplyOperationPrefix",
                typeof(void),
                typeof(TerrainComp),
                typeof(TerrainOp)
            );

            MethodInfo write = Guard.Method(
                typeof(TerrainOp.Settings),
                "Serialize",
                typeof(void),
                typeof(ZPackage),
                typeof(GameObject)
            );

            MethodInfo change = Guard.Method(
                typeof(TerrainComp),
                "RPC_ApplyOperation",
                typeof(void),
                typeof(long),
                typeof(ZPackage)
            );

            Group.Transpiler(takeover, RewriteTakeover);
            Group.Postfix(write, Write, Priority.Last);
            Group.Prefix(change, Begin);
            Group.Finalizer(change, End);
        }

        private static AccessTools.FieldRef<float> Value(Type type, string name) =>
            AccessTools.StaticFieldRefAccess<float>(Guard.Field(type, name, typeof(float), isStatic: true));

        private static IEnumerable<CodeInstruction> RewriteTakeover(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "ATM's zone takeover changed",
                code =>
                {
                    int site = Unique(code, i => code[i].Calls(isOwner));
                    if (site < 0)
                        return false;

                    code[site].opcode = OpCodes.Call;
                    code[site].operand = keepsOwner;
                    return true;
                }
            );

        // Somebody has to own the zone or the change goes nowhere
        private static bool KeepsOwner(ZNetView view) => Group.Enabled ? view.HasOwner() : view.IsOwner();

        // Goes at the very end, HearthBelow also adds to this package
        private static void Write(ZPackage pkg)
        {
            if (!Group.Active(out AccessTools.FieldRef<float>[]? scrolled))
                return;

            pkg.Write(Marker);

            foreach (AccessTools.FieldRef<float> value in scrolled)
                pkg.Write(value());
        }

        private static void Begin(ZPackage pkg, out float[]? __state)
        {
            __state = null;

            if (!Group.Active(out AccessTools.FieldRef<float>[]? scrolled))
                return;

            int start = pkg.GetPos();
            int end = pkg.Size() - Size;
            if (end < start)
                return;

            pkg.SetPos(end);

            if (pkg.ReadInt() == Marker)
            {
                __state = Array.ConvertAll(scrolled, value => value());

                foreach (AccessTools.FieldRef<float> value in scrolled)
                    value() = pkg.ReadSingle();
            }

            pkg.SetPos(start);
        }

        private static void End(float[]? __state)
        {
            if (__state == null)
                return;

            AccessTools.FieldRef<float>[] scrolled = Group.State;
            for (int i = 0; i < scrolled.Length; i++)
                scrolled[i]() = __state[i];
        }
    }
}
