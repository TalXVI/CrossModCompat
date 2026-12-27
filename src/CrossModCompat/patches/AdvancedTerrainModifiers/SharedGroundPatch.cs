using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // Every zone has one record of its ground, and the owner makes everybody's changes so none get lost.
    // ATM hands the zone to whoever swings instead, because the radius, sharpness and raise height you scrolled to
    // only exist on your PC. With two players digging, both end up saving their own version of the ground.
    // So leave the zone with its owner and send the scrolled values along.
    internal static class SharedGroundPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("Terrain.SharedGround");

        private const int Marker = 0x434D4347;
        private const int Size = sizeof(int) + 4 * sizeof(float);

        private static readonly MethodInfo isOwner = Guard.Method(typeof(ZNetView), "IsOwner", typeof(bool));

        private static readonly MethodInfo keepsOwner = AccessTools.DeclaredMethod(
            typeof(SharedGroundPatch),
            nameof(KeepsOwner)
        );

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<float> Radius { get; init; }
            internal required AccessTools.FieldRef<float> Raise { get; init; }
            internal required AccessTools.FieldRef<float> Smooth { get; init; }
            internal required AccessTools.FieldRef<float> Height { get; init; }

            internal Scrolled Values
            {
                get => new Scrolled(Radius(), Raise(), Smooth(), Height());
                set
                {
                    Radius() = value.Radius;
                    Raise() = value.Raise;
                    Smooth() = value.Smooth;
                    Height() = value.Height;
                }
            }
        }

        internal readonly struct Scrolled(float radius, float raise, float smooth, float height)
        {
            internal float Radius { get; } = radius;
            internal float Raise { get; } = raise;
            internal float Smooth { get; } = smooth;
            internal float Height { get; } = height;
        }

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

            Group.State = new Members
            {
                Radius = Value(radius, "lastTotalDelta"),
                Raise = Value(sharpness, "lastTotalRaiseDelta"),
                Smooth = Value(sharpness, "lastTotalSmoothDelta"),
                Height = Value(spinner, "<Value>k__BackingField"),
            };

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

        internal static void Verify() =>
            Group.Confirm("players using terrain tools next to each other no longer undo each other's work.");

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
            if (!Group.Active(out Members? m))
                return;

            Scrolled values = m.Values;
            pkg.Write(Marker);
            pkg.Write(values.Radius);
            pkg.Write(values.Raise);
            pkg.Write(values.Smooth);
            pkg.Write(values.Height);
        }

        private static void Begin(ZPackage pkg, out Scrolled? __state)
        {
            __state = null;

            if (!Group.Active(out Members? m))
                return;

            int start = pkg.GetPos();
            int end = pkg.Size() - Size;
            if (end < start)
                return;

            pkg.SetPos(end);

            if (pkg.ReadInt() == Marker)
            {
                __state = m.Values;
                m.Values = new Scrolled(pkg.ReadSingle(), pkg.ReadSingle(), pkg.ReadSingle(), pkg.ReadSingle());
            }

            pkg.SetPos(start);
        }

        private static void End(Scrolled? __state)
        {
            if (__state is { } own && Group.State is { } m)
                m.Values = own;
        }
    }
}
