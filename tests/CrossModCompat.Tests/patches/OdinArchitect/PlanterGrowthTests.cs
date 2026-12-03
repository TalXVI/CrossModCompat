using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

[TestFixture]
public sealed class PlanterGrowthTests
{
    private const string Odin = "Raelaziel.OdinArchitect";
    private const string Fixture = "CrossModCompat.Tests.PlanterGrowth";
    private static readonly List<IntPtr> pointers = [];
    private static Transform transform = null!;
    private static bool unrestricted;
    private static (Heightmap.Biome Biome, bool Heat, bool Cold) during;

    [Test]
    public void RestoresPlantLimitsWithEitherModLoadOrder()
    {
        Assembly? odin = Load("OdinArchitect.dll");
        Assembly? impact = Load("ImpactfulSkills.dll");
        if (odin == null || impact == null)
            Assert.Ignore("OdinArchitect.dll or ImpactfulSkills.dll is not installed in PROFILE_PATH.");

        Type odinHook = odin!.GetType("OdinArchitect.PlantUpdateHealthPatch", true)!;
        Type soil = odin.GetType("OdinArchitect.PlanterSoil", true)!;
        Type config = odin.GetType("OdinArchitect.PlanterConfig", true)!;
        Type impactHook = impact!.GetType("ImpactfulSkills.patches.PlantBiome+PlantsGrowInAnyBiome", true)!;
        Type impactBiome = impact.GetType("ImpactfulSkills.patches.PlantBiome", true)!;
        MethodInfo target = AccessTools.Method(typeof(Plant), "UpdateHealth");
        MethodInfo odinPrefix = AccessTools.Method(odinHook, "Prefix");
        MethodInfo odinFinalizer = AccessTools.Method(odinHook, "Finalizer");
        MethodInfo impactPrefix = AccessTools.Method(impactHook, "Prefix");
        MethodInfo impactPostfix = AccessTools.Method(impactHook, "Postfix");
        FieldInfo ignoreBiome = AccessTools.Field(config, "IgnoreBiome");
        FieldInfo ignoreWeather = AccessTools.Field(config, "IgnoreWeather");
        object oldBiome = ignoreBiome.GetValue(null);
        object oldWeather = ignoreWeather.GetValue(null);

        var settings = new ConfigFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/planter.cfg"), false)
        {
            SaveOnConfigSet = false,
        };

        var fixture = new Harmony(Fixture);
        var odinHarmony = new Harmony(Odin);
        var impactHarmony = new Harmony(Mods.ImpactfulSkills);
        try
        {
            ignoreBiome.SetValue(null, settings.Bind("planter", "biome", true));
            ignoreWeather.SetValue(null, settings.Bind("planter", "weather", false));
            transform = Fake<Transform>();
            fixture.Patch(
                AccessTools.PropertyGetter(typeof(Component), "transform"),
                prefix: Hook(nameof(TransformOf))
            );
            fixture.Patch(AccessTools.PropertyGetter(typeof(Transform), "position"), prefix: Hook(nameof(PositionOf)));
            fixture.Patch(AccessTools.Method(soil, "IsOverSoil"), prefix: Hook(nameof(OnSoil)));
            fixture.Patch(AccessTools.Method(impactBiome, "IsBiomeUnrestricted"), prefix: Hook(nameof(Unrestricted)));

            fixture.Patch(
                target,
                prefix: new HarmonyMethod(AccessTools.Method(typeof(PlanterGrowthTests), nameof(Capture)))
                {
                    priority = Priority.Last,
                }
            );

            foreach (bool impactFirst in new[] { true, false })
            {
                Program.ResetGroups();
                odinHarmony.Unpatch(target, HarmonyPatchType.All, Odin);
                impactHarmony.Unpatch(target, HarmonyPatchType.All, Mods.ImpactfulSkills);

                if (impactFirst)
                    impactHarmony.Patch(
                        target,
                        prefix: new HarmonyMethod(impactPrefix),
                        postfix: new HarmonyMethod(impactPostfix)
                    );

                odinHarmony.Patch(
                    target,
                    prefix: new HarmonyMethod(odinPrefix),
                    finalizer: new HarmonyMethod(odinFinalizer)
                );

                if (!impactFirst)
                    impactHarmony.Patch(
                        target,
                        prefix: new HarmonyMethod(impactPrefix),
                        postfix: new HarmonyMethod(impactPostfix)
                    );

                Install(odin, impact);

                CompatibilityInstaller.Verify();

                Plant plant = Fake<Plant>();
                plant.m_biome = Heightmap.Biome.Meadows;
                plant.m_tolerateHeat = false;
                plant.m_tolerateCold = false;
                unrestricted = true;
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
        }
        finally
        {
            Program.ResetGroups();
            fixture.UnpatchSelf();
            odinHarmony.Unpatch(target, HarmonyPatchType.All, Odin);
            impactHarmony.Unpatch(target, HarmonyPatchType.All, Mods.ImpactfulSkills);
            ignoreBiome.SetValue(null, oldBiome);
            ignoreWeather.SetValue(null, oldWeather);

            foreach (IntPtr pointer in pointers)
                Marshal.FreeHGlobal(pointer);

            pointers.Clear();
        }
    }

    [TestCase(true, -1)]
    [TestCase(false, 895)]
    public void KeepsOriginalBiomeMaskAndPatchOwner(bool impactFirst, int expectedBiome)
    {
        Assembly? odin = Load("OdinArchitect.dll");
        Assembly? impact = Load("ImpactfulSkills.dll");
        if (odin == null || impact == null)
            Assert.Ignore("OdinArchitect.dll or ImpactfulSkills.dll is not installed in PROFILE_PATH.");

        Type odinHook = odin!.GetType("OdinArchitect.PlantUpdateHealthPatch", true)!;
        Type soil = odin.GetType("OdinArchitect.PlanterSoil", true)!;
        Type config = odin.GetType("OdinArchitect.PlanterConfig", true)!;
        Type impactHook = impact!.GetType("ImpactfulSkills.patches.PlantBiome+PlantsGrowInAnyBiome", true)!;
        Type impactBiome = impact.GetType("ImpactfulSkills.patches.PlantBiome", true)!;
        MethodInfo target = AccessTools.Method(typeof(Plant), "UpdateHealth");
        MethodInfo odinPrefix = AccessTools.Method(odinHook, "Prefix");
        FieldInfo ignoreBiome = AccessTools.Field(config, "IgnoreBiome");
        FieldInfo ignoreWeather = AccessTools.Field(config, "IgnoreWeather");
        object oldBiome = ignoreBiome.GetValue(null);
        object oldWeather = ignoreWeather.GetValue(null);

        var settings = new ConfigFile(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/planter-mask.cfg"),
            false
        )
        {
            SaveOnConfigSet = false,
        };

        var fixture = new Harmony(Fixture);
        var odinHarmony = new Harmony(Odin);
        var impactHarmony = new Harmony(Mods.ImpactfulSkills);
        var prefix = new HarmonyMethod(AccessTools.Method(impactHook, "Prefix"));
        var postfix = new HarmonyMethod(AccessTools.Method(impactHook, "Postfix"));

        try
        {
            ignoreBiome.SetValue(null, settings.Bind("planter", "biome", true));
            ignoreWeather.SetValue(null, settings.Bind("planter", "weather", false));
            transform = Fake<Transform>();
            fixture.Patch(
                AccessTools.PropertyGetter(typeof(Component), "transform"),
                prefix: Hook(nameof(TransformOf))
            );
            fixture.Patch(AccessTools.PropertyGetter(typeof(Transform), "position"), prefix: Hook(nameof(PositionOf)));
            fixture.Patch(AccessTools.Method(soil, "IsOverSoil"), prefix: Hook(nameof(OnSoil)));
            fixture.Patch(AccessTools.Method(impactBiome, "IsBiomeUnrestricted"), prefix: Hook(nameof(Unrestricted)));

            fixture.Patch(
                target,
                prefix: new HarmonyMethod(AccessTools.Method(typeof(PlanterGrowthTests), nameof(Capture)))
                {
                    priority = Priority.Last,
                }
            );

            if (impactFirst)
                impactHarmony.Patch(target, prefix: prefix, postfix: postfix);

            odinHarmony.Patch(
                target,
                prefix: new HarmonyMethod(odinPrefix),
                finalizer: new HarmonyMethod(AccessTools.Method(odinHook, "Finalizer"))
            );

            if (!impactFirst)
                impactHarmony.Patch(target, prefix: prefix, postfix: postfix);

            Install(odin, impact);
            CompatibilityInstaller.Verify();
            unrestricted = true;
            Plant plant = Fake<Plant>();
            plant.m_biome = (Heightmap.Biome)128;
            plant.UpdateHealth(1);

            Assert.That((int)during.Biome, Is.EqualTo(expectedBiome));
            Assert.That((int)plant.m_biome, Is.EqualTo(128));
            Assert.That(
                Harmony.GetPatchInfo(target).Prefixes.Count(p => p.PatchMethod == odinPrefix && p.owner == Odin),
                Is.EqualTo(1)
            );
        }
        finally
        {
            Program.ResetGroups();
            fixture.UnpatchSelf();
            odinHarmony.Unpatch(target, HarmonyPatchType.All, Odin);
            impactHarmony.Unpatch(target, HarmonyPatchType.All, Mods.ImpactfulSkills);
            ignoreBiome.SetValue(null, oldBiome);
            ignoreWeather.SetValue(null, oldWeather);

            foreach (IntPtr pointer in pointers)
                Marshal.FreeHGlobal(pointer);

            pointers.Clear();
        }
    }

    private static void Install(Assembly odin, Assembly impact)
    {
        var mods = new Dictionary<string, Assembly> { [Odin] = odin, [Mods.ImpactfulSkills] = impact };

        CompatibilityInstaller.Install(
            guid => mods.TryGetValue(guid, out Assembly? mod) ? mod : null,
            _ => { },
            _ => { },
            _ => { }
        );
    }

    private static Assembly? Load(string name)
    {
        string? path = Directory
            .GetFiles(Path.Combine(Program.Profile, "BepInEx/plugins"), name, SearchOption.AllDirectories)
            .SingleOrDefault();

        return path == null ? null : Assembly.LoadFrom(path);
    }

    private static T Fake<T>()
        where T : Object
    {
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        IntPtr pointer = Marshal.AllocHGlobal(sizeof(long));
        pointers.Add(pointer);
        Marshal.WriteInt64(pointer, pointers.Count);
        AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(value, pointer);
        return value;
    }

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(PlanterGrowthTests), name));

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

    private static void Capture(Plant __instance) =>
        during = (__instance.m_biome, __instance.m_tolerateHeat, __instance.m_tolerateCold);
}
