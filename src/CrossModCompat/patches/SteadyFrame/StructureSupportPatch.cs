using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    internal static class StructureSupportPatch
    {
        private const string Name = "SteadyFrame.Structures";
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(Name, "native collector retained");

        private static readonly MethodInfo getEnumerator = Guard.Method(
            typeof(List<ZDO>),
            "GetEnumerator",
            typeof(List<ZDO>.Enumerator)
        );

        private static readonly MethodInfo currentGetter = Guard.Getter(
            typeof(List<ZDO>.Enumerator),
            nameof(List<ZDO>.Enumerator.Current),
            typeof(ZDO)
        );

        private static readonly MethodInfo moveNext = Guard.Method(
            typeof(List<ZDO>.Enumerator),
            "MoveNext",
            typeof(bool)
        );

        internal sealed class Members
        {
            internal required MethodInfo VpoPrefix { get; init; }
            internal required MethodInfo PendingReadMethod { get; init; }
            internal required MethodInfo QueueGetEnumerator { get; init; }
            internal required MethodInfo QueueCurrentGetter { get; init; }
            internal required MethodInfo QueueMoveNext { get; init; }
            internal required FieldInfo PendingField { get; init; }
            internal required FieldInfo QueueField { get; init; }
            internal required FieldInfo ZdoField { get; init; }
            internal required Type QueueEnumeratorType { get; init; }
        }

        internal static void Prepare(Assembly? steadyFrame, Assembly? vpo)
        {
            if (Group.Installed)
                return;

            if (
                Group.Absent(steadyFrame, "SteadyFrame")
                || Group.Absent(vpo, "ValheimPerformanceOptimizations")
                || Group.OnServer()
            )
                return;

            Guard.Build(typeof(ZNetScene).Assembly, ExpectedBuilds.ValheimClient);
            Guard.Build(steadyFrame, ExpectedBuilds.SteadyFrame);
            Guard.Build(vpo, ExpectedBuilds.Vpo);
            Type guard = Guard.Type(steadyFrame, "SteadyFrame.Structures.StructureGuard");

            Type management = Guard.Type(
                vpo,
                "ValheimPerformanceOptimizations.Patches.ObjectManagement.ZNetSceneObjectManagementPatch"
            );

            Type entry = Guard.Type(vpo, management.FullName + "+QueuedZDO");
            Type queueType = typeof(List<>).MakeGenericType(entry);

            Type queueEnumeratorType =
                queueType.GetNestedType("Enumerator")?.MakeGenericType(entry)
                ?? throw new MissingMemberException(queueType.FullName, "Enumerator");

            MethodInfo target = Guard.Method(guard, "Collect", typeof(void));
            Guard.Method(guard, "MayCheck", typeof(bool), typeof(WearNTear), typeof(float));

            MethodInfo vpoPrefix = Guard.Method(
                management,
                "ZNetScene_CreateDestroyObjects_Prefix",
                typeof(bool),
                typeof(ZNetScene)
            );

            FieldInfo pendingField = Guard.Field(
                guard,
                "Pending",
                typeof(AccessTools.FieldRef<ZNetScene, List<ZDO>>),
                isStatic: true
            );

            MethodInfo pendingReadMethod = Guard.Method(
                pendingField.FieldType,
                "Invoke",
                typeof(List<ZDO>).MakeByRefType(),
                typeof(ZNetScene)
            );

            FieldInfo queueField = Guard.Field(management, "QueuedNearObjects", queueType, isStatic: true);
            FieldInfo zdoField = Guard.Field(entry, "ZDO", typeof(ZDO), isStatic: false);
            MethodInfo queueGetEnumerator = Guard.Method(queueType, "GetEnumerator", queueEnumeratorType);
            MethodInfo queueCurrentGetter = Guard.Getter(queueEnumeratorType, "Current", entry);
            MethodInfo queueMoveNext = Guard.Method(queueEnumeratorType, "MoveNext", typeof(bool));

            Group.State = new Members
            {
                VpoPrefix = vpoPrefix,
                PendingReadMethod = pendingReadMethod,
                QueueGetEnumerator = queueGetEnumerator,
                QueueCurrentGetter = queueCurrentGetter,
                QueueMoveNext = queueMoveNext,
                PendingField = pendingField,
                QueueField = queueField,
                ZdoField = zdoField,
                QueueEnumeratorType = queueEnumeratorType,
            };

            if (!target.IsStatic || !vpoPrefix.IsStatic || !entry.IsValueType)
            {
                throw new NotSupportedException("SteadyFrame/VPO collector layout changed.");
            }

            Group.Transpiler(target, Rewrite);
        }

        internal static void Verify()
        {
            if (!Group.Pending)
                return;

            Members m = Group.State;

            Patches? vpoPatches = Harmony.GetPatchInfo(
                Guard.Method(typeof(ZNetScene), "CreateDestroyObjects", typeof(void))
            );

            int vpoCount = vpoPatches?.Prefixes.Count(p => p.owner == Mods.Vpo && p.PatchMethod == m.VpoPrefix) ?? 0;
            if (vpoCount == 0)
            {
                CompatibilityInstaller.Info($"{Name}: VPO object management is inactive; native collector retained.");
                Group.Reset();
                return;
            }

            if (vpoCount != 1)
            {
                Group.Fail("collector IL or hook registration changed");
                return;
            }

            Group.Confirm("the existing structure hold reads VPO's pending near objects.");
        }

        // Keep all of SteadyFrame's hold/sector/filter logic
        // and just swap its pending list + enumerator over to VPO's queue
        private static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod,
            ILGenerator generator
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "the pending-object collector no longer matches",
                code => RewriteCollector(code, Group.State, __originalMethod, generator)
            );

        private static bool RewriteCollector(
            List<CodeInstruction> code,
            Members m,
            MethodBase __originalMethod,
            ILGenerator generator
        )
        {
            int sourceSite = Site(
                code,
                i =>
                    Sequence(
                        code,
                        i,
                        Loads(m.PendingField),
                        IsLoad(0),
                        Calls(m.PendingReadMethod),
                        Is(OpCodes.Ldind_Ref),
                        IsStore(1)
                    )
            );

            int itemSite = Site(code, i => Sequence(code, i - 2, Address(2), Calls(currentGetter), IsStore(3)));

            // Make sure nothing jumps into the middle of the field-ref read we're about to nop out
            bool sites =
                sourceSite >= 0
                && itemSite >= 0
                && Sequence(code, sourceSite + 1, Plain, Plain, Plain, Plain)
                && Locals(
                    __originalMethod,
                    5,
                    (0, typeof(ZNetScene)),
                    (1, typeof(List<ZDO>)),
                    (2, typeof(List<ZDO>.Enumerator)),
                    (3, typeof(ZDO)),
                    (4, typeof(Vector2s))
                );

            bool slots =
                code.Count(IsLoad(1)) == 2
                && code.Count(IsStore(1)) == 1
                && code.Count(IsStore(2)) == 1
                && code.Count(Address(2)) == 3;

            bool calls =
                code.Count(Calls(getEnumerator)) == 1
                && code.Count(Calls(currentGetter)) == 1
                && code.Count(Calls(moveNext)) == 1
                && code.Count(i => i.opcode == OpCodes.Constrained && Equals(i.operand, typeof(List<ZDO>.Enumerator)))
                    == 1;

            if (!(sites && slots && calls))
                return false;

            LocalBuilder list = generator.DeclareLocal(m.QueueField.FieldType);
            LocalBuilder iterator = generator.DeclareLocal(m.QueueEnumeratorType);
            foreach (CodeInstruction instruction in code)
                Retarget(instruction, m, list, iterator);

            code[sourceSite].operand = m.QueueField;

            foreach (CodeInstruction instruction in code.Skip(sourceSite + 1).Take(3))
            {
                instruction.opcode = OpCodes.Nop;
                instruction.operand = null;
            }

            code.Insert(itemSite, new CodeInstruction(OpCodes.Ldfld, m.ZdoField));
            return true;
        }

        private static void Retarget(CodeInstruction instruction, Members m, LocalBuilder list, LocalBuilder iterator)
        {
            if (IsLoad(1)(instruction))
            {
                instruction.opcode = OpCodes.Ldloc;
                instruction.operand = list;
                return;
            }

            if (IsStore(1)(instruction))
            {
                instruction.opcode = OpCodes.Stloc;
                instruction.operand = list;
                return;
            }

            if (IsStore(2)(instruction))
            {
                instruction.opcode = OpCodes.Stloc;
                instruction.operand = iterator;
                return;
            }

            if (Address(2)(instruction))
            {
                instruction.opcode = OpCodes.Ldloca;
                instruction.operand = iterator;
                return;
            }

            RetargetCall(instruction, m);
        }

        private static void RetargetCall(CodeInstruction instruction, Members m)
        {
            if (instruction.Calls(getEnumerator))
                instruction.operand = m.QueueGetEnumerator;
            else if (instruction.Calls(currentGetter))
                instruction.operand = m.QueueCurrentGetter;
            else if (instruction.Calls(moveNext))
                instruction.operand = m.QueueMoveNext;
            else if (
                instruction.opcode == OpCodes.Constrained
                && Equals(instruction.operand, typeof(List<ZDO>.Enumerator))
            )
            {
                instruction.operand = m.QueueEnumeratorType;
            }
        }

        private static Func<CodeInstruction, bool> Address(int index) =>
            instruction =>
                (instruction.opcode == OpCodes.Ldloca || instruction.opcode == OpCodes.Ldloca_S)
                && (
                    instruction.operand is LocalVariableInfo local
                        ? local.LocalIndex
                        : Convert.ToInt32(instruction.operand)
                ) == index;
    }
}
