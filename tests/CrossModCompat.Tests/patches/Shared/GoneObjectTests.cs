using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class GoneObjectTests
{
    private const string Fixture = "CrossModCompat.Tests.GoneObject";

    private static bool ran;

    private readonly Harmony fixture = new Harmony(Fixture);
    private Player? previousPlayer;
    private object? previousWeather;

    [SetUp]
    public void SetUp()
    {
        previousPlayer = Player.m_localPlayer;
        previousWeather = Weather.GetValue(null);
        ran = false;
    }

    [TearDown]
    public void TearDown()
    {
        GoneObjectPatch.Elevators.Reset();
        GoneObjectPatch.Saplings.Reset();
        GoneObjectPatch.Fires.Reset();
        fixture.UnpatchSelf();
        Player.m_localPlayer = previousPlayer!;
        Weather.SetValue(null, previousWeather);
    }

    private static FieldInfo Weather => AccessTools.Field(typeof(EnvMan), "s_instance");

    [ClientOnly]
    [TestCase(true, true, TestName = "Elevator reads its keys")]
    [TestCase(false, false, TestName = "Elevator waits when the target just disappeared")]
    public void ElevatorSkipsAGoneTarget(bool exists, bool expected)
    {
        MethodInfo hook = Of("OdinArchitect.dll", "OdinArchitect.MultiFloorElevator", "Update");
        GoneObjectPatch.PrepareElevators(hook.DeclaringType!.Assembly);
        GoneObjectPatch.VerifyElevators();
        Assert.That(GoneObjectPatch.Elevators.Enabled, "the group did not install");

        Player.m_localPlayer = Fake<Player>();
        GameObject target = Fake<GameObject>();

        if (!exists)
            AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(target, IntPtr.Zero);

        AccessTools.Field(typeof(Player), "m_hovering").SetValue(Player.m_localPlayer, target);
        Assert.That(Runs(hook, FormatterServices.GetUninitializedObject(hook.DeclaringType)), Is.EqualTo(expected));
    }

    [ClientOnly]
    [TestCase(true, TestName = "Sapling shows the time left")]
    [TestCase(false, TestName = "Sapling that's gone shows nothing")]
    public void SaplingNeedsItsRecord(bool exists)
    {
        GoneObjectPatch.PrepareSaplings(Load("MyLittleUI.dll"));
        GoneObjectPatch.VerifySaplings();
        Assert.That(GoneObjectPatch.Saplings.Enabled, "the group did not install");

        Plant plant = Fake<Plant>();
        ZNetView view = Fake<ZNetView>();
        AccessTools
            .Field(typeof(ZNetView), "m_zdo")
            .SetValue(view, exists ? FormatterServices.GetUninitializedObject(typeof(ZDO)) : null);
        AccessTools.Field(typeof(Plant), "m_nview").SetValue(plant, view);
        fixture.Patch(AccessTools.Method(typeof(ZDO), "IsValid"), prefix: Hook(nameof(Yes)));

        MethodInfo text = AccessTools.Method(typeof(Plant), "GetHoverText");
        fixture.Patch(text, prefix: Hook(nameof(Carrot)));
        Assert.That(text.Invoke(plant, null), Is.EqualTo(exists ? "Carrot" : ""));
    }

    [TestCase(true, TestName = "Fire checks the weather")]
    [TestCase(false, TestName = "Fire has no weather while you leave")]
    public void FireNeedsTheWeather(bool exists)
    {
        MethodInfo hook = Of("NoSmokeStayLit.dll", "NoSmokeStayLit.Patches.FireplaceIsBurning_Patch", "Postfix");
        GoneObjectPatch.PrepareFires(hook.DeclaringType!.Assembly);
        GoneObjectPatch.VerifyFires();
        Assert.That(GoneObjectPatch.Fires.Enabled, "the group did not install");

        Weather.SetValue(null, exists ? Fake<EnvMan>() : null);
        Assert.That(Runs(hook, null, Fake<Fireplace>(), true, null, null), Is.EqualTo(exists));
    }

    private bool Runs(MethodInfo hook, object? instance, params object?[] arguments)
    {
        fixture.Patch(hook, prefix: new HarmonyMethod(Hook(nameof(Run)).method) { priority = Priority.Last });
        hook.Invoke(instance, arguments);
        return ran;
    }

    private static MethodInfo Of(string file, string type, string method) =>
        AccessTools.DeclaredMethod(Load(file).GetType(type, true), method);

    private static Assembly Load(string file)
    {
        string? path = Directory
            .GetFiles(Path.Combine(Program.Profile, "BepInEx/plugins"), file, SearchOption.AllDirectories)
            .SingleOrDefault();

        if (path == null)
            Assert.Ignore(file + " is not installed");

        return Assembly.LoadFrom(path!);
    }

    private static T Fake<T>()
        where T : class
    {
        var result = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(result, new IntPtr(93004));
        return result;
    }

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.DeclaredMethod(typeof(GoneObjectTests), name));

    private static bool Run(bool __runOriginal)
    {
        ran = __runOriginal;
        return false;
    }

    private static bool Carrot(ref string __result)
    {
        __result = "Carrot";
        return false;
    }

    private static bool Yes(ref bool __result)
    {
        __result = true;
        return false;
    }
}
