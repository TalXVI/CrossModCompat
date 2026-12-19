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
using SoftReferenceableAssets;
using UnityEngine;

[TestFixture]
public sealed class BetterMapTradersTests
{
    private const string BetterMapOwner = "xtav1m.BetterMap";

    private static readonly FieldInfo softRefName = AccessTools.Field(typeof(SoftReference<GameObject>), "m_name");
    private static readonly FieldInfo znetInstance = AccessTools.Field(typeof(ZNet), "m_instance");
    private static readonly FieldInfo znetIsServer = AccessTools.Field(typeof(ZNet), "m_isServer");
    private static readonly FieldInfo cachedPtr = AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr");
    private static readonly FieldInfo zoneLocationIcons = AccessTools.Field(typeof(ZoneSystem), "m_locationIcons");

    private static readonly MethodInfo getLocationIcons = AccessTools.Method(
        typeof(ZoneSystem),
        "GetLocationIcons",
        [typeof(Dictionary<Vector3, string>)]
    );

    private static Assembly? betterMap;
    private static ConfigFile config = null!;
    private static ConfigEntry<bool> revealTraders = null!;
    private static readonly List<IntPtr> pointers = [];

    [OneTimeSetUp]
    public void LoadBetterMap()
    {
        string? path =
            Environment.GetEnvironmentVariable("CROSSMODCOMPAT_BETTERMAP_PATH")
            ?? Directory
                .GetFiles(
                    Path.Combine(Program.Profile, "BepInEx/plugins"),
                    "BetterMap.dll",
                    SearchOption.AllDirectories
                )
                .SingleOrDefault();

        betterMap = path is not null ? Assembly.LoadFrom(path) : null;
    }

    private static Assembly RequireBetterMap()
    {
        if (betterMap is null)
            Assert.Ignore("BetterMap.dll is not installed in the profile.");

        return betterMap!;
    }

    [SetUp]
    public void SetUp()
    {
        TearDown();

        if (betterMap is null)
            return;

        config = new ConfigFile(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/bettermap-traders-never-written.cfg"),
            false
        )
        {
            SaveOnConfigSet = false,
        };

        Type plugin = betterMap.GetType("BetterMap.Plugin", true)!;
        revealTraders = config.Bind("Auto Pins", "Reveal Traders", false);
        AccessTools.Field(plugin, "revealTraders").SetValue(null, revealTraders);
        AccessTools.Field(plugin, "autoPinPortals").SetValue(null, config.Bind("Auto Pins", "Pin Portals", true));
        AccessTools
            .Field(plugin, "autoPinMergeDistance")
            .SetValue(null, config.Bind("Auto Pins", "Merge Distance", 5f));

        ZNet net = Fake<ZNet>();
        znetInstance.SetValue(null, net);
        znetIsServer.SetValue(null, true);
        new Harmony(BetterMapOwner).PatchAll(betterMap);
    }

    [TearDown]
    public void TearDown()
    {
        Program.ResetGroups();
        new Harmony(BetterMapOwner).UnpatchSelf();
        znetInstance.SetValue(null, null);
        znetIsServer.SetValue(null, true);

        foreach (IntPtr pointer in pointers)
            Marshal.FreeHGlobal(pointer);

        pointers.Clear();
    }

    [Test]
    public void GetLocationIconsSucceedsWithRevealTradersOffAndOn()
    {
        Assembly assembly = RequireBetterMap();
        var infos = new List<string>();
        var errors = new List<string>();
        CompatibilityInstaller.Install(
            guid => guid == Mods.BetterMap ? assembly : null,
            infos.Add,
            infos.Add,
            errors.Add
        );
        CompatibilityInstaller.Verify();
        Assert.That(errors, Is.Empty, string.Join("\n", errors));

        Assert.That(
            Harmony.GetPatchInfo(getLocationIcons)!.Postfixes.Select(p => p.owner),
            Is.EqualTo(new[] { BetterMapOwner })
        );

        ZoneSystem zones = NewZones();
        var haldorPos = new Vector3(100f, 0f, 200f);
        var hildirPos = new Vector3(300f, 0f, 400f);
        var bogWitchPos = new Vector3(500f, 0f, 600f);
        var alwaysPos = new Vector3(10f, 0f, 20f);
        var unplacedNonTraderPos = new Vector3(700f, 0f, 800f);

        // Give Haldor a different soft-ref name so we catch a swap back to m_prefabName
        zones.m_locationInstances[new Vector2s(1, 1)] = Instance(
            "Vendor_BlackForest",
            haldorPos,
            placed: false,
            iconAlways: false,
            softRefAssetName: "Vendor_BlackForest_SoftRef"
        );
        zones.m_locationInstances[new Vector2s(2, 2)] = Instance(
            "Hildir_camp",
            hildirPos,
            placed: false,
            iconAlways: false
        );
        zones.m_locationInstances[new Vector2s(3, 3)] = Instance(
            "BogWitch_Camp",
            bogWitchPos,
            placed: false,
            iconAlways: false
        );
        zones.m_locationInstances[new Vector2s(4, 4)] = Instance(
            "StartTemple",
            alwaysPos,
            placed: true,
            iconAlways: true
        );
        zones.m_locationInstances[new Vector2s(5, 5)] = Instance(
            "TrollCave02",
            unplacedNonTraderPos,
            placed: false,
            iconAlways: false
        );

        revealTraders.Value = false;
        var icons = new Dictionary<Vector3, string>();
        zones.GetLocationIcons(icons);
        Assert.That(icons.Count, Is.EqualTo(1));
        Assert.That(icons[alwaysPos], Is.EqualTo("StartTemple"));

        revealTraders.Value = true;
        icons.Clear();
        zones.GetLocationIcons(icons);
        Assert.That(icons.Count, Is.EqualTo(4));
        Assert.That(icons[alwaysPos], Is.EqualTo("StartTemple"));
        Assert.That(icons[haldorPos], Is.EqualTo("Vendor_BlackForest_SoftRef"));
        Assert.That(icons[hildirPos], Is.EqualTo("Hildir_camp"));
        Assert.That(icons[bogWitchPos], Is.EqualTo("BogWitch_Camp"));

        znetIsServer.SetValue(null, false);
        var syncedPos = new Vector3(99f, 0f, 88f);
        var clientIcons = (Dictionary<Vector3, string>)zoneLocationIcons.GetValue(zones);
        clientIcons[syncedPos] = "Vendor_BlackForest";
        icons.Clear();
        zones.GetLocationIcons(icons);
        Assert.That(icons.Count, Is.EqualTo(1));
        Assert.That(icons[syncedPos], Is.EqualTo("Vendor_BlackForest"));
    }

    private static ZoneSystem NewZones()
    {
        ZoneSystem zones = Fake<ZoneSystem>();
        zones.m_locationInstances = [];
        zoneLocationIcons.SetValue(zones, new Dictionary<Vector3, string>());
        return zones;
    }

    private static ZoneSystem.LocationInstance Instance(
        string prefabName,
        Vector3 pos,
        bool placed,
        bool iconAlways,
        string? softRefAssetName = null
    )
    {
        var location = new ZoneSystem.ZoneLocation
        {
            m_prefabName = prefabName,
            m_iconAlways = iconAlways,
            m_iconPlaced = !iconAlways,
        };

        softRefName.SetValueDirect(__makeref(location.m_prefab), softRefAssetName ?? prefabName);

        return new ZoneSystem.LocationInstance
        {
            m_location = location,
            m_position = pos,
            m_placed = placed,
        };
    }

    private static T Fake<T>()
        where T : UnityEngine.Object
    {
        var instance = (T)FormatterServices.GetUninitializedObject(typeof(T));
        IntPtr pointer = Marshal.AllocHGlobal(8);
        Marshal.WriteInt64(pointer, 1);
        pointers.Add(pointer);
        cachedPtr.SetValue(instance, pointer);
        return instance;
    }
}
