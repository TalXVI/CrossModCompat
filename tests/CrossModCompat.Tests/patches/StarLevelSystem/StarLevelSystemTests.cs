using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class StarLevelSystemTests
{
    private const string Fixture = "CrossModCompat.Tests.StarLevelSystem";

    // Bases are everything east of here, and only the ones past the second line are loaded
    private const float UnloadedFence = 60;
    private const float Fence = 100;

    private static readonly List<Vector3> twins = [];
    private static MethodInfo? determine;
    private static MethodInfo? control;
    private static Vector3 original;
    private static Vector3 twin;
    private static bool tame;
    private static bool setting;
    private static int rolled;
    private static int level;

    private readonly Dictionary<FieldInfo, object?> saved = [];
    private readonly Harmony fixture = new Harmony(Fixture);
    private Assembly? stars;
    private Assembly? vcp;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        stars = Load("StarLevelSystem.dll");
        vcp = Load("ValheimCommunityPatch.dll");
    }

    [SetUp]
    public void SetUp()
    {
        if (stars == null || vcp == null)
            Assert.Ignore("StarLevelSystem or ValheimCommunityPatch is not installed");

        twins.Clear();
        level = 0;
    }

    [TearDown]
    public void TearDown()
    {
        TwinPatch.Group.Reset();
        LovePotionPatch.Group.Reset();
        fixture.UnpatchSelf();

        foreach (KeyValuePair<FieldInfo, object?> field in saved)
            field.Key.SetValue(null, field.Value);

        saved.Clear();
    }

    [TestCase(50, 55, false, true, TestName = "Twin outside the base")]
    [TestCase(50, 61, false, false, TestName = "No twin inside a base that isn't loaded")]
    [TestCase(50, 61, false, true, false, TestName = "Twins follow ValheimCommunityPatch's setting")]
    [TestCase(50, 101, false, false, TestName = "No twin inside the base")]
    [TestCase(101, 105, false, true, TestName = "Twin of a creature that belongs there")]
    [TestCase(50, 101, true, true, TestName = "Twin of a tame")]
    public void TwinsStayOutOfBases(float from, float to, bool isTame, bool expected, bool isOn = true)
    {
        setting = isOn;
        Type bases = vcp!.GetType("ValheimCommunityPatch.Patches.Correctness.SpawnInsideBasePatch", true);
        Type toggle = vcp.GetType("ValheimCommunityPatch.FixToggle", true);
        Replace(bases, "Enabled", FormatterServices.GetUninitializedObject(toggle));
        fixture.Patch(AccessTools.PropertyGetter(toggle, "Value"), prefix: Hook(nameof(IsOn)));
        fixture.Patch(AccessTools.Method(bases, "IsUnderUnloadedBase"), prefix: Hook(nameof(IsUnloadedBase)));
        (original, twin, tame) = (new Vector3(from, 0, 0), new Vector3(to, 0, 0), isTame);
        Type spawns = stars!.GetType("StarLevelSystem.modules.Spawnrate", true);
        Type config = stars.GetType("StarLevelSystem.common.ValConfig", true);

        var file = new ConfigFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/unsaved.cfg"), false)
        {
            SaveOnConfigSet = false,
        };

        Replace(config, "BossCreaturesNeverSpawnMultiply", file.Bind("Twins", "Bosses", false));
        Replace(config, "SpawnMultiplicationAppliesToTames", file.Bind("Twins", "Tames", true));
        Replace(config, "EnableNemesisSystem", file.Bind("Twins", "Nemesis", false));

        Fake("StarLevelSystem.modules.BossPhases", "IsAspect", nameof(No));
        fixture.Patch(
            AccessTools
                .GetDeclaredMethods(stars.GetTypes().Single(type => type.Name == "CreatureExclusion"))
                .Single(method => method.Name == "Has" && method.GetParameters()[0].ParameterType == typeof(Character)),
            prefix: Hook(nameof(No))
        );
        fixture.Patch(AccessTools.Method(typeof(Character), "IsTamed", Type.EmptyTypes), prefix: Hook(nameof(IsTame)));
        fixture.Patch(
            AccessTools.Method(typeof(ZDO), "GetBool", [typeof(string), typeof(bool)]),
            prefix: Hook(nameof(No))
        );
        fixture.Patch(
            AccessTools.Method(typeof(ZDO), "Set", [typeof(string), typeof(bool)]),
            prefix: Hook(nameof(Skip))
        );
        fixture.Patch(AccessTools.PropertyGetter(typeof(UnityEngine.Random), "value"), prefix: Hook(nameof(Zero)));
        fixture.Patch(
            AccessTools.Method(typeof(UnityEngine.Random), "Range", [typeof(float), typeof(float)]),
            prefix: Hook(nameof(Zero))
        );
        fixture.Patch(
            AccessTools.Method(typeof(Quaternion), "Euler", [typeof(float), typeof(float), typeof(float)]),
            prefix: Hook(nameof(Skip))
        );
        fixture.Patch(AccessTools.PropertyGetter(typeof(Component), "transform"), prefix: Hook(nameof(Somewhere)));
        fixture.Patch(AccessTools.PropertyGetter(typeof(Transform), "position"), prefix: Hook(nameof(Original)));
        fixture.Patch(AccessTools.Method(typeof(EffectArea), "IsPointInsideArea"), prefix: Hook(nameof(IsBase)));
        fixture.Patch(AccessTools.Method(spawns, "DetermineOffsetPosition"), prefix: Hook(nameof(Beside)));
        fixture.Patch(
            AccessTools.Method(stars.GetTypes().Single(type => type.Name == "PrefabLookup"), "FindOrWarn"),
            prefix: Hook(nameof(Spawned))
        );

        TwinPatch.Prepare(stars, vcp);
        TwinPatch.Verify();
        Assert.That(TwinPatch.Group.Enabled, "the group did not install");

        Character creature = Fake<Character>();
        ZNetView view = Fake<ZNetView>();
        AccessTools.Field(typeof(ZNetView), "m_zdo").SetValue(view, Fake<ZDO>());
        AccessTools.Field(typeof(Character), "m_nview").SetValue(creature, view);

        object entry = Activator.CreateInstance(
            stars.GetType("StarLevelSystem.common.DataObjects+CharacterCacheEntry", true),
            nonPublic: true
        );

        AccessTools.Property(entry.GetType(), "SpawnRateModifier").SetValue(entry, 2f);

        AccessTools.Method(spawns, "CheckSetApplySpawnrate").Invoke(null, [creature, entry]);
        Assert.That(twins, Has.Count.EqualTo(expected ? 1 : 0));
    }

    [TestCase(1, 2, TestName = "Potion gives a troll without a star its star")]
    [TestCase(4, 4, TestName = "Potion leaves better trolls alone")]
    public void PotionKeepsItsPromise(int roll, int expected)
    {
        rolled = roll;
        Type potion = vcp!.GetType("ValheimCommunityPatch.Patches.Correctness.LovePotionSpawnPatch", true);
        Type levels = stars!.GetType("StarLevelSystem.modules.LevelSystem.LevelSelection", true);
        determine = AccessTools
            .GetDeclaredMethods(levels)
            .Single(method =>
                method.Name == "DetermineLevel" && method.GetParameters()[0].ParameterType == typeof(Character)
            );
        control = AccessTools.Method(levels, "SetCharacterLevelControl");

        fixture.Patch(determine, prefix: Hook(nameof(Roll)));
        fixture.Patch(control, prefix: new HarmonyMethod(Hook(nameof(Control)).method) { priority = Priority.Last });

        fixture.Patch(
            AccessTools.Method(typeof(SpawnSystem), "Spawn"),
            prefix: new HarmonyMethod(Hook(nameof(Spawn)).method) { priority = Priority.Last }
        );

        LovePotionPatch.Prepare(stars, vcp);
        LovePotionPatch.Verify();
        Assert.That(LovePotionPatch.Group.Enabled, "the group did not install");

        GameObject troll = Fake<GameObject>();
        SE_Stats effect = Fake<SE_Stats>();
        effect.m_pheromoneTarget = troll;
        effect.m_pheromoneSpawnMinLevel = 2;
        var active = (IList)AccessTools.Field(potion, "Active").GetValue(null);
        var spawner = new SpawnSystem.SpawnData { m_prefab = troll, m_minLevel = 1 };

        active.Add(effect);
        AccessTools.Method(potion, "Raise").Invoke(null, [spawner]);
        active.Clear();
        (int own, int game) = Troll(spawner);
        Assert.That((own, game), Is.EqualTo((expected, expected)), "with the potion");

        AccessTools.Method(potion, "Restore").Invoke(null, null);
        (own, game) = Troll(spawner);
        Assert.That((own, game), Is.EqualTo((roll, roll)), "once it wore off");
    }

    // The level StarLevelSystem rolls, and the one it takes from the game when it doesn't
    private static (int Own, int Game) Troll(SpawnSystem.SpawnData spawner)
    {
        level = 0;
        AccessTools
            .Method(typeof(SpawnSystem), "Spawn")
            .Invoke(FormatterServices.GetUninitializedObject(typeof(SpawnSystem)), [spawner, Vector3.zero, false]);
        return (level / 100, level % 100);
    }

    private void Fake(string type, string method, string hook) =>
        fixture.Patch(
            AccessTools.Method(
                stars!.GetTypes().Single(t => t.FullName == type || t.Name == type.Split('.').Last()),
                method
            ),
            prefix: Hook(hook)
        );

    private void Replace(Type type, string name, object? value)
    {
        FieldInfo field = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.Name, name);
        if (!saved.ContainsKey(field))
            saved[field] = field.GetValue(null);

        field.SetValue(null, value);
    }

    private static Assembly? Load(string file)
    {
        string? path = Directory
            .GetFiles(Path.Combine(Program.Profile, "BepInEx/plugins"), file, SearchOption.AllDirectories)
            .SingleOrDefault();

        return path == null ? null : Assembly.LoadFrom(path);
    }

    private static T Fake<T>()
        where T : class
    {
        var result = (T)FormatterServices.GetUninitializedObject(typeof(T));

        if (result is UnityEngine.Object)
            AccessTools.Field(typeof(T), "m_CachedPtr").SetValue(result, new IntPtr(93003));

        return result;
    }

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.DeclaredMethod(typeof(StarLevelSystemTests), name));

    private static bool Spawn()
    {
        int own = (int)determine!.Invoke(null, [null, null, null, null, Heightmap.Biome.None, 0, true]);
        control!.Invoke(null, [null, rolled]);
        level += own * 100;
        return false;
    }

    private static bool Roll(ref int __result)
    {
        __result = rolled;
        return false;
    }

    private static bool Control(int __1)
    {
        level += __1;
        return false;
    }

    private static bool Beside(ref Vector3 __result)
    {
        __result = twin;
        return false;
    }

    private static bool Somewhere(ref Transform __result)
    {
        __result = Fake<Transform>();
        return false;
    }

    private static bool Original(ref Vector3 __result)
    {
        __result = original;
        return false;
    }

    private static bool Spawned(ref GameObject? __result)
    {
        twins.Add(twin);
        __result = null;
        return false;
    }

    private static bool IsBase(Vector3 __0, ref EffectArea? __result)
    {
        __result = __0.x > Fence ? Fake<EffectArea>() : null;
        return false;
    }

    private static bool IsUnloadedBase(Vector3 __0, ref bool __result)
    {
        __result = __0.x is > UnloadedFence and <= Fence;
        return false;
    }

    private static bool IsOn(ref bool __result)
    {
        __result = setting;
        return false;
    }

    private static bool IsTame(ref bool __result)
    {
        __result = tame;
        return false;
    }

    private static bool Zero(ref float __result)
    {
        __result = 0f;
        return false;
    }

    private static bool No(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool Skip() => false;
}
