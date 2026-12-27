using System;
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
using Object = UnityEngine.Object;

[TestFixture]
public sealed class UnloadedBaseTests
{
    private const string Fixture = "CrossModCompat.Tests.UnloadedBase";
    private const int Bench = 1;
    private const int ChoppingBlock = 2;
    private const int TanningRack = 3;
    private const int ForgeCooler = 4;

    private static readonly Dictionary<(Object Owner, Type Type), Component> components = [];
    private static int nextPointer = 99000;

    private readonly Harmony fixture = new Harmony(Fixture);
    private readonly Dictionary<FieldInfo, object?> saved = [];
    private readonly Vector3 home = new Vector3(100f, 30f, -40f);
    private readonly Dictionary<int, GameObject> prefabs = [];
    private readonly Dictionary<ZDO, ZNetView> loaded = [];
    private Assembly? vcp;
    private Assembly? tweaks;
    private ZNetScene scene = null!;
    private List<ZDO>[] sectors = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        vcp = Load("ValheimCommunityPatch.dll");
        tweaks = Load("AzuWorkbenchTweaks.dll");
        Hook(AccessTools.Method(typeof(GameObject), "GetComponent", [typeof(Type)]));
        Hook(AccessTools.Method(typeof(Component), "GetComponent", [typeof(Type)]));

        scene = Fake<ZNetScene>();
        Set(scene, "m_instances", loaded);
        Set(scene, "m_namedPrefabs", prefabs);

        CraftingStation bench = Station("$piece_workbench");
        Prefab(Bench, bench);
        Upgrade(ChoppingBlock, bench, "$piece_workbench_ext1");
        Upgrade(TanningRack, bench, "$piece_workbench_ext2");
        Upgrade(ForgeCooler, Station("$piece_forge"), "$piece_forge_ext1");
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        UnloadedBasePatch.Group.Reset();
        fixture.UnpatchSelf();
        components.Clear();

        foreach (KeyValuePair<FieldInfo, object?> field in saved)
            field.Key.SetValue(null, field.Value);
    }

    [SetUp]
    public void SetUp()
    {
        if (vcp == null)
            Assert.Ignore("ValheimCommunityPatch is not installed");

        var man = (ZDOMan)FormatterServices.GetUninitializedObject(typeof(ZDOMan));
        sectors = new List<ZDO>[512 * 512];
        Set(man, "m_objectsBySector", sectors);
        Create(man, "m_portalObjects");
        Create(man, "m_visitedSectorIndices");
        Current(typeof(ZDOMan), "s_instance", man);
        Current(typeof(ZNetScene), "s_instance", scene);
        loaded.Clear();

        // VCP already knows this world, and none of its prefabs protects anything
        Type protection = Protection();
        Current(protection, "s_tableScene", scene);
        Current(protection, "s_tablePrefabCount", prefabs.Count);
        UnloadedBasePatch.Group.Reset();
    }

    [Test]
    public void UpgradesProtectAnUnloadedBaseLikeALoadedOne()
    {
        Install(null);
        Place(Bench, home);
        Place(ChoppingBlock, home + new Vector3(3f, 0f, 0f));
        Place(TanningRack, home + new Vector3(0f, 0f, 3f));
        Assert.That(Protected(27f) && !Protected(29f), "two upgrades add 4 m each to the 20 m of a workbench");
    }

    [Test]
    public void OnlyWhatTheWorkbenchWouldUseCounts()
    {
        Install(null);
        Place(Bench, home);
        Place(ChoppingBlock, home + new Vector3(3f, 0f, 0f));
        Place(ChoppingBlock, home + new Vector3(0f, 0f, 3f));
        Place(ForgeCooler, home + new Vector3(2f, 0f, 0f));
        Place(TanningRack, home + new Vector3(6f, 0f, 0f));
        Assert.That(Protected(23f) && !Protected(25f), "one of four pieces is an upgrade it can use");
    }

    [Test]
    public void LoadedWorkbenchIsLeftToTheGame()
    {
        Install(null);
        loaded[Place(Bench, home)] = null!;
        Assert.That(!Protected(5f));
    }

    [Test]
    public void RangeAndReachFromAzuWorkbenchTweaksCount()
    {
        if (tweaks == null)
            Assert.Ignore("AzuWorkbenchTweaks is not installed");

        var config = new ConfigFile(Path.GetTempFileName(), false);
        Type plugin = tweaks!.GetType("AzuWorkbenchTweaks.AzuWorkbenchTweaksPlugin", true);
        Current(plugin, "WorkbenchRange", config.Bind("2 - WorkBench", "WorkBenchRange", 60));
        Current(plugin, "WorkbenchAttachmentRange", config.Bind("2 - WorkBench", "WorkBench Extension", 12));
        Install(tweaks);
        Place(Bench, home);
        Place(ChoppingBlock, home + new Vector3(11f, 0f, 0f));
        Assert.That(Protected(63f) && !Protected(65f), "60 m and one upgrade 11 m away");
    }

    private void Install(Assembly? azu)
    {
        UnloadedBasePatch.Prepare(vcp, azu);
        UnloadedBasePatch.Verify();
        Assert.That(UnloadedBasePatch.Group.Enabled, "the group did not install");
    }

    private Type Protection() => vcp!.GetType("ValheimCommunityPatch.Patches.Correctness.SpawnInsideBasePatch", true);

    private bool Protected(float distance) =>
        (bool)
            AccessTools
                .Method(Protection(), "IsUnderUnloadedBase")
                .Invoke(null, [home + new Vector3(distance, 0f, 0f)]);

    private ZDO Place(int prefab, Vector3 position)
    {
        var zdo = new ZDO();
        Set(zdo, "m_prefab", prefab);
        Set(zdo, "m_position", position);
        uint sector = ZoneSystem.SectorToIndex(ZoneSystem.GetZone(position)).Sector;
        (sectors[sector] ??= []).Add(zdo);
        return zdo;
    }

    private static CraftingStation Station(string name)
    {
        CraftingStation station = Fake<CraftingStation>();
        station.m_name = name;
        station.m_rangeBuild = 20f;
        station.m_extraRangePerLevel = 4f;
        station.m_effectAreaCollider = Fake<SphereCollider>();
        EffectArea area = Fake<EffectArea>();
        area.m_type = EffectArea.Type.PlayerBase;
        components[(station.m_effectAreaCollider, typeof(EffectArea))] = area;
        return station;
    }

    private void Upgrade(int id, CraftingStation station, string name)
    {
        StationExtension upgrade = Fake<StationExtension>();
        upgrade.m_craftingStation = station;
        upgrade.m_maxStationDistance = 5f;
        Piece piece = Fake<Piece>();
        piece.m_name = name;
        Prefab(id, upgrade, piece);
    }

    private void Prefab(int id, params Component[] parts)
    {
        GameObject prefab = Fake<GameObject>();
        prefabs[id] = prefab;

        foreach (Component part in parts)
            components[(prefab, part.GetType())] = part;
    }

    private static Assembly? Load(string file)
    {
        string? path = Directory
            .GetFiles(Path.Combine(Program.Profile, "BepInEx/plugins"), file, SearchOption.AllDirectories)
            .SingleOrDefault();

        return path == null ? null : Assembly.LoadFrom(path);
    }

    private void Current(Type type, string name, object value)
    {
        FieldInfo field = AccessTools.Field(type, name);

        if (!saved.ContainsKey(field))
            saved[field] = field.GetValue(null);

        field.SetValue(null, value);
    }

    private static void Set(object owner, string name, object value) =>
        AccessTools.Field(owner.GetType(), name).SetValue(owner, value);

    private static void Create(object owner, string name) =>
        Set(owner, name, Activator.CreateInstance(AccessTools.Field(owner.GetType(), name).FieldType));

    private static T Fake<T>()
        where T : Object
    {
        var result = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(result, new IntPtr(++nextPointer));
        return result;
    }

    private void Hook(MethodBase target) =>
        fixture.Patch(target, prefix: new HarmonyMethod(typeof(UnloadedBaseTests), nameof(ComponentOf)));

    private static bool ComponentOf(Object __instance, Type type, ref Component? __result)
    {
        __result = components.TryGetValue((__instance, type), out Component component) ? component : null;
        return false;
    }
}
