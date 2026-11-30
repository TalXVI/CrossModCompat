using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    internal static class DropRangePatch
    {
        internal static readonly PatchGroup SeaAnimals = new PatchGroup("Drops.SeaAnimals", "parser unchanged");
        internal static readonly PatchGroup AirAnimals = new PatchGroup("Drops.AirAnimals", "parser unchanged");

        private static readonly MethodInfo parse =
            typeof(int).GetMethod("TryParse", [typeof(string), typeof(int).MakeByRefType()])
            ?? throw new MissingMethodException("int", "TryParse");

        internal static void PrepareSeaAnimals(Assembly? assembly) =>
            Prepare(SeaAnimals, assembly, "SeaAnimals", ExpectedBuilds.SeaAnimals, FixSeaAnimals);

        internal static void PrepareAirAnimals(Assembly? assembly) =>
            Prepare(AirAnimals, assembly, "AirAnimals", ExpectedBuilds.AirAnimals, FixAirAnimals);

        // Both mods ship the exact same buggy CreatureManager parser
        private static void Prepare(
            PatchGroup group,
            Assembly? assembly,
            string mod,
            string build,
            Func<IEnumerable<CodeInstruction>, MethodBase, IEnumerable<CodeInstruction>> fix
        )
        {
            if (group.Installed)
                return;

            if (group.Absent(assembly, mod))
                return;

            Guard.Build(assembly, build);
            Type closure = Guard.Type(assembly, "CreatureManager.Creature+DropList+SerializedDrops+<>c");
            Type drop = Guard.Type(assembly, "CreatureManager.Creature+Drop");
            // Runs before FejdStartup config bind and ZNetScene drop setup
            group.Transpiler(Guard.Method(closure, "<.ctor>b__3_2", drop, typeof(string[])), fix);
        }

        internal static void VerifySeaAnimals() => SeaAnimals.Confirm(Applied);

        internal static void VerifyAirAnimals() => AirAnimals.Confirm(Applied);

        private const string Applied = "CreatureManager drop ranges read their maximum from the second value.";

        private static IEnumerable<CodeInstruction> FixSeaAnimals(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        ) => SeaAnimals.Transpile(original, instructions, Lost, EditMaximum);

        private static IEnumerable<CodeInstruction> FixAirAnimals(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        ) => AirAnimals.Transpile(original, instructions, Lost, EditMaximum);

        private const string Lost = "CreatureManager range defect no longer matches";

        internal static bool EditMaximum(List<CodeInstruction> code)
        {
            var calls = Enumerable.Range(0, code.Count).Where(i => code[i].Calls(parse)).ToList();
            // CREATUREMANAGER LITERALLY DOES int.TryParse(parts[0], ...) FOR BOTH MIN AND MAX
            // BOTH OF THEM. parts[0] TWICE. HOW DOES NOBODY CATCH THIS BEFORE SHIPPING IT
            if (
                calls.Count != 2
                || !calls.All(i => Sequence(code, i - 3, Is(OpCodes.Ldc_I4_0), Is(OpCodes.Ldelem_Ref)))
            )
                return false;

            // Fix the second one to actually read parts[1]
            code[calls[1] - 3].opcode = OpCodes.Ldc_I4_1;
            return true;
        }
    }
}
