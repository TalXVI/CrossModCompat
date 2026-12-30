using System;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;

namespace CrossModCompat
{
    // ILMatch for manipulators, which get Cecil instructions instead of CodeInstruction
    internal static class CecilMatch
    {
        internal static int[] Calls(ILContext il, MethodInfo method)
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

        // True if either instruction is a jump target or the edge of an exception block
        internal static bool Boundary(ILContext il, Instruction call, Instruction next)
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
    }
}
