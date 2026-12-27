using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace CrossModCompat
{
    // Shared IL matching helpers. Better to bail out than guess and corrupt a method.
    internal static class ILMatch
    {
        private static readonly OpCode[] shortLoads =
        [
            OpCodes.Ldloc_0,
            OpCodes.Ldloc_1,
            OpCodes.Ldloc_2,
            OpCodes.Ldloc_3,
        ];

        private static readonly OpCode[] shortStores =
        [
            OpCodes.Stloc_0,
            OpCodes.Stloc_1,
            OpCodes.Stloc_2,
            OpCodes.Stloc_3,
        ];

        // Unique match with no labels or exception blocks on it, otherwise -1
        internal static int Site(List<CodeInstruction> code, Func<int, bool> matches)
        {
            int site = Unique(code, matches);
            return site >= 0 && Plain(code[site]) ? site : -1;
        }

        // Unique match (labels/blocks are fine if we're only editing the instruction in place)
        internal static int Unique(List<CodeInstruction> code, Func<int, bool> matches)
        {
            int[] sites = Enumerable.Range(0, code.Count).Where(matches).ToArray();
            return sites.Length == 1 ? sites[0] : -1;
        }

        // Nothing jumps here or starts a try/catch here, so anything we insert before it won't get skipped
        internal static bool Plain(CodeInstruction code) => code.labels.Count == 0 && code.blocks.Count == 0;

        internal static Func<CodeInstruction, bool> Plain(Func<CodeInstruction, bool> match) =>
            code => match(code) && Plain(code);

        // No exception blocks here (incoming jumps are fine)
        internal static bool NoBlocks(CodeInstruction code) => code.blocks.Count == 0;

        internal static bool Sequence(
            List<CodeInstruction> code,
            int start,
            params Func<CodeInstruction, bool>[] pattern
        )
        {
            return start >= 0
                && start + pattern.Length <= code.Count
                && Enumerable.Range(0, pattern.Length).All(i => pattern[i](code[start + i]));
        }

        internal static bool Branch(List<CodeInstruction> code, int index, out Label target)
        {
            target = default;

            if (index < 0 || index >= code.Count || code[index].operand is not Label label)
                return false;

            target = label;
            return true;
        }

        // Make sure the branch actually lands on the target instruction
        internal static bool BranchesTo(List<CodeInstruction> code, int from, int to) =>
            Branch(code, from, out Label label) && to >= 0 && to < code.Count && code[to].labels.Contains(label);

        internal static bool Locals(MethodBase method, int count, params (int Index, Type Type)[] expected)
        {
            MethodBody? body = method.GetMethodBody();
            if (body == null)
                return false;

            IList<LocalVariableInfo> locals = body.LocalVariables;
            return locals.Count == count && expected.All(local => locals[local.Index].LocalType == local.Type);
        }

        internal static Func<CodeInstruction, bool> Is(OpCode opcode) => code => code.opcode == opcode;

        internal static Func<CodeInstruction, bool> Float(float value) =>
            code => code.opcode == OpCodes.Ldc_R4 && code.operand is float f && f == value;

        // Heightmap-limit mods swap the -8/8 constants for static float getters
        internal static bool Limit(CodeInstruction code)
        {
            if (code.opcode == OpCodes.Ldc_R4)
                return true;

            if (code.opcode != OpCodes.Call || code.operand is not MethodInfo method)
                return false;

            return method.IsStatic && method.ReturnType == typeof(float) && method.GetParameters().Length == 0;
        }

        internal static Func<CodeInstruction, bool> Loads(FieldInfo field) => code => code.LoadsField(field);

        internal static Func<CodeInstruction, bool> Calls(MethodInfo method) => code => code.Calls(method);

        internal static Func<CodeInstruction, bool> IsLoad(int index)
        {
            return code =>
                (index < shortLoads.Length && code.opcode == shortLoads[index])
                || ((code.opcode == OpCodes.Ldloc || code.opcode == OpCodes.Ldloc_S) && Local(code) == index);
        }

        internal static Func<CodeInstruction, bool> IsStore(int index)
        {
            return code =>
                (index < shortStores.Length && code.opcode == shortStores[index])
                || ((code.opcode == OpCodes.Stloc || code.opcode == OpCodes.Stloc_S) && Local(code) == index);
        }

        // -1 if it's not a store
        internal static int StoredIn(CodeInstruction code)
        {
            if (code.opcode == OpCodes.Stloc || code.opcode == OpCodes.Stloc_S)
                return Local(code);

            return Array.IndexOf(shortStores, code.opcode);
        }

        // Only call on long/short forms.
        // Macro opcodes have a null operand and Convert.ToInt32(null) silently gives you 0 instead of throwing.
        // Awesome API.
        private static int Local(CodeInstruction code)
        {
            return code.operand is LocalVariableInfo local ? local.LocalIndex : Convert.ToInt32(code.operand);
        }
    }
}
