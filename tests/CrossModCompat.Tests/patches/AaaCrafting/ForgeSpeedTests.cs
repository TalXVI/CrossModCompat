using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using ConditionalConfigSync;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using ConfigSync = ConditionalConfigSync.ConditionalConfigSync;

[TestFixture]
public sealed class ForgeSpeedTests
{
    private const string Owner = "CrossModCompat.Crafting.ForgeOfPotential";
    private const string ForeignOwner = "CrossModCompat.Tests.Forge";
    private static readonly MethodInfo Target = AccessTools.Method(typeof(InventoryGui), "UpdateRecipe");

    private FieldInfo runtimeInitialized = null!;
    private bool previousRuntimeInitialized;
    private ForgeLab lab = null!;
    private AaaCraftingFixture? aaa;

    [OneTimeSetUp]
    public void SetUpFixture()
    {
        // CCS Awake never ran offline, flip runtimeInitialized manually
        runtimeInitialized = AccessTools.Field(typeof(ConfigSync), "runtimeInitialized");
        previousRuntimeInitialized = (bool)runtimeInitialized.GetValue(null);
        runtimeInitialized.SetValue(null, true);
        lab = new ForgeLab(Program.Profile);

        if (!Program.IsServer)
            aaa = new AaaCraftingFixture(lab.aaaCrafting);
    }

    [OneTimeTearDown]
    public void TearDownFixture()
    {
        aaa?.Dispose();
        aaa = null;
        runtimeInitialized?.SetValue(null, previousRuntimeInitialized);
        Program.ResetGroups();
    }

    [SetUp]
    public void SetUp()
    {
        lab.Reset();
        aaa?.Set(true);
    }

    [TearDown]
    public void TearDown() => lab.Reset();

    [Test]
    public void RegistersToggleConditionalAndServerControlled() => lab.RegistersToggleConditionalAndServerControlled();

    [Test, ServerOnly]
    public void ServerKeepsForgeInactive() => lab.ServerKeepsForgeInactive();

    [Test, ClientOnly]
    public void UsesAaaDurationAtEveryLevel() => lab.UsesAaaDurationAtEveryLevel(aaa!);

    [Test, ClientOnly]
    public void RewritePreservesOutsideInstructions() => lab.RewritePreservesOutsideInstructions();

    [Test, ClientOnly]
    public void ToggleChangesDurationWithoutReinstall() => lab.ToggleChangesDurationWithoutReinstall();

    [Test, ClientOnly]
    public void RejectsUnauditedAaaWithoutHooks() => lab.RejectsUnauditedAaaWithoutHooks();

    [Test, ClientOnly]
    public void IlMismatchRollsBackOwnGroup() => lab.IlMismatchRollsBackOwnGroup();

    [Test, ClientOnly]
    public void LaterPatchBreakingTimerReportsLoss() => lab.LaterPatchBreakingTimerReportsLoss();

    private sealed class ForgeLab
    {
        internal readonly ConfigEntry<bool> enabled;
        internal readonly Assembly aaaCrafting;

        internal ForgeLab(string profile)
        {
            var config = new ConfigFile(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox", "forge.cfg"),
                false
            )
            {
                SaveOnConfigSet = false,
            };

            ConditionalConfigSync.ConfigSync sync = Plugin.CreateSync("1.3.16");
            ForgeSpeedPatch.BindConfig(config, sync);
            Assert.That(config.TryGetEntry("Crafting", "Forge of Potential speed", out enabled), "forge config bound");
            aaaCrafting = Assembly.LoadFrom(
                Path.Combine(profile, "BepInEx", "plugins", "Azumatt-AAA_Crafting", "AzuAntiArthriticCrafting.dll")
            );
        }

        internal void RegistersToggleConditionalAndServerControlled()
        {
            SyncedConfigEntry<bool>? synced = ConfigSync.ConfigData(enabled);
            Assert.That(
                synced != null && synced.SyncMode == ConfigSyncMode.Conditional && synced.IsServerControlled,
                "server owns the forge setting unless policy releases it"
            );
        }

        internal void ServerKeepsForgeInactive()
        {
            Reset();

            try
            {
                var messages = new List<string>();
                using var _ = LogScope.Capture();

                CompatibilityInstaller.Install(
                    guid => guid == Mods.AaaCrafting ? aaaCrafting : null,
                    messages.Add,
                    _ => { },
                    _ => { }
                );

                CompatibilityInstaller.Verify();
                Assert.That(
                    !Installed()
                        && messages.Exists(message => message.StartsWith("Crafting.ForgeOfPotential: client-only")),
                    "dedicated role has no forge hook"
                );
            }
            finally
            {
                Reset();
            }
        }

        internal void UsesAaaDurationAtEveryLevel(AaaCraftingFixture aaa)
        {
            Install(aaaCrafting);
            Func<InventoryGui, int, float> timer = Timer();
            InventoryGui gui = Gui();
            foreach (int level in new[] { 0, 1, 5, 10 })
            {
                Assert.That(timer(gui, level) == 0.25f, "forge uses configured seconds at item level " + level);
            }

            aaa.Duration.Value = 3f;
            Assert.That(timer(gui, 5) == 3f, "changed duration takes effect without reinstalling");
            aaa.Set(false);
            Assert.That(timer(gui, 5) == 13f, "AAA override off retains vanilla base plus level duration");
            Assert.That(
                gui.m_upgraderDuration == 8f && gui.m_upgraderDurationPerLevel == 1f,
                "GUI timing fields remain unchanged"
            );
        }

        internal void Reset()
        {
            new Harmony(ForeignOwner).UnpatchSelf();
            ForgeSpeedPatch.Group.Reset();
            enabled.Value = true;
        }

        internal void RewritePreservesOutsideInstructions()
        {
            Install(aaaCrafting);
            List<CodeInstruction> original = PatchProcessor.GetOriginalInstructions(Target);
            List<CodeInstruction> result = Rewrite(original);
            MethodInfo duration = AccessTools.Method(typeof(ForgeSpeedPatch), "Duration");
            Assert.That(result.Count == original.Count, "no instructions added or removed");
            int changes = 0;
            for (int i = 0; i < original.Count; i++)
            {
                Assert.That(
                    original[i].labels.SequenceEqual(result[i].labels)
                        && original[i].blocks.SequenceEqual(result[i].blocks),
                    "branch and exception targets retained"
                );

                if (original[i].opcode == result[i].opcode && Equals(original[i].operand, result[i].operand))
                    continue;

                changes++;
                Assert.That(original[i].opcode == OpCodes.Add && result[i].Calls(duration), "only forge sum replaced");
            }

            Assert.That(
                changes == 1,
                "normal and batch durations, skill scaling, progress and completion retain their instructions"
            );
        }

        internal void ToggleChangesDurationWithoutReinstall()
        {
            enabled.Value = false;
            Install(aaaCrafting);
            Func<InventoryGui, int, float> timer = Timer();
            InventoryGui gui = Gui();
            Assert.That(
                Installed() && timer(gui, 5) == 13f,
                "disabled setting retains vanilla timing with AAA override on"
            );
            enabled.Value = true;
            Assert.That(timer(gui, 5) == 0.25f, "a later enabled value applies immediately");
            enabled.Value = false;
            Assert.That(timer(gui, 5) == 13f, "a later disabled value restores vanilla timing");
        }

        internal void RejectsUnauditedAaaWithoutHooks()
        {
            var errors = new List<string>();
            using var _ = LogScope.Capture();
            CompatibilityInstaller.Install(
                guid => guid == Mods.AaaCrafting ? typeof(ForgeSpeedTests).Assembly : null,
                _ => { },
                _ => { },
                errors.Add
            );
            Assert.That(
                !Installed() && errors.Exists(message => message.StartsWith("Crafting.ForgeOfPotential: NOT APPLIED")),
                "unsupported build visibly rejected"
            );
        }

        internal void IlMismatchRollsBackOwnGroup()
        {
            var errors = new List<string>();
            using var _ = LogScope.Capture();
            new Harmony(ForeignOwner).Patch(
                Target,
                prefix: new HarmonyMethod(AccessTools.Method(typeof(ForgeSpeedTests), nameof(OtherPrefix)))
            );
            CompatibilityInstaller.Install(
                guid => guid == Mods.AaaCrafting ? aaaCrafting : null,
                _ => { },
                _ => { },
                errors.Add
            );
            List<CodeInstruction> original = PatchProcessor.GetOriginalInstructions(Target);
            foreach (bool duplicate in new[] { false, true })
            {
                var changed = original.Select(instruction => new CodeInstruction(instruction)).ToList();

                int index = changed.FindIndex(instruction =>
                    instruction.LoadsField(AccessTools.Field(typeof(InventoryGui), "m_upgraderDuration"))
                );

                if (duplicate)
                    changed.Insert(index, new CodeInstruction(changed[index]));
                else
                    changed.RemoveAt(index);

                List<CodeInstruction> rejected = Rewrite(changed);
                Assert.That(
                    changed.Count == rejected.Count
                        && changed
                            .Zip(rejected, (a, b) => a.opcode == b.opcode && Equals(a.operand, b.operand))
                            .All(same => same),
                    "changed timer IL retained"
                );
            }

            CompatibilityInstaller.Verify();
            Assert.That(
                !Installed() && Harmony.GetPatchInfo(Target)!.Owners.Contains(ForeignOwner),
                "foreign hook survives rollback"
            );
            Assert.That(
                errors.Exists(message => message.StartsWith("Crafting.ForgeOfPotential: NOT APPLIED")),
                "failed verification is visible"
            );
        }

        internal void LaterPatchBreakingTimerReportsLoss()
        {
            var errors = new List<string>();
            using var _ = LogScope.Capture();
            CompatibilityInstaller.Install(
                guid => guid == Mods.AaaCrafting ? aaaCrafting : null,
                _ => { },
                _ => { },
                errors.Add
            );
            CompatibilityInstaller.Verify();
            Assert.That(errors.Count == 0 && Installed(), "forge applied before the later patch");

            new Harmony(ForeignOwner).Patch(
                Target,
                transpiler: new HarmonyMethod(AccessTools.Method(typeof(ForgeSpeedTests), nameof(SplitSum)))
                {
                    priority = Priority.First,
                }
            );

            Assert.That(
                errors.Exists(message => message.StartsWith("Crafting.ForgeOfPotential: NO LONGER APPLIED")),
                "lost rewrite is visible"
            );
            Assert.That(
                !PatchProcessor
                    .GetCurrentInstructions(Target)
                    .Exists(instruction => instruction.Calls(AccessTools.Method(typeof(ForgeSpeedPatch), "Duration"))),
                "vanilla timer sum retained"
            );
        }
    }

    // Drops a nop right in the middle of the duration sum to simulate another mod editing it
    private static IEnumerable<CodeInstruction> SplitSum(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();

        int index = code.FindIndex(instruction =>
            instruction.LoadsField(AccessTools.Field(typeof(InventoryGui), "m_upgraderDuration"))
        );

        code.Insert(index + 1, new CodeInstruction(OpCodes.Nop));
        return code;
    }

    private static void Install(Assembly aaaCrafting)
    {
        using var _ = LogScope.Capture();
        CompatibilityInstaller.Install(
            guid => guid == Mods.AaaCrafting ? aaaCrafting : null,
            _ => { },
            _ => { },
            error => throw new Exception(error)
        );
        CompatibilityInstaller.Verify();
    }

    private static InventoryGui Gui()
    {
        var gui = (InventoryGui)FormatterServices.GetUninitializedObject(typeof(InventoryGui));
        gui.m_upgraderDuration = 8f;
        gui.m_upgraderDurationPerLevel = 1f;
        return gui;
    }

    private static bool Installed() => Harmony.GetPatchInfo(Target)?.Owners.Contains(Owner) == true;

    private static void OtherPrefix() { }

    private static List<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> code) =>
        (ForgeSpeedPatch.Rewrite(code, Target)).ToList();

    // Pulls out just the patched timer math so we can run it without the rest of InventoryGui
    private static Func<InventoryGui, int, float> Timer()
    {
        List<CodeInstruction> code = PatchProcessor.GetCurrentInstructions(Target);

        int start =
            code.FindIndex(instruction =>
                instruction.LoadsField(AccessTools.Field(typeof(InventoryGui), "m_upgraderDuration"))
            ) - 1;

        Assert.That(start >= 0, "upgrader timer exists");

        var method = new DynamicMethod(
            "ForgeTimer",
            typeof(float),
            [typeof(InventoryGui), typeof(int)],
            typeof(ForgeSpeedTests),
            true
        );

        ILGenerator il = method.GetILGenerator();
        foreach (CodeInstruction instruction in code.Skip(start).Take(8))
        {
            if (instruction.opcode == OpCodes.Ldloc_2)
                il.Emit(OpCodes.Ldarg_1);
            else if (instruction.operand is FieldInfo field)
                il.Emit(instruction.opcode, field);
            else if (instruction.operand is MethodInfo call)
                il.Emit(instruction.opcode, call);
            else
                il.Emit(instruction.opcode);
        }

        il.Emit(OpCodes.Ret);
        return (Func<InventoryGui, int, float>)method.CreateDelegate(typeof(Func<InventoryGui, int, float>));
    }
}
