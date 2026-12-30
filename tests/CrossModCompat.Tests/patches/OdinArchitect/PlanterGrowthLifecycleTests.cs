using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class PlanterGrowthLifecycleTests
{
    private const string Odin = "Raelaziel.OdinArchitect";
    private const string Fixture = "CrossModCompat.Tests.PlanterLifecycle";
    private const string MiddleOwner = "CrossModCompat.Tests.PlanterMiddle";
    private static readonly NativeFakes native = new();
    private static Transform transform = null!;
    private static bool unrestricted;
    private static bool throwCheck;
    private static (Heightmap.Biome Biome, bool Heat, bool Cold) during;

    [TestCase(true)]
    [TestCase(false)]
    public void RestoresPlantLimitsWithEitherModLoadOrder(bool impactFirst)
    {
        using var scenario = new Scenario(impactFirst);
        scenario.Install();
        Plant plant = scenario.Plant();
        plant.UpdateHealth(1);

        Assert.That(during.Heat && during.Cold, "the farming bonus must apply during the health check");
        Assert.That(
            plant.m_biome == Heightmap.Biome.Meadows && !plant.m_tolerateHeat && !plant.m_tolerateCold,
            "the health check must restore the plant's original growth limits"
        );

        unrestricted = false;
        plant.UpdateHealth(1);
        Assert.That(!during.Heat && !during.Cold, "turning off the farming bonus must restore weather limits");
    }

    [TestCase(true, -1)]
    [TestCase(false, 895)]
    public void KeepsOriginalBiomeMaskAndPatchOwner(bool impactFirst, int expectedBiome)
    {
        using var scenario = new Scenario(impactFirst);
        scenario.Install();
        Plant plant = scenario.Plant();
        plant.m_biome = (Heightmap.Biome)128;
        plant.UpdateHealth(1);

        Assert.That((int)during.Biome, Is.EqualTo(expectedBiome));
        Assert.That((int)plant.m_biome, Is.EqualTo(128));
        Assert.That(
            Harmony
                .GetPatchInfo(scenario.Target)
                .Prefixes.Count(p => p.PatchMethod == scenario.OdinPrefix && p.owner == Odin),
            Is.EqualTo(1)
        );
    }

    [Test]
    public void RestoresLimitsWhenTheHealthCheckThrows()
    {
        using var scenario = new Scenario(impactFirst: true);
        scenario.Install();
        Plant plant = scenario.Plant();
        throwCheck = true;

        Assert.Throws<InvalidOperationException>(() => plant.UpdateHealth(1));
        Assert.That(plant.m_biome, Is.EqualTo(Heightmap.Biome.Meadows));
        Assert.That(plant.m_tolerateHeat, Is.False);
        Assert.That(plant.m_tolerateCold, Is.False);
    }

    [Test]
    public void StaysOffWhenTheInterveningPrefixIsRemoved()
    {
        using var scenario = new Scenario(impactFirst: true);
        scenario.Install();
        var middle = new Harmony(MiddleOwner);
        try
        {
            middle.Patch(
                scenario.Target,
                prefix: new HarmonyMethod(AccessTools.Method(typeof(PlanterGrowthLifecycleTests), nameof(Middle)))
                {
                    after = [Mods.ImpactfulSkills],
                    before = [Odin],
                }
            );

            Assert.That(
                scenario.Errors.Exists(message => message.Contains("Planting.PlanterGrowth: NO LONGER APPLIED")),
                Is.True
            );
            middle.Unpatch(scenario.Target, HarmonyPatchType.All, MiddleOwner);

            Plant plant = scenario.Plant();
            plant.UpdateHealth(1);
            Assert.That((int)plant.m_biome, Is.EqualTo(895));
            Assert.That(plant.m_tolerateHeat, Is.True);
            Assert.That(plant.m_tolerateCold, Is.True);
        }
        finally
        {
            middle.Unpatch(scenario.Target, HarmonyPatchType.All, MiddleOwner);
        }
    }

    private sealed class Scenario : IDisposable
    {
        private readonly Harmony fixture = new Harmony(Fixture);
        private readonly Harmony odinHarmony = new Harmony(Odin);
        private readonly Harmony impactHarmony = new Harmony(Mods.ImpactfulSkills);
        private readonly Assembly odin;
        private readonly Assembly impact;
        private readonly FieldInfo ignoreBiome;
        private readonly FieldInfo ignoreWeather;
        private readonly object oldBiome;
        private readonly object oldWeather;
        private readonly MethodInfo odinFinalizer;
        private readonly MethodInfo impactPrefix;
        private readonly MethodInfo impactPostfix;

        internal Scenario(bool impactFirst)
        {
            odin = Program.LoadOrIgnore("OdinArchitect.dll");
            impact = Program.LoadOrIgnore("ImpactfulSkills.dll");
            Type odinHook = odin.GetType("OdinArchitect.PlantUpdateHealthPatch", true)!;
            Type config = odin.GetType("OdinArchitect.PlanterConfig", true)!;
            Type soil = odin.GetType("OdinArchitect.PlanterSoil", true)!;
            Type impactHook = impact.GetType("ImpactfulSkills.patches.PlantBiome+PlantsGrowInAnyBiome", true)!;
            Type impactBiome = impact.GetType("ImpactfulSkills.patches.PlantBiome", true)!;
            Target = AccessTools.Method(typeof(Plant), "UpdateHealth");
            OdinPrefix = AccessTools.Method(odinHook, "Prefix");
            odinFinalizer = AccessTools.Method(odinHook, "Finalizer");
            impactPrefix = AccessTools.Method(impactHook, "Prefix");
            impactPostfix = AccessTools.Method(impactHook, "Postfix");
            ignoreBiome = AccessTools.Field(config, "IgnoreBiome");
            ignoreWeather = AccessTools.Field(config, "IgnoreWeather");
            oldBiome = ignoreBiome.GetValue(null);
            oldWeather = ignoreWeather.GetValue(null);

            var settings = new ConfigFile(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/planter-lifecycle.cfg"),
                false
            )
            {
                SaveOnConfigSet = false,
            };

            ignoreBiome.SetValue(null, settings.Bind("planter", "biome", true));
            ignoreWeather.SetValue(null, settings.Bind("planter", "weather", false));
            unrestricted = true;
            throwCheck = false;
            transform = native.Fake<Transform>();
            fixture.Patch(
                AccessTools.PropertyGetter(typeof(Component), "transform"),
                prefix: Hook(nameof(TransformOf))
            );
            fixture.Patch(AccessTools.PropertyGetter(typeof(Transform), "position"), prefix: Hook(nameof(PositionOf)));
            fixture.Patch(AccessTools.Method(soil, "IsOverSoil"), prefix: Hook(nameof(OnSoil)));
            fixture.Patch(AccessTools.Method(impactBiome, "IsBiomeUnrestricted"), prefix: Hook(nameof(Unrestricted)));

            fixture.Patch(
                Target,
                prefix: new HarmonyMethod(AccessTools.Method(typeof(PlanterGrowthLifecycleTests), nameof(Check)))
                {
                    priority = Priority.Last,
                }
            );

            if (impactFirst)
                PatchImpact();

            odinHarmony.Patch(
                Target,
                prefix: new HarmonyMethod(OdinPrefix),
                finalizer: new HarmonyMethod(odinFinalizer)
            );

            if (!impactFirst)
                PatchImpact();
        }

        internal MethodInfo Target { get; }
        internal MethodInfo OdinPrefix { get; }
        internal List<string> Errors { get; } = [];

        private void PatchImpact() =>
            impactHarmony.Patch(
                Target,
                prefix: new HarmonyMethod(impactPrefix),
                postfix: new HarmonyMethod(impactPostfix)
            );

        internal void Install()
        {
            var mods = new Dictionary<string, Assembly> { [Odin] = odin, [Mods.ImpactfulSkills] = impact };
            CompatibilityInstaller.Install(
                guid => mods.TryGetValue(guid, out Assembly? mod) ? mod : null,
                _ => { },
                _ => { },
                Errors.Add
            );
            CompatibilityInstaller.Verify();
            Assert.That(Errors.Exists(message => message.Contains("Planting.PlanterGrowth: NOT APPLIED")), Is.False);
        }

        internal Plant Plant()
        {
            Plant plant = native.Fake<Plant>();
            plant.m_biome = Heightmap.Biome.Meadows;
            return plant;
        }

        public void Dispose()
        {
            Program.ResetGroups();
            fixture.UnpatchSelf();
            odinHarmony.Unpatch(Target, HarmonyPatchType.All, Odin);
            impactHarmony.Unpatch(Target, HarmonyPatchType.All, Mods.ImpactfulSkills);
            ignoreBiome.SetValue(null, oldBiome);
            ignoreWeather.SetValue(null, oldWeather);
            native.Dispose();
        }
    }

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(PlanterGrowthLifecycleTests), name));

    private static bool TransformOf(ref Transform __result)
    {
        __result = transform;
        return false;
    }

    private static bool PositionOf(ref Vector3 __result)
    {
        __result = Vector3.zero;
        return false;
    }

    private static bool OnSoil(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool Unrestricted(ref bool __result)
    {
        __result = unrestricted;
        return false;
    }

    private static void Middle() { }

    private static void Check(Plant __instance)
    {
        during = (__instance.m_biome, __instance.m_tolerateHeat, __instance.m_tolerateCold);

        if (throwCheck)
            throw new InvalidOperationException("health check failed");
    }
}
