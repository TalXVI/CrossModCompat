using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    internal static class BetterMapVehiclePatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("Map.VehicleUpdates");

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<object, float> Heading { get; init; }
            internal required FieldInfo HeadingField { get; init; }
        }

        private static readonly FieldInfo position = Guard.Field(
            typeof(Minimap.PinData),
            "m_pos",
            typeof(Vector3),
            isStatic: false
        );

        private static readonly MethodInfo positionHook = AccessTools.DeclaredMethod(
            typeof(BetterMapVehiclePatch),
            nameof(Position)
        );

        private static readonly MethodInfo headingHook = AccessTools.DeclaredMethod(
            typeof(BetterMapVehiclePatch),
            nameof(Heading)
        );

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (BetterMapAccess.Prepare(assembly, Group, true) is not { } api)
                return;

            Type tracked = api.Type("Vehicles.VehicleTracker+Tracked");
            FieldInfo headingField = Guard.Field(tracked, "Heading", typeof(float), isStatic: false);

            Group.State = new Members
            {
                Heading = AccessTools.FieldRefAccess<object, float>(headingField),
                HeadingField = headingField,
            };

            Group.Transpiler(api.Method("Vehicles.VehicleTracker", "Reconcile", typeof(void)), RedrawReconcile);
            Group.Transpiler(api.Method("Vehicles.VehicleTracker", "UpdatePositions", typeof(void)), RedrawPositions);
        }

        internal static void Verify()
        {
            Group.Confirm("redrawing BetterMap when vehicles move or turn.");
        }

        // Reconcile writes Heading twice, UpdatePositions writes it once
        private static IEnumerable<CodeInstruction> RedrawReconcile(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        ) => RedrawChanges(instructions, original, 2);

        private static IEnumerable<CodeInstruction> RedrawPositions(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        ) => RedrawChanges(instructions, original, 1);

        private static IEnumerable<CodeInstruction> RedrawChanges(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original,
            int headingWrites
        ) =>
            Group.Transpile(
                original,
                instructions,
                (List<CodeInstruction> code) => Rewrite(code, original, headingWrites)
            );

        private static string? Rewrite(List<CodeInstruction> code, MethodBase original, int headingWrites)
        {
            Members m = Group.State;
            int positions = code.Count(i => i.opcode == OpCodes.Stfld && Equals(i.operand, position));
            int headings = code.Count(i => i.opcode == OpCodes.Stfld && Equals(i.operand, m.HeadingField));
            if (positions != 1 || headings != headingWrites)
                return $"VehicleTracker.{original.Name} writes {positions} positions and {headings} headings";

            for (int i = 0; i < code.Count; i++)
                code[i] = Rewrite(code[i], m);

            return null;
        }

        private static CodeInstruction Rewrite(CodeInstruction i, Members m)
        {
            if (i.opcode != OpCodes.Stfld)
                return i;

            if (Equals(i.operand, position))
                return new CodeInstruction(i) { opcode = OpCodes.Call, operand = positionHook };

            if (Equals(i.operand, m.HeadingField))
                return new CodeInstruction(i) { opcode = OpCodes.Call, operand = headingHook };

            return i;
        }

        private static void Position(Minimap.PinData pin, Vector3 value)
        {
            bool changed = pin.m_pos != value;
            pin.m_pos = value;

            if (Group.Enabled && changed && Minimap.instance != null)
            {
                BetterMapAccess.Redraw(Minimap.instance);
            }
        }

        private static void Heading(object tracked, float value)
        {
            Members m = Group.State;
            ref float heading = ref m.Heading(tracked);
            bool changed = heading != value;
            heading = value;

            if (Group.Enabled && changed && Minimap.instance != null)
            {
                BetterMapAccess.Redraw(Minimap.instance);
            }
        }
    }
}
