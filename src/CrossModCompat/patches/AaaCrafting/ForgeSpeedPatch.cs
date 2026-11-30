using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using ConditionalConfigSync;
using HarmonyLib;

namespace CrossModCompat
{
    internal static class ForgeSpeedPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "Crafting.ForgeOfPotential",
            "vanilla forge timing retained"
        );

        private static readonly MethodInfo hook = AccessTools.DeclaredMethod(typeof(ForgeSpeedPatch), nameof(Duration));
        private static ConfigEntry<bool>? forgeSpeed;

        internal sealed class Members
        {
            // AAA stores this as its own Toggle enum, read as int so UpdateRecipe doesn't box every frame
            internal required Func<int> OverrideMode { get; init; }
            internal required ConfigEntry<float> Duration { get; init; }
            internal required FieldInfo UpgraderDuration { get; init; }
            internal required FieldInfo UpgraderPerLevel { get; init; }
        }

        internal static void BindConfig(ConfigFile config, ConfigSync sync)
        {
            ConfigEntry<bool> speed = config.Bind(
                "Crafting",
                "Forge of Potential speed",
                true,
                "Apply AAA Crafting's Crafting Speed to the Forge of Potential when Override Crafting Speed is on. "
                    + "Server-controlled by default; takes effect immediately."
            );

            sync.AddConfigEntry(speed);
            forgeSpeed = speed;
        }

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(assembly, "AzuAntiArthriticCrafting"))
                return;

            if (Group.OnServer())
                return;

            Guard.Build(assembly, ExpectedBuilds.AaaCrafting);
            Guard.Build(typeof(InventoryGui).Assembly, ExpectedBuilds.ValheimClient);
            Type plugin = Guard.Type(assembly, "AzuAntiArthriticCrafting.AzuAntiArthriticCraftingPlugin");
            Type toggle = Guard.Type(assembly, plugin.FullName + "+Toggle");

            FieldInfo enabled = Guard.Field(
                plugin,
                "OverrideCraftingDuration",
                typeof(ConfigEntry<>).MakeGenericType(toggle),
                isStatic: true
            );

            FieldInfo seconds = Guard.Field(plugin, "CraftingDuration", typeof(ConfigEntry<float>), isStatic: true);

            object entry =
                AccessTools.StaticFieldRefAccess<object?>(enabled)()
                ?? throw new InvalidOperationException("AAA Crafting's speed override config is not initialized.");

            Func<object, int> mode = ModAccess.Call<Func<object, int>>(
                Guard.Getter(enabled.FieldType, "Value", toggle)
            );

            Group.State = new Members
            {
                OverrideMode = () => mode(entry),
                Duration =
                    AccessTools.StaticFieldRefAccess<ConfigEntry<float>?>(seconds)()
                    ?? throw new InvalidOperationException("AAA Crafting's duration config is not initialized."),
                UpgraderDuration = Guard.Field(typeof(InventoryGui), "m_upgraderDuration", typeof(float)),
                UpgraderPerLevel = Guard.Field(typeof(InventoryGui), "m_upgraderDurationPerLevel", typeof(float)),
            };

            MethodInfo target = Guard.Method(
                typeof(InventoryGui),
                "UpdateRecipe",
                typeof(void),
                typeof(Player),
                typeof(float)
            );

            Group.Transpiler(target, Rewrite);
        }

        internal static void Verify()
        {
            Group.Confirm("Forge of Potential uses AAA Crafting's crafting speed.");
        }

        internal static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        )
        {
            return Group.Transpile(original, instructions, (CodeMatcher matcher) => EditRewrite(matcher, Group.State));
        }

        private static string? EditRewrite(CodeMatcher matcher, Members m)
        {
            // m_upgraderDuration + itemLevel * m_upgraderDurationPerLevel
            CodeMatch[] sum =
            [
                new CodeMatch(OpCodes.Ldarg_0),
                new CodeMatch(OpCodes.Ldfld, m.UpgraderDuration),
                new CodeMatch(OpCodes.Ldloc_2),
                new CodeMatch(OpCodes.Conv_R4),
                new CodeMatch(OpCodes.Ldarg_0),
                new CodeMatch(OpCodes.Ldfld, m.UpgraderPerLevel),
                new CodeMatch(OpCodes.Mul),
                new CodeMatch(OpCodes.Add, name: "sum"),
            ];

            matcher.MatchStartForward(sum);
            string? rejection = Reject(matcher, m, sum.Length);
            if (rejection != null)
                return rejection;

            CodeInstruction add = matcher.NamedMatch("sum");
            add.opcode = OpCodes.Call;
            add.operand = hook;
            return null;
        }

        private static string? Reject(CodeMatcher matcher, Members m, int length)
        {
            var code = matcher.InstructionEnumeration().ToList();
            if (
                code.Count(i => i.LoadsField(m.UpgraderDuration)) != 1
                || code.Count(i => i.LoadsField(m.UpgraderPerLevel)) != 1
            )
                return "InventoryGui.UpdateRecipe does not load each upgrader duration field exactly once";

            if (matcher.IsInvalid)
                return "InventoryGui.UpdateRecipe has no upgrader duration sum";

            if (matcher.Instructions(length).Skip(1).Any(i => i.labels.Count != 0 || i.blocks.Count != 0))
                return "the upgrader duration sum contains a branch target or exception boundary";

            return null;
        }

        private static float Duration(float baseDuration, float levelDuration) =>
            Group.Active(out Members? m) && forgeSpeed is { Value: true } && m.OverrideMode() != 0
                ? m.Duration.Value
                : baseDuration + levelDuration;
    }
}
