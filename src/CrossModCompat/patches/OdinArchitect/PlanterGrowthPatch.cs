using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using OpCodes = Mono.Cecil.Cil.OpCodes;

namespace CrossModCompat
{
    // ImpactfulSkills restores its plant limits before OdinArchitect's finalizer runs.
    // Fix OdinArchitect's saved limits when it took them from the skill's temporary values.
    internal static class PlanterGrowthPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("Planting.PlanterGrowth");

        internal sealed class Members
        {
            internal required MethodInfo Target { get; init; }
            internal required MethodInfo OdinPrefix { get; init; }
            internal required MethodInfo OdinFinalizer { get; init; }
            internal required MethodInfo ImpactPrefix { get; init; }
            internal required MethodInfo ImpactPostfix { get; init; }
            internal required Type ImpactLimits { get; init; }
            internal required FieldInfo Applied { get; init; }
            internal required FieldInfo Biome { get; init; }
            internal required FieldInfo Heat { get; init; }
            internal required FieldInfo Cold { get; init; }
            internal required MethodInfo Repair { get; init; }
        }

        internal static void Prepare(Assembly? odin, Assembly? impact)
        {
            if (Group.Installed || Group.Absent(odin, "OdinArchitect") || Group.Absent(impact, "ImpactfulSkills"))
                return;

            Guard.Build(odin, ExpectedBuilds.OdinArchitect);
            Guard.Build(impact, ExpectedBuilds.ImpactfulSkills);
            Guard.Build(typeof(Plant).Assembly, ExpectedBuilds.ValheimAllRoles);
            Type odinHook = Guard.Type(odin, "OdinArchitect.PlantUpdateHealthPatch");
            Type impactHook = Guard.Type(impact, "ImpactfulSkills.patches.PlantBiome+PlantsGrowInAnyBiome");
            Type limits = Guard.Type(impact, "ImpactfulSkills.patches.PlantBiome+GrowLimits");
            Type state = typeof(ValueTuple<Heightmap.Biome, bool, bool, bool>);

            Group.State = new Members
            {
                Target = Guard.Method(typeof(Plant), "UpdateHealth", typeof(void), typeof(double)),
                OdinPrefix = Guard.Method(odinHook, "Prefix", typeof(void), typeof(Plant), state.MakeByRefType()),
                OdinFinalizer = Guard.Method(odinHook, "Finalizer", typeof(void), typeof(Plant), state),
                ImpactPrefix = Guard.Method(impactHook, "Prefix", typeof(void), typeof(Plant), limits.MakeByRefType()),
                ImpactPostfix = Guard.Method(impactHook, "Postfix", typeof(void), typeof(Plant), limits),
                ImpactLimits = limits,
                Applied = Guard.Field(limits, "Applied", typeof(bool), isStatic: false),
                Biome = Guard.Field(limits, "Biome", typeof(Heightmap.Biome), isStatic: false),
                Heat = Guard.Field(limits, "TolerateHeat", typeof(bool), isStatic: false),
                Cold = Guard.Field(limits, "TolerateCold", typeof(bool), isStatic: false),
                Repair = Guard.Method(
                    typeof(PlanterGrowthPatch),
                    nameof(Repair),
                    typeof(void),
                    state.MakeByRefType(),
                    typeof(bool),
                    typeof(Heightmap.Biome),
                    typeof(bool),
                    typeof(bool)
                ),
            };

            Group.Await();
        }

        internal static void Verify() =>
            Group.Confirm(
                "OdinArchitect and ImpactfulSkills restore plant growth limits.",
                () =>
                {
                    Members m = Group.State;
                    Guard.Sole(m.Target, m.OdinPrefix, Mods.OdinArchitect, HarmonyPatchType.Prefix);
                    Guard.Sole(m.Target, m.OdinFinalizer, Mods.OdinArchitect, HarmonyPatchType.Finalizer);
                    Guard.Sole(m.Target, m.ImpactPrefix, Mods.ImpactfulSkills, HarmonyPatchType.Prefix);
                    Guard.Sole(m.Target, m.ImpactPostfix, Mods.ImpactfulSkills, HarmonyPatchType.Postfix);
                    Group.ILManipulator(m.Target, Rewrite);
                }
            );

        private static void Rewrite(ILContext il, MethodBase original) =>
            Group.Manipulate(original, il, "plant growth wrapper changed", Edit);

        private static bool Edit(ILContext il)
        {
            Members m = Group.State;
            int[] odinPrefixes = Calls(il, m.OdinPrefix);
            int[] impactPrefixes = Calls(il, m.ImpactPrefix);
            int[] impactPostfixes = Calls(il, m.ImpactPostfix);
            int[] odinFinalizers = Calls(il, m.OdinFinalizer);
            if (
                odinPrefixes.Length != 1
                || impactPrefixes.Length != 1
                || impactPostfixes.Length != 1
                || odinFinalizers.Length != 2
            )
                return false;

            int odin = odinPrefixes[0];
            int impact = impactPrefixes[0];
            Type state = typeof(ValueTuple<Heightmap.Biome, bool, bool, bool>);
            if (
                !StateArgument(il, odin, state, true, out VariableDefinition? odinState)
                || !StateArgument(il, impact, m.ImpactLimits, true, out VariableDefinition? impactState)
                || !Cleanup(il, impactPostfixes[0], odinFinalizers, impactState, odinState, Math.Max(odin, impact))
            )
                return false;

            if (odin < impact)
                return true;

            // Another prefix between these can write the same values, so we can't tell whose state to restore.
            if (
                impact + 3 != odin
                || odin + 1 >= il.Instrs.Count
                || Boundary(il, il.Instrs[odin - 2], il.Instrs[odin - 1])
                || Boundary(il, il.Instrs[odin], il.Instrs[odin + 1])
            )
                return false;

            FieldReference applied = il.Import(m.Applied);
            FieldReference biome = il.Import(m.Biome);
            FieldReference heat = il.Import(m.Heat);
            FieldReference cold = il.Import(m.Cold);
            MethodReference repair = il.Import(m.Repair);

            Instruction[] insert =
            [
                Instruction.Create(OpCodes.Ldloca, odinState),
                Instruction.Create(OpCodes.Ldloca, impactState),
                Instruction.Create(OpCodes.Ldfld, applied),
                Instruction.Create(OpCodes.Ldloca, impactState),
                Instruction.Create(OpCodes.Ldfld, biome),
                Instruction.Create(OpCodes.Ldloca, impactState),
                Instruction.Create(OpCodes.Ldfld, heat),
                Instruction.Create(OpCodes.Ldloca, impactState),
                Instruction.Create(OpCodes.Ldfld, cold),
                Instruction.Create(OpCodes.Call, repair),
            ];

            ILProcessor processor = il.Body.GetILProcessor();
            Instruction next = il.Instrs[odin + 1];
            foreach (Instruction instruction in insert)
                processor.InsertBefore(next, instruction);

            return true;
        }

        private static int[] Calls(ILContext il, MethodInfo method)
        {
            MethodReference expected = il.Import(method);
            return il
                .Instrs.Select((instruction, index) => (instruction, index))
                .Where(item =>
                    item.instruction.OpCode == OpCodes.Call
                    && item.instruction.Operand is MethodReference actual
                    && actual.FullName == expected.FullName
                    && actual.DeclaringType.Scope.Name == expected.DeclaringType.Scope.Name
                )
                .Select(item => item.index)
                .ToArray();
        }

        private static bool Cleanup(
            ILContext il,
            int postfix,
            int[] finalizers,
            VariableDefinition impact,
            VariableDefinition odin,
            int lastPrefix
        )
        {
            Type state = typeof(ValueTuple<Heightmap.Biome, bool, bool, bool>);
            return lastPrefix < postfix
                && postfix < finalizers[0]
                && finalizers[0] < finalizers[1]
                && StateArgument(il, postfix, Group.State.ImpactLimits, false, out VariableDefinition? impactCleanup)
                && StateArgument(il, finalizers[0], state, false, out VariableDefinition? odinCleanup)
                && StateArgument(il, finalizers[1], state, false, out VariableDefinition? odinCatch)
                && impact == impactCleanup
                && odin == odinCleanup
                && odin == odinCatch;
        }

        private static bool StateArgument(
            ILContext il,
            int call,
            Type type,
            bool address,
            [NotNullWhen(true)] out VariableDefinition? state
        )
        {
            state = null;

            if (call < 2 || il.Instrs[call - 2].OpCode != OpCodes.Ldarg_0)
                return false;

            Instruction load = il.Instrs[call - 1];
            if (
                address
                    ? load.OpCode != OpCodes.Ldloca && load.OpCode != OpCodes.Ldloca_S
                    : load.OpCode != OpCodes.Ldloc && load.OpCode != OpCodes.Ldloc_S
            )
                return false;

            if (load.Operand is not VariableDefinition local || local.VariableType.FullName != il.Import(type).FullName)
                return false;

            state = local;
            return true;
        }

        private static bool Boundary(ILContext il, Instruction call, Instruction next)
        {
            foreach (ExceptionHandler handler in il.Body.ExceptionHandlers)
            {
                if (
                    Array.Exists(
                        [
                            handler.TryStart,
                            handler.TryEnd,
                            handler.HandlerStart,
                            handler.HandlerEnd,
                            handler.FilterStart,
                        ],
                        i => i == call || i == next
                    )
                )
                    return true;
            }

            foreach (Instruction instruction in il.Instrs)
            {
                if (Targets(instruction, call, next))
                    return true;
            }

            return false;
        }

        private static bool Targets(Instruction instruction, Instruction call, Instruction next) =>
            instruction.Operand switch
            {
                Instruction target => target == call || target == next,
                ILLabel label => label.Target == call || label.Target == next,
                Instruction[] targets => Array.Exists(targets, target => target == call || target == next),
                ILLabel[] labels => Array.Exists(labels, label => label.Target == call || label.Target == next),
                _ => false,
            };

        private static void Repair(
            ref (Heightmap.Biome Biome, bool Heat, bool Cold, bool Changed) state,
            bool applied,
            Heightmap.Biome biome,
            bool heat,
            bool cold
        )
        {
            if (!Group.Enabled || !applied || !state.Changed)
                return;

            if (state.Biome == Heightmap.Biome.All)
                state.Biome = biome;

            if (state.Heat)
                state.Heat = heat;

            if (state.Cold)
                state.Cold = cold;
        }
    }
}
