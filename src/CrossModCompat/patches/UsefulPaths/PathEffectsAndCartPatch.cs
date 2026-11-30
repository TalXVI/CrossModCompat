using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    internal static class PathEffectsAndCartPatch
    {
        internal static readonly PatchGroup<EffectMembers> Effects = new PatchGroup<EffectMembers>(
            "UsefulPaths.Effects"
        );

        internal static readonly PatchGroup<CartMembers> Cart = new PatchGroup<CartMembers>("UsefulPaths.Cart");

        // Offsets from the first m_timer load in EffectSite
        private const int DueBranch = 9;
        private const int ExitBranch = 10;
        private const int Reset = 11;

        private static readonly MethodInfo notDue = AccessTools.DeclaredMethod(
            typeof(PathEffectsAndCartPatch),
            nameof(NotDue)
        );

        private static readonly MethodInfo order = AccessTools.DeclaredMethod(
            typeof(PathEffectsAndCartPatch),
            nameof(OrderCart)
        );

        private static readonly ConditionalWeakTable<Character, Clock> clocks =
            new ConditionalWeakTable<Character, Clock>();

        private static readonly ConditionalWeakTable<Character, Clock>.CreateValueCallback makeClock = _ => new Clock();

        internal sealed class EffectMembers
        {
            internal required FieldInfo Timer { get; init; }
            internal required MethodInfo Tick { get; init; }
            internal required MethodInfo UsefulPathsTick { get; init; }
            internal required MethodInfo Interval { get; init; }
            internal required MethodInfo EnabledGetter { get; init; }
            internal required Func<float> UpdateInterval { get; init; }
        }

        internal sealed class CartMembers
        {
            internal required MethodInfo Cart { get; init; }
            internal required MethodInfo UsefulPathsCart { get; init; }
            internal required MethodInfo Hauling { get; init; }
        }

        private sealed class Clock
        {
            internal float Elapsed;
        }

        internal static void PrepareEffects(Assembly? usefulPaths)
        {
            if (Effects.Installed)
                return;

            if (Effects.Absent(usefulPaths, "UsefulPaths"))
                return;

            Guard.Build(usefulPaths, ExpectedBuilds.UsefulPaths);
            Guard.Build(typeof(Character).Assembly, ExpectedBuilds.ValheimAllRoles);
            Type patch = Guard.Type(usefulPaths, "UsefulPaths.Managers.UsefulPaths+Character_CustomFixedUpdate_Patch");
            Type plugin = Guard.Type(usefulPaths, "UsefulPaths.UsefulPathsPlugin");
            MethodInfo tick = Guard.Method(typeof(Character), "CustomFixedUpdate", typeof(void), typeof(float));
            MethodInfo usefulPathsTick = Guard.Method(patch, "Postfix", typeof(void), typeof(Character), typeof(float));
            FieldInfo timer = Guard.Field(patch, "m_timer", typeof(float), isStatic: true);
            MethodInfo interval = Guard.Getter(plugin, "UpdateInterval", typeof(float));

            Effects.State = new EffectMembers
            {
                Timer = timer,
                Tick = tick,
                UsefulPathsTick = usefulPathsTick,
                Interval = interval,
                EnabledGetter = Guard.Getter(plugin, "Enabled", typeof(bool)),
                UpdateInterval = AccessTools.MethodDelegate<Func<float>>(interval),
            };

            Effects.Transpiler(usefulPathsTick, RewriteEffects);
        }

        internal static void VerifyEffects()
        {
            if (!Effects.Pending)
                return;

            EffectMembers m = Effects.State;
            Effects.Confirm(
                "effect updates have independent per-character intervals.",
                () => Guard.Sole(m.Tick, m.UsefulPathsTick, Mods.UsefulPaths, HarmonyPatchType.Postfix)
            );
        }

        private static IEnumerable<CodeInstruction> RewriteEffects(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Effects.Transpile(
                __originalMethod,
                instructions,
                "the effect timer no longer matches",
                code => RewriteEffectTimer(code, __originalMethod)
            );

        private static bool RewriteEffectTimer(List<CodeInstruction> code, MethodBase method)
        {
            EffectMembers m = Effects.State;
            int site = EffectSite(code, m);
            if (site < 0 || !Locals(method, 7, (2, typeof(bool))) || !EffectBranches(code, site, out Label exit))
                return false;

            if (!EffectCounts(code, m, exit))
                return false;

            code[site].opcode = OpCodes.Ldarg_0;
            code[site].operand = null;
            code[site + 1].opcode = OpCodes.Ldarg_1;
            code[site + 1].operand = null;
            code[site + 2].opcode = OpCodes.Call;
            code[site + 2].operand = notDue;

            foreach (int index in new[] { site + 3, site + 4, site + 5, site + 6, site + Reset, site + Reset + 1 })
            {
                code[index].opcode = OpCodes.Nop;
                code[index].operand = null;
            }

            return true;
        }

        private static int EffectSite(List<CodeInstruction> code, EffectMembers m) =>
            Unique(
                code,
                i =>
                    Sequence(
                        code,
                        i,
                        j => NoBlocks(j) && j.LoadsField(m.Timer),
                        Plain(Is(OpCodes.Ldarg_1)),
                        Plain(Is(OpCodes.Add)),
                        Plain(j => StoresTimer(m, j)),
                        Plain(Loads(m.Timer)),
                        Plain(Calls(m.Interval)),
                        Plain(Is(OpCodes.Clt)),
                        Plain(IsStore(2)),
                        Plain(IsLoad(2)),
                        Plain(Is(OpCodes.Brfalse)),
                        Plain(Is(OpCodes.Br)),
                        j => NoBlocks(j) && Zero(j),
                        Plain(j => StoresTimer(m, j)),
                        Calls(m.EnabledGetter)
                    )
            );

        // Due branch jumps to the timer reset, other branch jumps to ret
        private static bool EffectBranches(List<CodeInstruction> code, int site, out Label exit)
        {
            exit = default;
            return BranchesTo(code, site + DueBranch, site + Reset) && Branch(code, site + ExitBranch, out exit);
        }

        private static bool EffectCounts(List<CodeInstruction> code, EffectMembers m, Label exit) =>
            code.Count(i => i.LoadsField(m.Timer)) == 2
            && code.Count(i => StoresTimer(m, i)) == 2
            && code.Count(i => i.labels.Contains(exit) && i.opcode == OpCodes.Ret) == 1;

        private static bool StoresTimer(EffectMembers m, CodeInstruction instruction) =>
            instruction.opcode == OpCodes.Stsfld && Equals(instruction.operand, m.Timer);

        private static bool Zero(CodeInstruction instruction) =>
            instruction.opcode == OpCodes.Ldc_R4 && instruction.operand is float f && f == 0f;

        private static bool NotDue(Character character, float dt)
        {
            Clock clock = clocks.GetValue(character, makeClock);
            clock.Elapsed += dt;
            if (clock.Elapsed < Effects.State.UpdateInterval())
                return true;

            clock.Elapsed = 0f;
            return false;
        }

        internal static void PrepareCart(Assembly? usefulPaths, Assembly? impact)
        {
            if (Cart.Installed)
                return;

            if (Cart.Absent(usefulPaths, "UsefulPaths") || Cart.Absent(impact, "ImpactfulSkills"))
                return;

            Guard.Build(usefulPaths, ExpectedBuilds.UsefulPaths);
            Guard.Build(impact, ExpectedBuilds.ImpactfulSkills);
            Guard.Build(typeof(Vagon).Assembly, ExpectedBuilds.ValheimAllRoles);

            Cart.State = new CartMembers
            {
                Cart = Guard.Method(typeof(Vagon), "SetMass", typeof(void), typeof(float)),
                UsefulPathsCart = Guard.Method(
                    Guard.Type(usefulPaths, "UsefulPaths.Managers.UsefulPaths+Vagon_SetMass_Patch"),
                    "Prefix",
                    typeof(void),
                    typeof(Vagon),
                    typeof(float).MakeByRefType()
                ),
                Hauling = Guard.Method(
                    Guard.Type(impact, "ImpactfulSkills.patches.Hauling+VagonMassPatch"),
                    "Prefix",
                    typeof(void),
                    typeof(float).MakeByRefType()
                ),
            };

            Cart.Await();
        }

        internal static void VerifyCart()
        {
            if (!Cart.Pending)
                return;

            CartMembers m = Cart.State;

            Cart.Confirm(
                "path mass is calculated before the Hauling reduction.",
                () =>
                {
                    Guard.Sole(m.Cart, m.UsefulPathsCart, Mods.UsefulPaths, HarmonyPatchType.Prefix);
                    Guard.Sole(m.Cart, m.Hauling, Mods.ImpactfulSkills, HarmonyPatchType.Prefix);

                    Cart.Prefix(
                        m.Cart,
                        new HarmonyMethod(order) { after = [Mods.UsefulPaths], before = [Mods.ImpactfulSkills] }
                    );

                    if (!Guard.RunsBefore(m.Cart, m.UsefulPathsCart, m.Hauling))
                        throw new NotSupportedException("Harmony did not place UsefulPaths before Hauling.");
                }
            );
        }

        // Useless dummy prefix that only exists to force UsefulPaths to run before ImpactfulSkills
        private static void OrderCart() { }
    }
}
