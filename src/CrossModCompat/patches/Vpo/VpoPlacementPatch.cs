using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // HarmonyX 2.9's ILManipulator.WriteTo silently deletes a `leave` when it's the last instruction before
    // BeginFinallyBlock. No exception, no warning, it just corrupts your control flow and ships broken IL like
    // that's somehow acceptable. VPO transpiling Player.UpdatePlacement triggers this brain-damaged bug, so
    // every single frame falls out of the foreach straight into the else branch that hides your build ghost.
    internal static class VpoPlacementPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup(
            "VPO.Placement",
            applied: "the piece you're placing is no longer switched off and on every frame."
        );

        internal static void Prepare(Assembly? vpo)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(vpo, "ValheimPerformanceOptimizations") || Group.OnServer())
                return;

            Guard.Build(vpo, ExpectedBuilds.Vpo);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);

            Group.Transpiler(
                Guard.Method(typeof(Player), "UpdatePlacement", typeof(void), typeof(bool), typeof(float)),
                KeepJumps
            );
        }

        private static IEnumerable<CodeInstruction> KeepJumps(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "Player.UpdatePlacement has no jump to keep",
                code =>
                {
                    int[] jumps = Enumerable
                        .Range(0, code.Count)
                        .Where(i => Sequence(code, i, Leaves, EndsTry))
                        .ToArray();

                    // The holy nop.
                    // In the year of our lord, we insert a literal nop because
                    // HarmonyX 2.9 can't emit a try/finally without fucking eating the leave instruction
                    // This is brain dead dogshit and I fucking hate Harmony
                    foreach (int jump in jumps.Reverse())
                        code.Insert(jump + 1, new CodeInstruction(OpCodes.Nop));

                    return jumps.Length > 0;
                }
            );

        private static bool Leaves(CodeInstruction code) =>
            code.opcode == OpCodes.Leave || code.opcode == OpCodes.Leave_S;

        private static bool EndsTry(CodeInstruction code) =>
            code.blocks.Exists(block => block.blockType == ExceptionBlockType.BeginFinallyBlock);
    }
}
