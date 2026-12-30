using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class PathEffectsAndCartTests
{
    private const string Fixture = "CrossModCompat.Tests.UsefulPaths";
    private static readonly NativeFakes native = new();
    private static readonly HashSet<SEMan> attached = [];
    private static readonly HashSet<Character> players = [];
    private static readonly HashSet<Character> tames = [];
    private static StatusEffect effect = null!;
    private static Character cartOwner = null!;
    private static float captured;
    private UsefulPathsLab? lab;
    private Player? previousPlayer;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string? path = Program.FindPlugin("UsefulPaths.dll");

        if (path == null)
            return;

        lab = new UsefulPathsLab(path);
        previousPlayer = Player.m_localPlayer;
        lab.Open();
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        new Harmony(Fixture).UnpatchSelf();

        if (lab != null)
            Player.m_localPlayer = previousPlayer!;

        native.Dispose();
    }

    [SetUp]
    public void SetUp() => ResetCase();

    [TearDown]
    public void TearDown() => ResetCase();

    [Test]
    public void RejectsMissingUsefulPathsHook()
    {
        UsefulPathsLab lab = RequireLab();
        var errors = new List<string>();
        lab.Install(null, errors);
        Assert.That(
            errors.Exists(message => message.Contains("UsefulPaths.Effects: NOT APPLIED")),
            "a missing UsefulPaths registration must be reported"
        );
        Assert.That(
            !Harmony.HasAnyPatches("CrossModCompat.UsefulPaths.Effects"),
            "a missing UsefulPaths registration must roll back the timer rewrite"
        );
    }

    [Test]
    public void RejectsUnauditedUsefulPathsBuild()
    {
        var errors = new List<string>();
        CompatibilityInstaller.Install(
            guid => guid == Mods.UsefulPaths ? typeof(PathEffectsAndCartTests).Assembly : null,
            _ => { },
            _ => { },
            errors.Add
        );
        CompatibilityInstaller.Verify();
        Assert.That(
            errors.Exists(message =>
                message.Contains("UsefulPaths.Effects: NOT APPLIED") && message.Contains("build changed")
            ),
            "an unaudited UsefulPaths build must be rejected by the build guard"
        );
        Assert.That(
            !Harmony.HasAnyPatches("CrossModCompat.UsefulPaths.Effects"),
            "an unaudited UsefulPaths build must not install the timer rewrite"
        );
    }

    [Test]
    public void EffectsAttachAndClearIndependently()
    {
        UsefulPathsLab lab = RequireLab();
        new Harmony(Mods.UsefulPaths).Patch(lab.tick, postfix: new HarmonyMethod(lab.usefulPathsTick));
        lab.Install(null);

        Character player = Actor(),
            enemy = Actor(),
            tame = Actor();

        players.Add(player);
        tames.Add(tame);

        for (int i = 0; i < 4; i++)
        {
            Tick(lab.tick, player);
            Tick(lab.tick, enemy);
        }

        Assert.That(
            attached.Contains(player.GetSEMan()),
            "player effect must attach even when an enemy ticks between player updates"
        );
        Assert.That(!attached.Contains(enemy.GetSEMan()), "an untamed creature must not gain the effect");
        SetValue(lab.allowTames, lab.on);

        for (int i = 0; i < 4; i++)
        {
            Tick(lab.tick, tame);
            Tick(lab.tick, enemy);
        }

        Assert.That(attached.Contains(tame.GetSEMan()), "enabled tame must gain its own effect");
        SetValue(lab.enabled, lab.off);

        for (int i = 0; i < 4; i++)
        {
            Tick(lab.tick, player);
            Tick(lab.tick, enemy);
            Tick(lab.tick, tame);
        }

        Assert.That(
            !attached.Contains(player.GetSEMan()) && !attached.Contains(tame.GetSEMan()),
            "disabling the mod must clear each affected character's effect"
        );
    }

    [Test]
    public void CartRetainsHaulingEitherOrder()
    {
        UsefulPathsLab lab = RequireLab();
        Vagon cart = native.Fake<Vagon>();
        AccessTools.Field(typeof(Vagon), "m_attachedObject").SetValue(cart, native.Fake<GameObject>());
        AccessTools.Field(typeof(Vagon), "m_baseMass").SetValue(cart, 20f);
        AccessTools
            .Field(typeof(Character), "m_seman")
            .SetValue(cartOwner, FormatterServices.GetUninitializedObject(typeof(SEMan)));
        attached.Add(cartOwner.GetSEMan());

        foreach (bool impactFirst in new[] { true, false })
        {
            PathEffectsAndCartPatch.Cart.Reset();
            new Harmony(Mods.UsefulPaths).Unpatch(lab.setMass, lab.usefulPathsCart);
            new Harmony(Mods.ImpactfulSkills).Unpatch(lab.setMass, lab.hauling);

            if (impactFirst)
                new Harmony(Mods.ImpactfulSkills).Patch(lab.setMass, prefix: new HarmonyMethod(lab.hauling));

            new Harmony(Mods.UsefulPaths).Patch(lab.setMass, prefix: new HarmonyMethod(lab.usefulPathsCart));

            if (!impactFirst)
                new Harmony(Mods.ImpactfulSkills).Patch(lab.setMass, prefix: new HarmonyMethod(lab.hauling));

            lab.Install(lab.impact);
            lab.values[lab.paved] = lab.config.Bind("fixture", "neutral " + impactFirst, 1f);
            lab.setMass.Invoke(cart, [20f]);
            Near(captured, 5f, "neutral path and 75% Hauling on an empty cart");
            lab.values[lab.paved] = lab.config.Bind("fixture", "heavy " + impactFirst, 2f);
            lab.setMass.Invoke(cart, [30f]);
            Near(captured, 15f, "path multiplier applies before Hauling on a loaded cart");
        }
    }

    [Test]
    public void ReturnsToUsefulPathsAfterTimerChange()
    {
        UsefulPathsLab lab = RequireLab();
        new Harmony(Mods.UsefulPaths).Patch(lab.tick, postfix: new HarmonyMethod(lab.usefulPathsTick));
        var errors = new List<string>();
        lab.Install(null, errors);
        var other = new Harmony(Fixture + ".ChangedTimer");
        try
        {
            other.Patch(
                lab.usefulPathsTick,
                transpiler: new HarmonyMethod(
                    AccessTools.Method(typeof(PathEffectsAndCartTests), nameof(InsertTimerNop))
                )
                {
                    priority = Priority.First,
                }
            );

            Assert.That(
                errors.Exists(message => message.Contains("UsefulPaths.Effects: NO LONGER APPLIED")),
                "a changed timer must report the lost rewrite"
            );

            Character player = Actor(),
                enemy = Actor();

            players.Add(player);

            for (int i = 0; i < 4; i++)
            {
                Tick(lab.tick, player);
                Tick(lab.tick, enemy);
            }

            Assert.That(
                !attached.Contains(player.GetSEMan()),
                "the unchanged UsefulPaths timer must remain in control after rejection"
            );
        }
        finally
        {
            other.UnpatchSelf();
        }

        Character restored = Actor(),
            otherEnemy = Actor();

        players.Add(restored);

        for (int i = 0; i < 4; i++)
        {
            Tick(lab.tick, restored);
            Tick(lab.tick, otherEnemy);
        }

        Assert.That(
            attached.Contains(restored.GetSEMan()),
            "the timer rewrite must work after the competing patch is removed"
        );
    }

    private UsefulPathsLab RequireLab()
    {
        if (lab == null)
            Assert.Ignore("UsefulPaths.dll is not installed in PROFILE_PATH.");

        return lab!;
    }

    private void ResetCase()
    {
        PathEffectsAndCartPatch.Effects.Reset();
        PathEffectsAndCartPatch.Cart.Reset();
        attached.Clear();
        players.Clear();
        tames.Clear();

        if (lab == null)
            return;

        new Harmony(Mods.UsefulPaths).Unpatch(lab.tick, lab.usefulPathsTick);
        new Harmony(Mods.UsefulPaths).Unpatch(lab.setMass, lab.usefulPathsCart);
        new Harmony(Mods.ImpactfulSkills).Unpatch(lab.setMass, lab.hauling);
        SetValue(lab.enabled, lab.on);
        SetValue(lab.allowTames, lab.off);
        AccessTools.Field(lab.timerPatch, "m_timer").SetValue(null, 0f);
    }

    private sealed class UsefulPathsLab
    {
        internal readonly Assembly usefulPaths;
        internal readonly Assembly impact;
        internal readonly Type timerPatch;
        internal readonly Type effectType;
        internal readonly MethodInfo tick;
        internal readonly MethodInfo setMass;
        internal readonly MethodInfo usefulPathsTick;
        internal readonly MethodInfo usefulPathsCart;
        internal readonly MethodInfo hauling;
        internal readonly Harmony fixture;
        internal readonly ConfigFile config;
        internal readonly object on;
        internal readonly object off;
        internal readonly object enabled;
        internal readonly object allowTames;
        internal readonly System.Collections.IDictionary values;
        internal readonly object paved;

        internal UsefulPathsLab(string path)
        {
            usefulPaths = Assembly.LoadFrom(path);
            impact = Assembly.LoadFrom(Program.FindPlugin("ImpactfulSkills.dll")!);
            Type plugin = usefulPaths.GetType("UsefulPaths.UsefulPathsPlugin", true)!;
            Type toggle = usefulPaths.GetType("UsefulPaths.Toggle", true)!;
            Type manager = usefulPaths.GetType("UsefulPaths.Managers.UsefulPaths", true)!;
            timerPatch = usefulPaths.GetType(
                "UsefulPaths.Managers.UsefulPaths+Character_CustomFixedUpdate_Patch",
                true
            )!;
            Type cartPatch = usefulPaths.GetType("UsefulPaths.Managers.UsefulPaths+Vagon_SetMass_Patch", true)!;
            Type haulingPatch = impact.GetType("ImpactfulSkills.patches.Hauling+VagonMassPatch", true)!;
            Type settings = impact.GetType("ImpactfulSkills.ValConfig", true)!;
            effectType = usefulPaths.GetType("UsefulPaths.Managers.AirJordan", true)!;
            Type groundType = usefulPaths.GetType("UsefulPaths.Managers.GroundTypes", true)!;
            tick = AccessTools.Method(typeof(Character), "CustomFixedUpdate", [typeof(float)]);
            setMass = AccessTools.Method(typeof(Vagon), "SetMass", [typeof(float)]);
            usefulPathsTick = AccessTools.Method(timerPatch, "Postfix");
            usefulPathsCart = AccessTools.Method(cartPatch, "Prefix");
            hauling = AccessTools.Method(haulingPatch, "Prefix");
            fixture = new Harmony(Fixture);

            config = new ConfigFile(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/usefulpaths-unsaved.cfg"),
                false
            )
            {
                SaveOnConfigSet = false,
            };

            on = Enum.Parse(toggle, "On");
            off = Enum.Parse(toggle, "Off");
            enabled = ToggleSetting.Bind(config, toggle, "fixture", "enabled", (int)on);
            allowTames = ToggleSetting.Bind(config, toggle, "fixture", "tames", (int)off);
            AccessTools.Field(plugin, "m_enabled").SetValue(null, enabled);
            AccessTools.Field(plugin, "m_applyToCreatures").SetValue(null, allowTames);
            AccessTools.Field(plugin, "m_update").SetValue(null, config.Bind("fixture", "interval", 1f));
            AccessTools.Field(manager, "hash").SetValue(null, 78630);
            AccessTools.Field(settings, "EnableHauling").SetValue(null, config.Bind("fixture", "hauling", true));
            AccessTools
                .Field(settings, "EnableHaulingCartMassReduction")
                .SetValue(null, config.Bind("fixture", "cart", true));
            AccessTools
                .Field(settings, "HaulingCartMassReduction")
                .SetValue(null, config.Bind("fixture", "reduction", 0.75f));
            AccessTools
                .Field(settings, "HaulingBonusesPastLevel100")
                .SetValue(null, config.Bind("fixture", "beyond100", false));
            values = (System.Collections.IDictionary)AccessTools.Field(plugin, "m_vagonMass").GetValue(null);
            paved = Enum.Parse(groundType, "Paved");
            values[paved] = config.Bind("fixture", "path mass", 1f);
        }

        internal void Open()
        {
            fixture.Patch(tick, prefix: Hook(nameof(Skip)));
            fixture.Patch(AccessTools.Method(typeof(Character), "IsPlayer"), prefix: Hook(nameof(IsPlayer)));
            fixture.Patch(
                AccessTools.Method(typeof(Character), "IsTamed", Type.EmptyTypes),
                prefix: Hook(nameof(IsTamed))
            );
            fixture.Patch(
                AccessTools.Method(typeof(SEMan), "HaveStatusEffect", [typeof(int)]),
                prefix: Hook(nameof(HaveEffect))
            );
            fixture.Patch(
                AccessTools.Method(
                    typeof(SEMan),
                    "AddStatusEffect",
                    [typeof(int), typeof(bool), typeof(int), typeof(float), typeof(short)]
                ),
                prefix: Hook(nameof(AddEffect))
            );
            fixture.Patch(
                AccessTools.Method(typeof(SEMan), "RemoveStatusEffect", [typeof(int), typeof(bool)]),
                prefix: Hook(nameof(RemoveEffect))
            );
            fixture.Patch(
                AccessTools.Method(typeof(SEMan), "GetStatusEffect", [typeof(int)]),
                prefix: Hook(nameof(GetEffect))
            );
            fixture.Patch(
                AccessTools.Method(typeof(Player), "GetSkillFactor", [typeof(Skills.SkillType)]),
                prefix: Hook(nameof(SkillFactor))
            );

            MethodInfo tryComponent = typeof(GameObject)
                .GetMethods()
                .Single(m => m.Name == "TryGetComponent" && m.IsGenericMethodDefinition);

            fixture.Patch(tryComponent.MakeGenericMethod(typeof(Character)), prefix: Hook(nameof(TryCharacter)));

            fixture.Patch(
                setMass,
                prefix: new HarmonyMethod(AccessTools.Method(typeof(PathEffectsAndCartTests), nameof(CaptureMass)))
                {
                    priority = Priority.Last,
                }
            );

            effect = (StatusEffect)native.Fake(effectType);
            cartOwner = native.Fake<Character>();
            Player.m_localPlayer = native.Fake<Player>();
            AccessTools.Field(effectType, "m_terrain").SetValue(effect, paved);
        }

        internal void Install(Assembly? other, List<string>? errors = null)
        {
            CompatibilityInstaller.Install(
                guid =>
                    guid switch
                    {
                        Mods.UsefulPaths => usefulPaths,
                        Mods.ImpactfulSkills => other,
                        _ => null,
                    },
                _ => { },
                _ => { },
                message => errors?.Add(message)
            );

            CompatibilityInstaller.Verify();
        }
    }

    private static Character Actor()
    {
        Character character = native.Fake<Character>();
        AccessTools
            .Field(typeof(Character), "m_seman")
            .SetValue(character, FormatterServices.GetUninitializedObject(typeof(SEMan)));
        return character;
    }

    private static void Tick(MethodInfo method, Character character) => method.Invoke(character, [0.5f]);

    private static bool Skip() => false;

    private static bool IsPlayer(Character __instance, ref bool __result)
    {
        __result = players.Contains(__instance);
        return false;
    }

    private static bool IsTamed(Character __instance, ref bool __result)
    {
        __result = tames.Contains(__instance);
        return false;
    }

    private static bool HaveEffect(SEMan __instance, ref bool __result)
    {
        __result = attached.Contains(__instance);
        return false;
    }

    private static bool AddEffect(SEMan __instance, ref StatusEffect __result)
    {
        attached.Add(__instance);
        __result = effect;
        return false;
    }

    private static bool RemoveEffect(SEMan __instance, ref bool __result)
    {
        __result = attached.Remove(__instance);
        return false;
    }

    private static bool GetEffect(SEMan __instance, ref StatusEffect __result)
    {
        __result = attached.Contains(__instance) ? effect : null!;
        return false;
    }

    private static bool SkillFactor(ref float __result)
    {
        __result = 1f;
        return false;
    }

    private static bool TryCharacter(ref Character component, ref bool __result)
    {
        component = cartOwner;
        __result = true;
        return false;
    }

    private static bool CaptureMass(float mass)
    {
        captured = mass;
        return false;
    }

    private static IEnumerable<CodeInstruction> InsertTimerNop(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();

        int[] sites = code.Select((instruction, index) => new { instruction, index })
            .Where(item =>
                item.instruction.opcode == OpCodes.Ldsfld
                && item.instruction.operand is FieldInfo field
                && field.Name == "m_timer"
            )
            .Select(item => item.index)
            .ToArray();

        Assert.That(sites.Length == 2, "the competing transpiler needs the audited UsefulPaths timer");
        code.Insert(sites[0] + 1, new CodeInstruction(OpCodes.Nop));
        return code;
    }

    private static void SetValue(object entry, object value) =>
        entry.GetType().GetProperty("Value")!.SetValue(entry, value);

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(PathEffectsAndCartTests), name));

    private static void Near(float value, float expected, string message) =>
        Assert.That(Math.Abs(value - expected) < 0.0001f, $"{message}: {value} != {expected}");
}
