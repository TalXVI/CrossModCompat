using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class BetterMapTests
{
    private const string Fixture = "CrossModCompat.Tests.BetterMap";

    private static readonly MapGroup[] groups =
    [
        new MapGroup(
            BetterMapCartographyPatch.Group,
            BetterMapCartographyPatch.Prepare,
            BetterMapCartographyPatch.Verify
        ),
        new MapGroup(
            BetterMapSessionPatch.Group,
            (map, _) => BetterMapSessionPatch.Prepare(map),
            BetterMapSessionPatch.Verify
        ),
        new MapGroup(
            BetterMapPersistencePatch.Group,
            (map, _) => BetterMapPersistencePatch.Prepare(map),
            BetterMapPersistencePatch.Verify
        ),
        new MapGroup(
            BetterMapPortalPatch.Group,
            (map, _) => BetterMapPortalPatch.Prepare(map),
            BetterMapPortalPatch.Verify
        ),
        new MapGroup(
            BetterMapVehiclePatch.Group,
            (map, _) => BetterMapVehiclePatch.Prepare(map),
            BetterMapVehiclePatch.Verify
        ),
    ];

    private sealed class MapGroup
    {
        internal readonly PatchGroup Group;
        internal readonly Action<Assembly?, Assembly?> Prepare;
        internal readonly Action Verify;

        internal MapGroup(PatchGroup group, Action<Assembly?, Assembly?> prepare, Action verify)
        {
            Group = group;
            Prepare = prepare;
            Verify = verify;
        }
    }

    private static readonly NativeFakes native = new();
    private static readonly List<string> errors = [];
    private static readonly List<string> warnings = [];
    private static readonly List<string> infos = [];
    private static readonly Dictionary<int, Sprite> sprites = [];
    private static readonly Dictionary<Texture2D, Color[]> pixels = [];
    private static Assembly betterMap = null!;
    private static Assembly cartography = null!;
    private static ConfigFile config = null!;
    private static long localId = 99;
    private static Vector3 portalPosition;
    private static string portalTag = "Accepted portal";
    private static string snapshot = "";
    private static bool failPlacement;
    private static MethodBase? suppressRebuild;

    private static Type BetterMap(string name) => betterMap.GetType("BetterMap.Scripts." + name, true)!;

    private static object? Call(Type type, string method, params object?[] arguments) =>
        AccessTools.Method(type, method).Invoke(null, arguments);

    private static void Set(Type type, string field, object? value, object? instance = null) =>
        AccessTools.Field(type, field).SetValue(instance, value);

    private static object Get(Type type, string field, object? instance = null) =>
        AccessTools.Field(type, field).GetValue(instance);

    // Simulates a map saved without CMC (no category trailer)
    private static byte[] NativeMap(Minimap map)
    {
        BetterMapPersistencePatch.Group.Reset();
        byte[] native = GetMap(map);
        BetterMapPersistencePatch.Prepare(betterMap);
        BetterMapPersistencePatch.Verify();
        Assert.That(
            BetterMapPersistencePatch.Group.Enabled,
            "persistence did not reapply: " + string.Join("\n", errors)
        );
        return native;
    }

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(BetterMapTests), name));

    private LogScope logs = null!;

    [OneTimeTearDown]
    public void TearDownFixture() => Program.ResetGroups();

    [OneTimeSetUp]
    public void LoadMods()
    {
        string? path =
            Environment.GetEnvironmentVariable("CROSSMODCOMPAT_BETTERMAP_PATH") ?? Program.FindPlugin("BetterMap.dll");

        if (path == null)
        {
            throw new FileNotFoundException(
                "BetterMap.dll was not found in the profile; set CROSSMODCOMPAT_BETTERMAP_PATH or install BetterMap."
            );
        }

        betterMap = Assembly.LoadFrom(path);
        cartography = Assembly.LoadFrom(
            Path.Combine(Program.Profile, "BepInEx/plugins/Advize-CartographySkill/Advize_CartographySkill.dll")
        );
    }

    [SetUp]
    public void SetUp()
    {
        logs = LogScope.Capture(info: infos.Add, warning: warnings.Add, error: errors.Add);
        Cleanup();
        errors.Clear();
        warnings.Clear();
        localId = 99;
        infos.Clear();

        config = new ConfigFile(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/bettermap-never-written.cfg"),
            false
        )
        {
            SaveOnConfigSet = false,
        };

        Type plugin = betterMap.GetType("BetterMap.Plugin", true)!;
        Set(plugin, "autoPinPortals", config.Bind("Flags", "autoPinPortals", true));
        Set(plugin, "debugMode", config.Bind("Flags", "debugMode", false));
        Set(plugin, "explorationRadius", config.Bind("Radii", "explorationRadius", 100f));
        Set(plugin, "autoPinMergeDistance", config.Bind("Radii", "Merge", 5f));
        var fixture = new Harmony(Fixture);
        fixture.Patch(AccessTools.Method(BetterMap("Icons"), "For"), prefix: Hook(nameof(Icon)));
        fixture.Patch(AccessTools.Method(typeof(ZNet), "GetWorldUID"), prefix: Hook(nameof(World)));
        fixture.Patch(
            AccessTools.Method(typeof(ZNet), "IsReferencePositionPublic"),
            prefix: Hook(nameof(PrivatePosition))
        );
        fixture.Patch(AccessTools.Method(typeof(ZNet), "SetPublicReferencePosition"), prefix: Hook(nameof(Skip)));
        fixture.Patch(AccessTools.Method(typeof(Player), "GetPlayerID"), prefix: Hook(nameof(PlayerId)));
        fixture.Patch(AccessTools.Method(typeof(ZDO), "GetPosition"), prefix: Hook(nameof(PortalPosition)));
        fixture.Patch(AccessTools.Method(BetterMap("Pins.PortalPins"), "TagOf"), prefix: Hook(nameof(Tag)));
        fixture.Patch(AccessTools.Method(typeof(ZLog), "Log"), prefix: Hook(nameof(Skip)));
        fixture.Patch(AccessTools.Method(typeof(ZLog), "LogWarning"), prefix: Hook(nameof(Skip)));
        fixture.Patch(AccessTools.Method(typeof(ZLog), "LogError"), prefix: Hook(nameof(Skip)));
        fixture.Patch(
            AccessTools.PropertyGetter(typeof(Application), "persistentDataPath"),
            prefix: Hook(nameof(DataPath))
        );
        fixture.Patch(
            AccessTools.Method(typeof(Texture2D), "Apply", [typeof(bool), typeof(bool)]),
            prefix: Hook(nameof(Skip))
        );
        fixture.Patch(AccessTools.Method(typeof(GameObject), "SetActive", [typeof(bool)]), prefix: Hook(nameof(Skip)));
        fixture.Patch(
            AccessTools.Method(typeof(Texture2D), "GetPixels", Type.EmptyTypes),
            prefix: Hook(nameof(GetPixels))
        );
        fixture.Patch(
            AccessTools.Method(typeof(Texture2D), "SetPixels", [typeof(Color[])]),
            prefix: Hook(nameof(SetPixels))
        );
        fixture.Patch(
            AccessTools.Method(typeof(Texture2D), "GetPixel", [typeof(int), typeof(int)]),
            prefix: Hook(nameof(GetPixel))
        );
        fixture.Patch(
            AccessTools.Method(typeof(Texture2D), "SetPixel", [typeof(int), typeof(int), typeof(Color)]),
            prefix: Hook(nameof(SetPixel))
        );
        fixture.Patch(AccessTools.Method(typeof(Minimap), "ToggleIconFilter"), prefix: Hook(nameof(Toggle)));
        SetInstance(typeof(ZNet), native.Fake<ZNet>(), "m_instance");
        ZNetScene scene = native.Fake<ZNetScene>();
        SetInstance(typeof(ZNetScene), scene);
        Set(typeof(ZNetScene), "m_namedPrefabs", new Dictionary<int, GameObject>(), scene);
        Set(typeof(ZNetScene), "m_prefabs", new List<GameObject>(), scene);
        Splatform.PlatformManager platform = native.Fake<Splatform.PlatformManager>();
        SetInstance(typeof(Splatform.PlatformManager), platform);

        object user = new PlatformBoundary(
            typeof(Splatform.ILocalUser),
            _ => new Splatform.PlatformUserID("Steam", "76561198000000002")
        ).GetTransparentProxy();

        Set(
            typeof(Splatform.PlatformManager),
            "m_distributionPlatform",
            new PlatformBoundary(typeof(Splatform.IDistributionPlatform), _ => user).GetTransparentProxy(),
            platform
        );

        for (int i = 0; i <= 10; i++)
            sprites[i] = native.Fake<Sprite>();

        NewMap(18);
        NewPlayer("");
        new Harmony("xtav1m.BetterMap").PatchAll(betterMap);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            Cleanup();
        }
        finally
        {
            logs.Dispose();
        }
    }

    private static void Install()
    {
        PrepareAll();
        VerifyAll();
        Assert.That(errors.Count == 0, string.Join("\n", errors));
    }

    private static void PrepareAll()
    {
        foreach (MapGroup group in groups)
            group.Prepare(betterMap, cartography);
    }

    private static void VerifyAll()
    {
        foreach (MapGroup group in groups)
            group.Verify();
    }

    private static void Cleanup()
    {
        if (BetterMapSessionPatch.Group.Enabled)
            BetterMapSessionPatch.BeforeSession();

        Program.ResetGroups();

        new Harmony("xtav1m.BetterMap").UnpatchSelf();
        new Harmony(Fixture).UnpatchSelf();
        SetInstance(typeof(Minimap), null);
        SetInstance(typeof(ZNetScene), null);
        SetInstance(typeof(ZNet), null, "m_instance");
        Player.m_localPlayer = null!;
        SetInstance(typeof(Splatform.PlatformManager), null);
        SetInstance(typeof(ZRoutedRpc), null);
        SetInstance(typeof(ZDOMan), null);

        native.Dispose();
        sprites.Clear();
        pixels.Clear();
        failPlacement = false;
        suppressRebuild = null;

        Call(BetterMap("Pins.PinRecord"), "Forget");
        ((IDictionary)Get(BetterMap("Vehicles.VehicleTracker"), "_tracked")).Clear();
        ((IDictionary)Get(BetterMap("Vehicles.VehicleTracker"), "_wanted")).Clear();
    }

    private static IEnumerable<Patch> Installed() =>
        Harmony
            .GetAllPatchedMethods()
            .SelectMany(m => Guard.All(Harmony.GetPatchInfo(m)))
            .Where(p => p.owner.StartsWith("CrossModCompat.Map.", StringComparison.Ordinal));

    private static void SetInstance(Type type, object? value, string field = "s_instance") => Set(type, field, value);

    private static Minimap NewMap(int first)
    {
        Minimap map = native.Fake<Minimap>();
        SetInstance(typeof(Minimap), map);
        Set(typeof(Minimap), "m_pins", new List<Minimap.PinData>(), map);
        Set(typeof(Minimap), "m_visibleIconTypes", Enumerable.Repeat(true, first + 11).ToArray(), map);
        Set(typeof(Minimap), "m_selectedIcons", new Dictionary<Minimap.PinType, UnityEngine.UI.Image>(), map);
        Set(typeof(Minimap), "m_textureSize", 2, map);
        Set(typeof(Minimap), "m_explored", new BitArray(4), map);
        Set(typeof(Minimap), "m_exploredOthers", new BitArray(4), map);
        Texture2D texture = native.Fake<Texture2D>();
        pixels[texture] = Enumerable.Repeat(Color.white, 4).ToArray();
        Set(typeof(Minimap), "m_fogTexture", texture, map);
        Set(typeof(Minimap), "m_sharedMapHint", native.Fake<GameObject>(), map);
        map.m_icons = Enum.GetValues(typeof(Minimap.PinType))
            .Cast<Minimap.PinType>()
            .Select(t => new Minimap.SpriteData { m_name = t, m_icon = sprites[0] })
            .ToList();
        var types = (IDictionary)Get(BetterMap("Pins.PinLegend"), "_types");
        var categories = (IDictionary)Get(BetterMap("Pins.PinLegend"), "_categories");
        types.Clear();
        categories.Clear();

        for (int i = 0; i < 9; i++)
        {
            object category = Enum.ToObject(BetterMap("Pins.PinCategory"), i);
            var type = (Minimap.PinType)(first + i);
            types.Add(category, type);
            categories.Add(type, category);
            map.m_icons.Add(new Minimap.SpriteData { m_name = type, m_icon = sprites[i] });
        }

        return map;
    }

    private static Player NewPlayer(string pinned)
    {
        Player player = native.Fake<Player>();
        player.m_customData = new Dictionary<string, string> { ["BetterMap.pinned"] = pinned };
        Player.m_localPlayer = player;
        return player;
    }

    private static List<Minimap.PinData> Pins(Minimap map) =>
        (List<Minimap.PinData>)Get(typeof(Minimap), "m_pins", map);

    private static bool[] Visible(Minimap map) => (bool[])Get(typeof(Minimap), "m_visibleIconTypes", map);

    private static bool Redraw(Minimap map) => (bool)Get(typeof(Minimap), "m_pinUpdateRequired", map);

    private static void Redraw(Minimap map, bool value) => Set(typeof(Minimap), "m_pinUpdateRequired", value, map);

    private static Minimap.PinData Add(Minimap map, int type, string name, Vector3 pos, bool save = true)
    {
        MethodInfo add = AccessTools.Method(typeof(Minimap), "AddPin");
        object author = Activator.CreateInstance(add.GetParameters()[6].ParameterType)!;
        return (Minimap.PinData)add.Invoke(map, [pos, (Minimap.PinType)type, name, save, false, 0L, author]);
    }

    private static Minimap.PinData Place(int category, string name, Vector3 pos)
    {
        Type ruleType = BetterMap("Pins.PinRules+Rule");
        object rule = Activator.CreateInstance(ruleType)!;
        Set(ruleType, "Category", Enum.ToObject(BetterMap("Pins.PinCategory"), category), rule);
        Set(ruleType, "NameToken", name, rule);
        Call(BetterMap("Pins.AutoPins"), "Place", rule, null, pos);
        return Pins(Minimap.instance).Last();
    }

    private static byte[] GetMap(Minimap map) =>
        (byte[])AccessTools.Method(typeof(Minimap), "GetMapData").Invoke(map, null);

    private static void SetMap(Minimap map, byte[] bytes) =>
        AccessTools.Method(typeof(Minimap), "SetMapData").Invoke(map, [bytes]);

    private static bool Has(int category, Vector3 position) =>
        (bool)
            Call(
                BetterMap("Pins.PinRecord"),
                "Has",
                Enum.ToObject(BetterMap("Pins.PinCategory"), category),
                position,
                5f
            )!;

    private static void AddRecord(int category, Vector3 position) =>
        Call(BetterMap("Pins.PinRecord"), "Add", Enum.ToObject(BetterMap("Pins.PinCategory"), category), position);

    private static void Portal() =>
        Call(
            BetterMap("Pins.AutoPins"),
            "Portal",
            FormatterServices.GetUninitializedObject(typeof(ZDO)),
            Vector3.zero,
            10000f,
            5f
        );

    private static ZPackage SharedHeader(int pins, params bool[] cells)
    {
        var package = new ZPackage();
        package.Write(3);
        package.Write(cells.Length);

        foreach (bool cell in cells)
            package.Write(cell);

        package.Write(pins);
        return package;
    }

    private static byte[] Shared(int type, string name, Vector3 position, long owner, bool check)
    {
        ZPackage package = SharedHeader(1, false, false, false, false);
        package.Write(owner);
        package.Write(name);
        package.Write(position);
        package.Write(type);
        package.Write(check);
        package.Write("");
        return package.GetArray();
    }

    private static byte[] Metadata(byte[] native, (int Category, bool Automatic)[] entries)
    {
        BetterMapMapData.Identity[] values = entries
            .Select(entry => new BetterMapMapData.Identity(entry.Category, entry.Automatic))
            .ToArray();

        return BetterMapMapData.Append(native, values);
    }

    private static void SetFog(Minimap map, bool[] explored, bool[] others)
    {
        Set(typeof(Minimap), "m_explored", new BitArray(explored), map);
        Set(typeof(Minimap), "m_exploredOthers", new BitArray(others), map);
    }

    private static void CheckFog(byte[] saved, bool[] explored, bool[] others)
    {
        var wrapper = new ZPackage(saved);
        Assert.That(wrapper.ReadInt() == 8, "native map version changed");
        ZPackage native = wrapper.ReadCompressedPackage();
        Assert.That(native.ReadInt() == 2, "map dimensions changed");
        Assert.That(
            explored.Select(_ => native.ReadBool()).SequenceEqual(explored),
            "personal exploration changed through map loading"
        );
        Assert.That(
            others.Select(_ => native.ReadBool()).SequenceEqual(others),
            "shared exploration changed through map loading"
        );
    }

    private static object skillConfig = null!;

    private static void SetCartography(string name, object value) =>
        Set(skillConfig.GetType(), name, value, skillConfig);

    private static void ConfigureSkill(Player player, float level)
    {
        Type settings = cartography.GetType("Advize_CartographySkill.ModConfig", true)!;
        skillConfig = FormatterServices.GetUninitializedObject(settings);
        SetCartography("enableSkill", config.Bind("Cartography", "Enabled", true));
        SetCartography("baseExploreRadius", config.Bind("Cartography", "Base", 100f));
        SetCartography("exploreRadiusIncrease", config.Bind("Cartography", "Increment", 1f));
        SetCartography("enableDebugMessages", config.Bind("Cartography", "Debug", false));
        Type plugin = cartography.GetType("Advize_CartographySkill.CartographySkill", true)!;
        Set(plugin, "config", skillConfig);
        Skills skills = native.Fake<Skills>();
        skills.m_skills = [new Skills.SkillDef { m_skill = (Skills.SkillType)1337 }];
        Set(typeof(Skills), "m_skillData", new Dictionary<Skills.SkillType, Skills.Skill>(), skills);
        Set(typeof(Skills), "m_player", player, skills);
        Set(typeof(Player), "m_skills", skills, player);
        var status = (SEMan)FormatterServices.GetUninitializedObject(typeof(SEMan));
        Set(typeof(SEMan), "m_statusEffects", new List<StatusEffect>(), status);
        Set(typeof(Character), "m_seman", status, player);
        new Harmony(Fixture).Patch(
            AccessTools.Method(typeof(Skills), "IsSkillValid"),
            postfix: new HarmonyMethod(
                AccessTools.Method(plugin.GetNestedType("SkillPatches", BindingFlags.NonPublic), "IsSkillValidPostfix")
            )
        );
        var saved = new ZPackage();
        saved.Write(2);
        saved.Write(1);
        saved.Write(1337);
        saved.Write(level);
        saved.Write(0f);
        skills.Load(new ZPackage(saved.GetArray()));
    }

    private static void Explore(Minimap map, Player player) =>
        AccessTools.Method(typeof(Minimap), "UpdateExplore").Invoke(map, [0f, player]);

    private static bool Skip() => false;

    private static bool Icon(object category, ref Sprite __result)
    {
        int kind = Convert.ToInt32(category);
        __result = kind < 9 ? sprites[kind] : null!;
        return false;
    }

    private static bool World(ref long __result)
    {
        __result = 42;
        return false;
    }

    private static bool PrivatePosition(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool PlayerId(ref long __result)
    {
        __result = localId;
        return false;
    }

    private static bool PortalPosition(ref Vector3 __result)
    {
        __result = portalPosition;
        return false;
    }

    private static bool Tag(ref string __result)
    {
        __result = portalTag;
        return false;
    }

    private static bool DataPath(ref string __result)
    {
        __result = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox");
        return false;
    }

    private static bool Toggle(Minimap __instance, Minimap.PinType type)
    {
        Visible(__instance)[(int)type] = !Visible(__instance)[(int)type];
        Redraw(__instance, true);
        return false;
    }

    private static bool Snapshot(Player player)
    {
        snapshot = player.m_customData["BetterMap.pinned"];
        return false;
    }

    private static bool CommitShutdown(Game __instance)
    {
        Set(typeof(Game), "m_shuttingDown", true, __instance);
        return false;
    }

    private static void BetterMapFailure() => throw new InvalidOperationException("fixture BetterMap failure");

    private static bool ClosestPin(Minimap __instance, ref Minimap.PinData __result)
    {
        __result = Pins(__instance).FirstOrDefault();
        return false;
    }

    private static void PlacementFailure()
    {
        if (failPlacement)
            throw new InvalidOperationException("fixture placement failure");
    }

    private static bool SkipRebuild(MethodBase __0, ref MethodInfo? __result)
    {
        if (__0 != suppressRebuild)
            return true;

        __result = null;
        return false;
    }

    // Stub Unity texture calls offline
    private static bool GetPixels(Texture2D __instance, ref Color[] __result)
    {
        __result = (Color[])pixels[__instance].Clone();
        return false;
    }

    private static bool SetPixels(Texture2D __instance, Color[] colors)
    {
        pixels[__instance] = (Color[])colors.Clone();
        return false;
    }

    private static bool GetPixel(Texture2D __instance, int x, int y, ref Color __result)
    {
        __result = pixels[__instance][y * 2 + x];
        return false;
    }

    private static bool SetPixel(Texture2D __instance, int x, int y, Color color)
    {
        pixels[__instance][y * 2 + x] = color;
        return false;
    }

    private sealed class PlatformBoundary : RealProxy
    {
        private readonly Func<string, object> read;

        internal PlatformBoundary(Type type, Func<string, object> read)
            : base(type)
        {
            this.read = read;
        }

        public override IMessage Invoke(IMessage message)
        {
            var call = (IMethodCallMessage)message;
            return new ReturnMessage(read(call.MethodName), null, 0, call.LogicalCallContext, call);
        }
    }

    [Test]
    public void RejectsChangedBetterMapBuildsBeforeInstallingHooks()
    {
        foreach (MapGroup group in groups)
        {
            // Client-only groups bail early on dedicated servers before even checking DLL hashes
            if (Program.IsServer && group.Group != BetterMapSessionPatch.Group)
                continue;

            Assert.Throws<NotSupportedException>(
                () => group.Prepare(typeof(Plugin).Assembly, cartography),
                "changed build accepted"
            );
        }

        Assert.That(!Installed().Any(), "rejected build left hooks");
    }

    [Test]
    public void InstallsOnlyAuditedGroupsForThisRole()
    {
        CompatibilityInstaller.Install(
            guid =>
                guid switch
                {
                    Mods.BetterMap => betterMap,
                    Mods.Cartography => cartography,
                    _ => null,
                },
            infos.Add,
            warnings.Add,
            errors.Add
        );
        CompatibilityInstaller.Verify();
        Assert.That(errors.Count == 0, string.Join("\n", errors));

        foreach (MapGroup group in groups)
        {
            bool active = !Program.IsServer || group.Group == BetterMapSessionPatch.Group;
            Assert.That(
                group.Group.Enabled == active,
                group.Group.Name + (active ? " not applied" : " applied on server")
            );
        }

        string[] expected = Program.IsServer
            ? ["CrossModCompat.Map.Session"]
            :
            [
                "CrossModCompat.Map.Session",
                "CrossModCompat.Map.Cartography",
                "CrossModCompat.Map.Persistence",
                "CrossModCompat.Map.Portals",
                "CrossModCompat.Map.VehicleUpdates",
            ];

        Assert.That(
            Installed().Select(p => p.owner).Distinct().OrderBy(o => o).SequenceEqual(expected.OrderBy(o => o)),
            Program.IsServer ? "server owns only Map.Session" : "client owns every Map group"
        );
    }

    [Test]
    public void DeferredBetterMapInstallationPreservesOneHookPerGroup()
    {
        new Harmony("xtav1m.BetterMap").UnpatchSelf();

        PrepareAll();
        new Harmony("xtav1m.BetterMap").PatchAll(betterMap);
        VerifyAll();
        Assert.That(errors.Count == 0, string.Join("\n", errors));
        int count = Installed().Count();
        Install();
        Assert.That(Installed().Count() == count, "repeated prepare duplicated hooks");

        if (Program.IsServer)
            return;

        Minimap map = NewMap(18);
        Player player = NewPlayer("");
        ConfigureSkill(player, 50);
        Set(typeof(Minimap), "m_exploreInterval", 10f, map);
        Explore(map, player);
        Assert.That(map.m_exploreRadius == 150f, "later BetterMap registration bypassed Cartography integration");
        Place(1, "$item_mushroom", new Vector3(50, 0, 50));
        byte[] data = GetMap(map);
        map = NewMap(19);
        SetMap(map, data);
        Assert.That(
            (int)Pins(map).Single().m_type == 20,
            "later BetterMap registration bypassed persistence integration"
        );
    }

    [Test]
    public void SeparatesDiscoveryRecordsForTwoCharactersInSameWorld()
    {
        Install();
        NewPlayer("42;1;50;50");
        Assert.That(Has(1, new Vector3(50, 0, 50)), "first character record did not load");
        Player second = NewPlayer("");
        Assert.That(
            !Has(1, new Vector3(50, 0, 50)) && second.m_customData["BetterMap.pinned"] == "",
            "record leaked into second character"
        );
    }

    [Test]
    public void FlushesDiscoveryBeforeSnapshotAndRefusesAnotherCharacter()
    {
        Install();
        Player first = NewPlayer("");
        AddRecord(1, new Vector3(50, 0, 50));
        var fixture = new Harmony(Fixture);

        fixture.Patch(
            AccessTools.Method(typeof(PlayerProfile), "SavePlayerData"),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(BetterMapTests), nameof(Snapshot)))
            {
                priority = Priority.Last,
            }
        );

        var profileData = (PlayerProfile)FormatterServices.GetUninitializedObject(typeof(PlayerProfile));
        profileData.SavePlayerData(first);
        Assert.That(snapshot.Contains("42;1;50;50"), "discovery was missing from player snapshot");
        AddRecord(1, new Vector3(70, 0, 70));
        Player second = NewPlayer("");
        Call(BetterMap("Pins.PinRecord"), "Flush");
        Assert.That(second.m_customData["BetterMap.pinned"] == "", "dirty records copied to another character");
    }

    [Test]
    public void FailedDiscoveryFlushDoesNotAbortCharacterSave()
    {
        Install();
        Player first = NewPlayer("");
        AddRecord(1, new Vector3(50, 0, 50));
        var fixture = new Harmony(Fixture);
        fixture.Patch(AccessTools.Method(BetterMap("Pins.PinRecord"), "Flush"), prefix: Hook(nameof(BetterMapFailure)));

        fixture.Patch(
            AccessTools.Method(typeof(PlayerProfile), "SavePlayerData"),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(BetterMapTests), nameof(Snapshot)))
            {
                priority = Priority.Last,
            }
        );

        snapshot = "not reached";
        ((PlayerProfile)FormatterServices.GetUninitializedObject(typeof(PlayerProfile))).SavePlayerData(first);
        Assert.That(
            snapshot == "" && errors.Exists(e => e.Contains("not flushed") && e.Contains("fixture BetterMap failure")),
            "flush failure stopped or silently skipped the character save"
        );
    }

    [Test]
    public void CancelledLogoutKeepsStateAndCommittedShutdownClearsTransientState()
    {
        // Patch Game.Logout before CMC runs Prepare so Verify's rebuild is exercised rather than masked
        new Harmony(Fixture).Patch(AccessTools.Method(typeof(Game), "Logout"), prefix: Hook(nameof(Skip)));
        Install();
        NewPlayer("42;1;50;50");
        Assert.That(Has(1, new Vector3(50, 0, 50)), "initial record");
        Game game = native.Fake<Game>();
        Set(BetterMap("Vehicles.VehicleRpc"), "_registered", true);
        game.Logout(false, false);
        Assert.That((bool)Get(BetterMap("Vehicles.VehicleRpc"), "_registered"), "cancelled logout reset RPC state");
        BetterMapPersistencePatch.Session session = BetterMapPersistencePatch.Current;
        session.NamesMap = Minimap.instance;
        new Harmony(Fixture).Patch(AccessTools.Method(typeof(Game), "Shutdown"), prefix: Hook(nameof(CommitShutdown)));
        AccessTools.Method(typeof(Game), "Shutdown").Invoke(game, [false]);
        Assert.That(
            !(bool)Get(BetterMap("Pins.PinRecord"), "_loaded")
                && !(bool)Get(BetterMap("Vehicles.VehicleRpc"), "_registered"),
            "committed shutdown did not reset"
        );
        Assert.That(
            BetterMapPersistencePatch.Current != session && BetterMapPersistencePatch.Current.NamesMap == null,
            "CMC retained the old map cache"
        );
        Assert.That(
            Player.m_localPlayer.m_customData["BetterMap.pinned"] == "42;1;50;50",
            "saved discovery was cleared"
        );
    }

    [Test]
    public void ClearsCompressedZdoKeysBeforeNewSessionRebuildsTable()
    {
        Install();
        Minimap map = NewMap(18);
        ZDOID.Reset();
        _ = new ZDOID(77, 1);
        _ = new ZDOID(88, 2);
        var key = new ZDOID(123, 3);
        var tracked = (IDictionary)Get(BetterMap("Vehicles.VehicleTracker"), "_tracked");
        Type entry = BetterMap("Vehicles.VehicleTracker+Tracked");
        Minimap.PinData oldPin = Add(map, 0, "Old vehicle", new Vector3(10, 0, 10), false);
        object value = Activator.CreateInstance(entry, true)!;
        Set(entry, "Pin", oldPin, value);
        tracked.Add(key, value);
        _ = new ZRoutedRpc(false);
        _ = new ZDOMan(4);
        Assert.That(!Pins(map).Contains(oldPin), "new session retained the old vehicle pin");
        // Blows up on stale keys if ZDOMan ctor didn't clear them
        Call(BetterMap("Vehicles.VehicleTracker"), "Reconcile");
    }

    [Test]
    public void NewPlayerRestoresVehicleMemories()
    {
        Install();
        Player first = NewPlayer("");
        first.m_customData["BetterMap.vehicles"] = "42;77;1";
        Call(BetterMap("Vehicles.VehicleMemory"), "Used");
        Player next = NewPlayer("");
        next.m_customData["BetterMap.vehicles"] = "42;88;2";
        object used = Call(BetterMap("Vehicles.VehicleMemory"), "Used")!;
        Assert.That(
            (int)AccessTools.PropertyGetter(used.GetType(), "Count").Invoke(used, null) == 1,
            "vehicle memories did not reload"
        );
        object owned = ((IEnumerable)used).Cast<object>().Single();
        Assert.That((long)Get(owned.GetType(), "User", owned) == 88L, "previous character's vehicle retained");
    }

    [Test, ClientOnly]
    public void MissingRestoreRegistrationRollsBackPersistenceAndPortalHooks()
    {
        PrepareAll();
        MethodInfo target = AccessTools.Method(typeof(Minimap), "SetMapData");
        new Harmony("xtav1m.BetterMap").Unpatch(target, HarmonyPatchType.Postfix, "xtav1m.BetterMap");
        VerifyAll();
        Assert.That(
            errors.Exists(e => e.Contains("Map.Persistence: NOT APPLIED") && e.Contains("Minimap_SetMapData_Postfix")),
            "persistence failure did not name the missing BetterMap hook: " + string.Join("\n", errors)
        );
        Assert.That(
            errors.Exists(e => e.Contains("Map.Portals: NOT APPLIED") && e.Contains("Map.Persistence is not applied")),
            "portal failure did not name its dependency: " + string.Join("\n", errors)
        );
        Assert.That(
            !BetterMapPersistencePatch.Group.Enabled && !BetterMapPortalPatch.Group.Enabled,
            "failed identity adapter retained portal suppression"
        );
        Assert.That(
            !Installed().Any(p => p.owner is "CrossModCompat.Map.Persistence" or "CrossModCompat.Map.Portals"),
            "failed groups retained hooks"
        );
        Assert.That(
            BetterMapSessionPatch.Group.Enabled && BetterMapVehiclePatch.Group.Enabled,
            "failure disabled unrelated groups"
        );
    }

    [Test, ClientOnly]
    public void AppliesLoadedCartographyLevelsThroughExplorationWrapper()
    {
        Install();
        Minimap map = NewMap(18);
        Player player = NewPlayer("");
        ConfigureSkill(player, 50);
        AccessTools.Field(typeof(Minimap), "m_exploreInterval").SetValue(map, 10f);
        Explore(map, player);
        Assert.That(map.m_exploreRadius == 150f, "loaded skill radius overwritten or not initialized");
        ConfigEntry<float> changedBase = config.Bind("Cartography", "Base", 100f);
        changedBase.Value = 120f;
        SetCartography("baseExploreRadius", changedBase);
        Explore(map, player);
        Assert.That(map.m_exploreRadius == 170f, "live base radius not applied");
        SetCartography("enableSkill", config.Bind("Cartography", "Disabled", false));
        Explore(map, player);
        Assert.That(map.m_exploreRadius == 100f, "disabled skill suppressed BetterMap setting");
    }

    [Test, ClientOnly]
    public void RoundTripsLegendCategoriesAndPreservesAutomaticIdentity()
    {
        Install();
        Minimap old = NewMap(19);
        NewPlayer("");
        SetFog(old, [false, true, false, true], [true, false, false, true]);

        for (int category = 0; category <= 8; category++)
        {
            Minimap.PinData pin = Place(category, "$fixture_" + category, new Vector3(category * 10, 0, 0));
            pin.m_checked = true;

            if (category % 2 == 0)
                pin.m_ownerID = 71;
        }

        byte[] saved = GetMap(old);
        Minimap current = NewMap(18);
        NewPlayer("");
        SetMap(current, saved);
        Assert.That(Pins(current).Count == 9, "pin count changed");

        for (int i = 0; i < 9; i++)
        {
            Minimap.PinData pin = Pins(current)[i];
            bool category = (int)pin.m_type == 18 + i && ReferenceEquals(pin.m_icon, sprites[i]);
            bool native = pin.m_checked && pin.m_ownerID == (i % 2 == 0 ? 71 : 0) && pin.m_pos.x == i * 10;
            Assert.That(category && native, "category or native metadata changed");
            Assert.That(
                Has(i, pin.m_pos) == (i % 2 == 1),
                "discovery records must return for the character's own automatic pins only"
            );
        }

        CheckFog(GetMap(current), [false, true, false, true], [true, false, false, true]);
    }

    [Test, ClientOnly]
    public void CartographyImportRemapsCategoriesWithoutChangingOwnership()
    {
        Install();
        Minimap map = NewMap(18);
        Player player = NewPlayer("");
        player.m_customData["BetterMap.hidden"] = "BetterMap.Forage";
        Set(BetterMap("Pins.PinFilters"), "_restoredOnto", map);
        Visible(map)[19] = false;
        byte[] shared = Metadata(Shared(20, "$item_mushroom", new Vector3(12, 0, 23), 71, true), [(1, true)]);
        Assert.That(map.AddSharedMapData(shared), "map import returned false");
        Minimap.PinData pin = Pins(map).Single();
        Assert.That(
            (int)pin.m_type == 19 && ReferenceEquals(pin.m_icon, sprites[1]) && pin.m_ownerID == 71 && pin.m_checked,
            "shared category/owner/check changed"
        );
        Assert.That(
            !Visible(map)[19] && player.m_customData["BetterMap.hidden"] == "BetterMap.Forage",
            "import erased hidden filter"
        );
    }

    [Test, ClientOnly]
    public void NativeSharedWriterCarriesCategoriesThroughTable()
    {
        Install();
        Minimap map = NewMap(19);
        NewPlayer("");
        Minimap.PinData forage = Place(1, "$item_mushroom", new Vector3(12, 0, 23));
        forage.m_checked = true;
        forage.m_author = new Splatform.PlatformUserID("Steam", "76561198000000001");
        portalPosition = new Vector3(50, 0, 50);
        portalTag = "Old";
        Portal();
        Add(map, (int)Minimap.PinType.Death, "Death", new Vector3(80, 0, 80));
        SetFog(map, [false, true, false, false], [true, false, false, false]);
        ZPackage previous = SharedHeader(0, false, false, true, false);
        byte[] shared = map.GetSharedMapData(previous.GetArray());
        localId = 100;
        NewPlayer("");
        map = NewMap(18);
        map.AddSharedMapData(shared);
        Minimap.PinData imported = Pins(map).Single(p => p.m_name == "$item_mushroom");
        Assert.That(
            Pins(map).Count == 2
                && (int)imported.m_type == 19
                && imported.m_checked
                && imported.m_ownerID == 99
                && imported.m_author.ToString() == forage.m_author.ToString(),
            "native table writer lost identity, author or owner"
        );
        Assert.That(!Has(1, imported.m_pos), "imported shared pin wrote a discovery record");
        CheckFog(GetMap(map), [false, false, false, false], [true, true, true, false]);
        portalTag = "Remote accepted";
        Portal();
        Assert.That(
            Pins(map).Single(p => p.m_pos == portalPosition).m_name == portalTag,
            "native shared writer lost automatic portal identity"
        );
    }

    [Test, ClientOnly]
    public void IdenticalLocalPinsRetainIndependentIdentities()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        portalPosition = new Vector3(10, 0, 10);
        portalTag = "Same";
        Portal();
        Add(map, (int)Minimap.PinType.Icon4, "Same", portalPosition);
        byte[] local = GetMap(map);
        map = NewMap(18);
        SetMap(map, local);
        portalTag = "Accepted";
        Portal();
        Assert.That(
            Pins(map).Count == 2 && Pins(map)[0].m_name == "Accepted" && Pins(map)[1].m_name == "Same",
            "duplicate local rows lost automatic identity"
        );
    }

    [Test, ClientOnly]
    public void ForeignMetadataStaysForeignThroughLaterSaves()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        map.AddSharedMapData(Metadata(Shared(19, "Foreign", new Vector3(12, 0, 23), 71, true), [(-1, false)]));
        byte[] local = GetMap(map);
        map = NewMap(19);
        SetMap(map, local);
        BetterMapPersistencePatch.Tick();
        Assert.That((int)Pins(map).Single().m_type == 19, "foreign pin was reclassified on its second save");
    }

    [Test, ClientOnly]
    public void FailedNativeLoadingRestoresFilterScope()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        byte[] data = GetMap(map);
        Set(typeof(Minimap), "m_textureSize", 3, map);

        TargetInvocationException error = Assert.Catch<TargetInvocationException>(
            () => SetMap(map, data),
            "invalid map size accepted"
        )!;

        Assert.That(error.InnerException!.Message.Contains("minimap mismatch"), "wrong load failure");
        Set(typeof(Minimap), "m_textureSize", 2, map);
        Visible(map)[19] = false;
        Add(map, 19, "Manual", Vector3.zero);
        Assert.That(Visible(map)[19], "manual AddPin inherited the failed import scope");
    }

    [Test, ClientOnly]
    public void FailedAutomaticPortalPlacementLeavesManualPinsManual()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        portalPosition = new Vector3(10, 0, 10);
        new Harmony(Fixture).Patch(
            AccessTools.Method(typeof(Minimap), "AddPin"),
            prefix: Hook(nameof(PlacementFailure))
        );
        failPlacement = true;
        TargetInvocationException error;
        try
        {
            error = Assert.Catch<TargetInvocationException>(Portal, "placement failure was not exercised")!;
        }
        finally
        {
            failPlacement = false;
        }

        Assert.That(
            error.InnerException is InvalidOperationException
                && error.InnerException.Message == "fixture placement failure",
            "wrong placement failure"
        );
        Minimap.PinData manual = Add(map, (int)Minimap.PinType.Icon4, "Manual", portalPosition);
        portalTag = "Accepted after failure";
        Portal();
        Assert.That(
            manual.m_name == "Manual" && Pins(map).Count == 2,
            "failed placement classified a later manual pin as automatic"
        );
        byte[] saved = GetMap(map);
        map = NewMap(19);
        SetMap(map, saved);
        portalTag = "Accepted after reload";
        Portal();
        Assert.That(
            Pins(map).Count == 2
                && Pins(map).Count(p => p.m_name == "Manual") == 1
                && Pins(map).Count(p => p.m_name == portalTag) == 1,
            "failed placement leaked manual identity through a save"
        );
    }

    [Test, ClientOnly]
    public void ReadersWithoutRepairIgnoreTrailerAndRetainNativePinFields()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        Minimap.PinData pin = Add(map, 2, "Manual", new Vector3(12, 0, 23));
        pin.m_checked = true;
        pin.m_ownerID = 71;
        pin.m_author = new Splatform.PlatformUserID("Steam", "76561198000000001");
        byte[] saved = GetMap(map);
        BetterMapPersistencePatch.Group.Reset();
        map = NewMap(18);
        SetMap(map, saved);
        Minimap.PinData restored = Pins(map).Single();
        bool fields = restored.m_type == pin.m_type && restored.m_name == pin.m_name && restored.m_pos == pin.m_pos;

        bool metadata =
            restored.m_checked == pin.m_checked
            && restored.m_ownerID == pin.m_ownerID
            && restored.m_author == pin.m_author;

        Assert.That(fields && metadata, "native reader did not ignore trailer");
    }

    [Test, ClientOnly]
    public void RejectsMalformedCategoryTrailers()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        byte[] bad = Metadata(Shared(19, "Manual foreign pin", new Vector3(12, 0, 23), 71, true), [(1, true)]);
        // Corrupt the category byte in the trailer
        bad[bad.Length - 14] = 99;
        map.AddSharedMapData(bad);
        Assert.That(
            (int)Pins(map).Single().m_type == 19 && warnings.Exists(w => w.Contains("rejected")),
            "bad metadata silently reclassified a pin"
        );
        byte[] saved = GetMap(map);
        map = NewMap(19);
        SetMap(map, saved);
        Assert.That((int)Pins(map).Single().m_type == 19, "later save guessed a category after rejecting metadata");
    }

    [Test, ClientOnly]
    public void RecoversLegacyCollapsedTypesFromUniqueRecordsAndLabels()
    {
        Install();
        Minimap old = NewMap(93);
        NewPlayer("");
        Add(old, 99, "$piece_beehive", new Vector3(50, 0, 50));
        byte[] native = NativeMap(old);
        Minimap current = NewMap(18);
        Player.m_localPlayer = null!;
        SetMap(current, native);
        Assert.That(Pins(current).Single().m_type == Minimap.PinType.Icon3, "legacy fixture did not collapse");
        NewPlayer("42;6;50;50");
        BetterMapPersistencePatch.Tick();
        Assert.That(
            (int)Pins(current).Single().m_type == 24 && ReferenceEquals(Pins(current).Single().m_icon, sprites[6]),
            "legacy type/icon not recovered together"
        );
        current = NewMap(18);
        NewPlayer("42;6;50;50|42;7;50;50");
        SetMap(current, native);
        BetterMapPersistencePatch.Tick();
        Assert.That(Pins(current).Single().m_type == Minimap.PinType.Icon3, "ambiguous legacy record was guessed");
    }

    [Test, ClientOnly]
    public void UnresolvedLegacyRecoverySurvivesInterveningSave()
    {
        Install();
        Minimap old = NewMap(93);
        NewPlayer("");
        Add(old, 99, "$piece_beehive", new Vector3(50, 0, 50));
        byte[] native = NativeMap(old);
        Minimap current = NewMap(18);
        Player.m_localPlayer = null!;
        SetMap(current, native);
        byte[] pending = GetMap(current);
        current = NewMap(18);
        NewPlayer("42;6;50;50");
        SetMap(current, pending);
        BetterMapPersistencePatch.Tick();
        Assert.That(
            (int)Pins(current).Single().m_type == 24 && ReferenceEquals(Pins(current).Single().m_icon, sprites[6]),
            "saving before player data arrived permanently lost legacy recovery"
        );
    }

    [Test, ClientOnly]
    public void OptionalBossAltarPinsRemainSaveableWithVanillaIcon()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        Minimap.PinData boss = Place(9, "Altar of Eikthyr", new Vector3(50, 0, 50));
        Assert.That(
            boss.m_type == Minimap.PinType.Icon3 && ReferenceEquals(boss.m_icon, sprites[0]),
            "boss fixture did not use BetterMap's fallback icon"
        );
        byte[] saved = GetMap(map);
        map = NewMap(19);
        SetMap(map, saved);
        Assert.That(
            Pins(map).Single().m_type == Minimap.PinType.Icon3 && Pins(map).Single().m_name == "Altar of Eikthyr",
            "boss category became a legend category"
        );
        byte[] shared = map.GetSharedMapData(null);
        localId = 100;
        NewPlayer("");
        map = NewMap(18);
        map.AddSharedMapData(shared);
        Assert.That(
            Pins(map).Count == 1 && !Has(9, new Vector3(50, 0, 50)),
            "shared boss pin wrote a discovery record"
        );
        Place(9, "Altar of Eikthyr", new Vector3(50, 0, 50));
        Assert.That(Pins(map).Count == 1, "shared boss pin lost its automatic identity");
    }

    [Test, ClientOnly]
    public void SharedDeduplicationHandlesCheckedStateAndAuthor()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        portalPosition = new Vector3(10, 0, 10);
        portalTag = "Old";
        ZPackage package = SharedHeader(2, false, false, false, false);

        for (int i = 0; i < 2; i++)
        {
            package.Write(71L);
            package.Write("Old");
            package.Write(portalPosition);
            package.Write((int)Minimap.PinType.Icon4);
            package.Write(true);
            package.Write("Steam_76561198000000001");
        }

        map.AddSharedMapData(Metadata(package.GetArray(), [(10, true), (10, false)]));
        Assert.That(
            Pins(map).Count == 1
                && Pins(map)[0].m_checked
                && Pins(map)[0].m_author.ToString() == "Steam_76561198000000001",
            "native first row changed"
        );
        portalTag = "Accepted";
        Portal();
        Assert.That(
            Pins(map).Count == 1
                && Pins(map)[0].m_name == portalTag
                && Pins(map)[0].m_author.ToString() == "Steam_76561198000000001",
            "deduplicated automatic portal lost its category identity"
        );
    }

    [Test, ClientOnly]
    public void CategoryRecoveryWaitsForLaterLegendAllocation()
    {
        Install();
        Minimap map = NewMap(19);
        NewPlayer("");
        Place(1, "$item_mushroom", new Vector3(50, 0, 50));
        byte[] data = GetMap(map);
        map = NewMap(18);
        var types = (IDictionary)Get(BetterMap("Pins.PinLegend"), "_types");
        var categories = (IDictionary)Get(BetterMap("Pins.PinLegend"), "_categories");
        types.Clear();
        categories.Clear();
        SetMap(map, data);

        for (int i = 0; i < 9; i++)
        {
            object category = Enum.ToObject(BetterMap("Pins.PinCategory"), i);
            var type = (Minimap.PinType)(18 + i);
            types.Add(category, type);
            categories.Add(type, category);
        }

        BetterMapPersistencePatch.Tick();
        Assert.That(
            (int)Pins(map).Single().m_type == 19 && ReferenceEquals(Pins(map).Single().m_icon, sprites[1]),
            "a fallback slot was permanently cached before the legend was ready"
        );
    }

    [Test, ClientOnly]
    public void DestroyingPortalRemovesAutomaticPinAndRetainsManualPin()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        portalPosition = new Vector3(10, 0, 10);
        portalTag = "Portal";
        Portal();
        Minimap.PinData automatic = Pins(map).Single();
        Minimap.PinData manual = Add(map, (int)automatic.m_type, "Manual", portalPosition);
        Set(BetterMap("Pins.PortalPins"), "_prefabs", new HashSet<int> { 123 });
        var zdo = (ZDO)FormatterServices.GetUninitializedObject(typeof(ZDO));
        Set(typeof(ZDO), "m_prefab", 123, zdo);
        Assert.That(zdo.GetPrefab() == 123 && Has(10, portalPosition), "portal destruction fixture was not registered");
        Call(BetterMap("Pins.PortalPins"), "Destroyed", zdo);
        Assert.That(
            Pins(map).Count == 1 && ReferenceEquals(Pins(map)[0], manual),
            "portal destruction retained: " + string.Join(",", Pins(map).Select(p => p.m_name))
        );
        Assert.That(!Has(10, portalPosition), "destroyed portal retained its discovery record");
    }

    [Test, ClientOnly]
    public void DisabledPortalGroupRetainsBetterMapDestructionSelection()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        portalPosition = new Vector3(10, 0, 10);
        portalTag = "Portal";
        Portal();
        Minimap.PinData automatic = Pins(map).Single();
        Add(map, (int)automatic.m_type, "Manual", portalPosition);
        Set(BetterMap("Pins.PortalPins"), "_prefabs", new HashSet<int> { 123 });
        var zdo = (ZDO)FormatterServices.GetUninitializedObject(typeof(ZDO));
        Set(typeof(ZDO), "m_prefab", 123, zdo);
        BetterMapPortalPatch.Group.Lose("fixture");
        Call(BetterMap("Pins.PortalPins"), "Destroyed", zdo);
        Assert.That(
            Pins(map).Count == 1 && ReferenceEquals(Pins(map)[0], automatic),
            "BetterMap baseline no longer removes the overlapping manual pin"
        );
    }

    [Test, ClientOnly]
    public void VersionOneTrailersLoadAndUpgradeWithoutChangingClassifications()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        var trailer = new ZPackage();
        trailer.Write(1);
        trailer.Write(1);
        trailer.Write(1);
        trailer.Write(true);
        var footer = new ZPackage();
        footer.Write(trailer.Size());
        footer.Write(0x444E4D50);

        byte[] old = Shared(20, "$item_mushroom", new Vector3(12, 0, 23), 71, true)
            .Concat(trailer.GetArray())
            .Concat(footer.GetArray())
            .ToArray();

        map.AddSharedMapData(old);
        Assert.That(
            (int)Pins(map).Single().m_type == 19 && !Has(1, new Vector3(12, 0, 23)),
            "version-one category lost or shared pin wrote a discovery record"
        );
        Place(1, "$item_mushroom", new Vector3(12, 0, 23));
        Assert.That(Pins(map).Count == 1, "version-one automatic identity lost");
        byte[] upgraded = GetMap(map);
        // "DNMP" from DeepNorthCompat, so old map saves keep their categories
        Assert.That(
            BitConverter.ToInt32(upgraded, upgraded.Length - 4) == 0x444E4D50,
            "map trailer lost the DeepNorthCompat magic"
        );
        int length = BitConverter.ToInt32(upgraded, upgraded.Length - 8);
        Assert.That(
            BitConverter.ToInt32(upgraded, upgraded.Length - 8 - length) == 2,
            "metadata writer did not upgrade version one"
        );
        map = NewMap(18);
        trailer = new ZPackage();
        trailer.Write(1);
        trailer.Write(1);
        trailer.Write(-1);
        trailer.Write(false);
        footer = new ZPackage();
        footer.Write(trailer.Size());
        footer.Write(0x444E4D50);
        old = Shared(19, "$piece_beehive", new Vector3(50, 0, 50), 71, true)
            .Concat(trailer.GetArray())
            .Concat(footer.GetArray())
            .ToArray();
        NewPlayer("42;6;50;50");
        map.AddSharedMapData(old);
        BetterMapPersistencePatch.Tick();
        Assert.That(
            (int)Pins(map).Single().m_type == 19,
            "version-one foreign identity was treated as unresolved legacy data"
        );
    }

    [Test, ClientOnly]
    public void FailedPortalDestructionIlRollsBackPortalGroupAlone()
    {
        PrepareAll();
        Type portal = typeof(BetterMapPortalPatch);
        Call(
            portal,
            "DestructionSelection",
            new[] { new CodeInstruction(System.Reflection.Emit.OpCodes.Ret) },
            AccessTools.Method(BetterMap("Pins.PortalPins"), "Destroyed")
        );
        VerifyAll();
        Assert.That(
            errors.Count == 1 && errors[0].Contains("Map.Portals: NOT APPLIED") && errors[0].Contains("Destroyed"),
            "portal failure did not name the rejected rewrite: " + string.Join("\n", errors)
        );
        Assert.That(
            !BetterMapPortalPatch.Group.Enabled && !Installed().Any(p => p.owner == "CrossModCompat.Map.Portals"),
            "portal group retained suppression after an IL mismatch"
        );
        Assert.That(
            BetterMapPersistencePatch.Group.Enabled && BetterMapVehiclePatch.Group.Enabled,
            "portal failure disabled another group"
        );
        Assert.That(
            Harmony
                .GetPatchInfo(AccessTools.Method(typeof(ZNetScene), "OnZDODestroyed"))!
                .Prefixes.Any(p => p.owner == "xtav1m.BetterMap"),
            "portal rollback removed BetterMap's destruction hook"
        );
    }

    [Test, ClientOnly]
    public void PortalUpdatesWaitForAcceptedTagsAndPreserveIdentity()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        portalPosition = new Vector3(10, 0, 10);
        portalTag = "Old tag";
        Portal();
        Minimap.PinData automatic = Pins(map).Single();
        automatic.m_checked = true;
        automatic.m_ownerID = 71;
        automatic.m_author = new Splatform.PlatformUserID("Steam", "76561198000000001");
        object author = AccessTools.Field(typeof(Minimap.PinData), "m_author").GetValue(automatic);
        Minimap.PinData manual = Add(map, (int)Minimap.PinType.Icon4, "Manual", portalPosition);
        Call(BetterMap("Pins.NamedPins"), "Retag", portalPosition, "Unaccepted request");
        Assert.That(automatic.m_name == "Old tag" && manual.m_name == "Manual", "request renamed existing pins");
        portalTag = "Accepted by another player";
        Portal();
        Assert.That(
            automatic.m_name == portalTag
                && automatic.m_checked
                && automatic.m_ownerID == 71
                && Equals(author, AccessTools.Field(typeof(Minimap.PinData), "m_author").GetValue(automatic)),
            "portal metadata or label lost"
        );
        Assert.That(Pins(map).Count == 2 && manual.m_name == "Manual", "manual pin was replaced or renamed");
        map.RemovePin(automatic);
        Portal();
        Assert.That(Pins(map).Count == 1 && ReferenceEquals(Pins(map)[0], manual), "deliberate deletion was recreated");
    }

    [Test, ClientOnly]
    public void PortalIdentitySurvivesSaveReloadAndCartographyImports()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        portalPosition = new Vector3(10, 0, 10);
        portalTag = "Old tag";
        Portal();
        byte[] local = GetMap(map);
        map = NewMap(18);
        SetMap(map, local);
        portalTag = "New tag";
        Portal();
        Assert.That(Pins(map).Single().m_name == "New tag", "local portal identity lost");
        map = NewMap(18);
        map.AddSharedMapData(
            Metadata(Shared((int)Minimap.PinType.Icon4, "Old shared tag", portalPosition, 71, true), [(10, true)])
        );
        Portal();
        Assert.That(
            Pins(map).Single().m_name == "New tag" && Pins(map).Single().m_ownerID == 71,
            "shared automatic portal not updated in place"
        );
    }

    [Test, ClientOnly]
    public void TableReadDroppingSharedAutomaticPinAllowsRepinning()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        portalPosition = new Vector3(10, 0, 10);
        portalTag = "Shared";
        map.AddSharedMapData(
            Metadata(Shared((int)Minimap.PinType.Icon4, "Shared", portalPosition, 71, true), [(10, true)])
        );
        Portal();
        Assert.That(
            Pins(map).Count == 1 && Pins(map)[0].m_ownerID == 71,
            "shared automatic portal gained a second pin"
        );
        map.AddSharedMapData(SharedHeader(0, false, false, false, false).GetArray());
        Assert.That(Pins(map).Count == 0, "table read fixture retained the shared pin");
        Portal();
        Assert.That(
            Pins(map).Count == 1 && Pins(map)[0].m_ownerID == 0 && Has(10, portalPosition),
            "dropped shared portal was not pinned again as the reader's own"
        );
    }

    [Test, ClientOnly]
    public void AutomaticPlacementRespectsExistingPins()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        var spot = new Vector3(12, 0, 23);
        map.AddSharedMapData(Metadata(Shared(19, "$item_mushroom", spot, 71, true), [(1, true)]));
        Place(1, "$item_mushroom", spot + new Vector3(3, 0, 0));
        Assert.That(
            Pins(map).Count == 1 && !Has(1, spot),
            "shared automatic pin gained a second pin or a discovery record"
        );
        Place(2, "$item_other", spot);
        Assert.That(Pins(map).Count == 2, "a pin of another category suppressed placement");
        var manual = new Vector3(100, 0, 100);
        Add(map, 19, "Manual", manual);
        Place(1, "$item_mushroom", manual);
        Assert.That(Pins(map).Count == 4, "a manual pin suppressed automatic placement");
        var own = new Vector3(200, 0, 200);
        Place(1, "$item_mushroom", own);
        Call(BetterMap("Pins.PinRecord"), "Wipe");
        Assert.That(!Has(1, own), "forget fixture retained the record");
        Place(1, "$item_mushroom", own);
        Assert.That(
            Pins(map).Count == 5 && Has(1, own),
            "own automatic pin without a record stacked or stayed unrecorded"
        );
    }

    [Test, ClientOnly]
    public void RemovingSharedAutomaticPinByHandPreventsRepinning()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        portalPosition = new Vector3(10, 0, 10);
        portalTag = "Shared";
        map.AddSharedMapData(
            Metadata(Shared((int)Minimap.PinType.Icon4, "Shared", portalPosition, 71, true), [(10, true)])
        );
        // Pretend the cursor is over `closest`
        new Harmony(Fixture).Patch(
            AccessTools.Method(typeof(Minimap), "GetClosestPin"),
            prefix: Hook(nameof(ClosestPin))
        );
        Assert.That(
            map.RemovePin(portalPosition, 1f) && Pins(map).Count == 0,
            "by-hand removal fixture did not remove the pin"
        );
        Portal();
        Assert.That(Pins(map).Count == 0, "pin removed by hand came straight back");
    }

    [Test, ClientOnly]
    public void DestroyingPortalRemovesSharedAutomaticPinWithoutRecord()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        portalPosition = new Vector3(10, 0, 10);
        map.AddSharedMapData(
            Metadata(Shared((int)Minimap.PinType.Icon4, "Shared", portalPosition, 71, true), [(10, true)])
        );
        Set(BetterMap("Pins.PortalPins"), "_prefabs", new HashSet<int> { 123 });
        var zdo = (ZDO)FormatterServices.GetUninitializedObject(typeof(ZDO));
        Set(typeof(ZDO), "m_prefab", 123, zdo);
        Call(BetterMap("Pins.PortalPins"), "Destroyed", zdo);
        Assert.That(
            Pins(map).Count == 0 && !Has(10, portalPosition),
            "destroyed portal left its shared pin or a discovery record"
        );
    }

    [Test, ClientOnly]
    public void BetterMapFailureWritingCategoriesKeepsNativeMapSave()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        Add(map, 2, "Manual", new Vector3(12, 0, 23));
        new Harmony(Fixture).Patch(
            AccessTools.Method(BetterMap("Pins.PinLegend"), "CategoryOf"),
            prefix: Hook(nameof(BetterMapFailure))
        );
        byte[] saved = GetMap(map);
        Assert.That(
            BitConverter.ToInt32(saved, saved.Length - 4) != 0x444E4D50
                && errors.Exists(e => e.Contains("trailer not written") && e.Contains("fixture BetterMap failure")),
            "save failure was not reported or left a trailer"
        );
        map = NewMap(18);
        SetMap(map, saved);
        Assert.That(
            Pins(map).Single().m_name == "Manual" && Pins(map).Single().m_type == Minimap.PinType.Icon2,
            "native save lost its pin"
        );
    }

    [Test, ClientOnly]
    public void BetterMapFailureReadingCategoriesLeavesNativeLoadIntact()
    {
        Install();
        Minimap map = NewMap(19);
        NewPlayer("");
        Place(1, "$item_mushroom", new Vector3(12, 0, 23));
        byte[] saved = GetMap(map);
        map = NewMap(18);
        new Harmony(Fixture).Patch(
            AccessTools.Method(BetterMap("Pins.PinLegend"), "HasType"),
            prefix: Hook(nameof(BetterMapFailure))
        );
        SetMap(map, saved);
        Assert.That(
            Pins(map).Single().m_name == "$item_mushroom"
                && warnings.Exists(w => w.Contains("map data not read") && w.Contains("fixture BetterMap failure")),
            "read failure stopped the native load or was not reported"
        );
    }

    [Test, ClientOnly]
    public void BetterMapFailureAfterNativeLoadLeavesLoadedPins()
    {
        Install();
        Minimap map = NewMap(18);
        NewPlayer("");
        Place(1, "$item_mushroom", new Vector3(12, 0, 23));
        byte[] saved = GetMap(map);
        map = NewMap(18);
        new Harmony(Fixture).Patch(
            AccessTools.Method(BetterMap("Pins.PinFilters"), "Refresh"),
            prefix: Hook(nameof(BetterMapFailure))
        );
        SetMap(map, saved);
        Assert.That(
            (int)Pins(map).Single().m_type == 19
                && errors.Exists(e => e.Contains("not fully classified") && e.Contains("fixture BetterMap failure")),
            "post-load failure escaped or was not reported"
        );
    }

    [Test, ClientOnly]
    public void NewerMetadataTrailerFallsBackToLegacyRecovery()
    {
        Install();
        Minimap old = NewMap(93);
        NewPlayer("");
        Add(old, 99, "$piece_beehive", new Vector3(50, 0, 50));
        byte[] native = NativeMap(old);
        var trailer = new ZPackage();
        trailer.Write(3);
        trailer.Write(1);
        trailer.Write(6);
        trailer.Write(false);
        trailer.Write(false);
        var footer = new ZPackage();
        footer.Write(trailer.Size());
        footer.Write(0x444E4D50);
        byte[] future = native.Concat(trailer.GetArray()).Concat(footer.GetArray()).ToArray();
        Minimap current = NewMap(18);
        NewPlayer("42;6;50;50");
        SetMap(current, future);
        BetterMapPersistencePatch.Tick();
        Assert.That(warnings.Exists(w => w.Contains("rejected")), "unsupported trailer version was accepted");
        Assert.That(
            (int)Pins(current).Single().m_type == 24 && ReferenceEquals(Pins(current).Single().m_icon, sprites[6]),
            "unreadable trailer blocked legacy recovery"
        );
    }

    [Test, ClientOnly]
    public void LegacyRecoveryRunsWhenDiscoveryArrivesAfterPinsSettled()
    {
        Install();
        Minimap old = NewMap(93);
        NewPlayer("");
        Add(old, 99, "$piece_beehive", new Vector3(50, 0, 50));
        byte[] native = NativeMap(old);
        Minimap current = NewMap(18);
        Player player = NewPlayer("");
        SetMap(current, native);
        BetterMapPersistencePatch.Tick();
        Assert.That(Pins(current).Single().m_type == Minimap.PinType.Icon3, "legacy fixture did not collapse");
        player.m_customData["BetterMap.pinned"] = "42;6;50;50";
        BetterMapPersistencePatch.Tick();
        Assert.That(
            (int)Pins(current).Single().m_type == 24 && ReferenceEquals(Pins(current).Single().m_icon, sprites[6]),
            "records arriving on the same character were ignored"
        );
    }

    [Test, ClientOnly]
    public void CartographyRadiusFollowsSkillGainAndCorrectsOverwrite()
    {
        Install();
        Minimap map = NewMap(18);
        Player player = NewPlayer("");
        ConfigureSkill(player, 50);
        Set(typeof(Minimap), "m_exploreInterval", 10f, map);
        Explore(map, player);
        Assert.That(map.m_exploreRadius == 150f, "loaded skill radius not applied");
        map.m_exploreRadius = 100f;
        Explore(map, player);
        Assert.That(map.m_exploreRadius == 150f, "an overwritten radius was not corrected");

        var levels =
            (Dictionary<Skills.SkillType, Skills.Skill>)
                Get(typeof(Skills), "m_skillData", Get(typeof(Player), "m_skills", player));

        levels[(Skills.SkillType)1337].m_level = 75f;
        Explore(map, player);
        Assert.That(map.m_exploreRadius == 175f, "a skill gain did not change the radius");
    }

    [Test, ClientOnly]
    public void RemoteVehicleChangesRequestRedraws()
    {
        Install();
        Minimap map = NewMap(18);
        ZDOID.Reset();
        Type tracker = BetterMap("Vehicles.VehicleTracker");
        Type trackedType = BetterMap("Vehicles.VehicleTracker+Tracked");
        Type vehicleType = BetterMap("Vehicles.VehicleTracker+Vehicle");
        object tracked = Activator.CreateInstance(trackedType, true)!;
        var pin = new Minimap.PinData { m_pos = new Vector3(10, 0, 10) };
        Set(trackedType, "Pin", pin, tracked);
        ((IDictionary)Get(tracker, "_tracked")).Add(new ZDOID(77, 1), tracked);
        object wanted = Activator.CreateInstance(vehicleType)!;
        Set(vehicleType, "Pos", new Vector3(20, 0, 20), wanted);
        Set(vehicleType, "Heading", 90f, wanted);
        ((IDictionary)Get(tracker, "_wanted")).Add(new ZDOID(77, 1), wanted);
        Redraw(map, false);
        Call(tracker, "Reconcile");
        Call(tracker, "UpdatePositions");
        Assert.That(pin.m_pos == new Vector3(20, 0, 20) && Redraw(map), "remote movement did not redraw");
        Redraw(map, false);
        Set(vehicleType, "Heading", 180f, wanted);
        ((IDictionary)Get(tracker, "_wanted"))[new ZDOID(77, 1)] = wanted;
        Call(tracker, "Reconcile");
        Assert.That(Redraw(map), "heading-only update did not redraw");
        Redraw(map, false);
        Call(tracker, "Reconcile");
        Assert.That(!Redraw(map), "unchanged vehicle forced redraw");
    }

    [Test, ClientOnly]
    public void FailedVerificationRollsBackOnlyAffectedGroup()
    {
        PrepareAll();
        Type vehicle = typeof(BetterMapVehiclePatch);
        Call(
            vehicle,
            "RedrawReconcile",
            new[] { new CodeInstruction(System.Reflection.Emit.OpCodes.Ret) },
            AccessTools.Method(BetterMap("Vehicles.VehicleTracker"), "Reconcile")
        );
        VerifyAll();
        Assert.That(
            errors.Count == 1
                && errors[0].Contains("Map.VehicleUpdates: NOT APPLIED")
                && errors[0].Contains("Reconcile"),
            "vehicle failure did not name the rejected rewrite: " + string.Join("\n", errors)
        );
        Assert.That(
            !BetterMapVehiclePatch.Group.Enabled
                && !Installed().Any(p => p.owner == "CrossModCompat.Map.VehicleUpdates"),
            "failed group hooks retained"
        );
        Assert.That(
            BetterMapPersistencePatch.Group.Enabled
                && Harmony
                    .GetPatchInfo(AccessTools.Method(typeof(Minimap), "UpdateExplore"))!
                    .Prefixes.Any(p => p.owner == "xtav1m.BetterMap"),
            "unrelated or BetterMap hooks removed"
        );
    }

    [Test, ClientOnly]
    public void SkippedOuterWrapperRebuildFailsVerification()
    {
        PrepareAll();
        MethodInfo explore = AccessTools.Method(typeof(Minimap), "UpdateExplore");
        new Harmony(Fixture).Patch(
            AccessTools.Method(AccessTools.TypeByName("HarmonyLib.PatchFunctions"), "UpdateWrapper"),
            prefix: Hook(nameof(SkipRebuild))
        );
        suppressRebuild = explore;

        try
        {
            VerifyAll();
        }
        finally
        {
            suppressRebuild = null;
        }

        Assert.That(
            errors.Count == 1
                && errors[0].Contains("Map.Cartography: NOT APPLIED")
                && errors[0].Contains("UpdateExplore"),
            "skipped outer wrapper rebuild did not fail Map.Cartography: " + string.Join("\n", errors)
        );
        Assert.That(
            !BetterMapCartographyPatch.Group.Enabled
                && !Installed().Any(p => p.owner == "CrossModCompat.Map.Cartography"),
            "failed cartography group stayed enabled or left hooks"
        );
        Assert.That(BetterMapSessionPatch.Group.Enabled, "unrelated group disabled");
    }

    // No SetUp here, this one has to pass without BetterMap.dll
    [TestFixture]
    public sealed class WithoutBetterMap
    {
        [Test]
        public void AbsentLeavesAllIntegrationsInactive()
        {
            Program.ResetGroups();

            foreach (MapGroup group in groups)
            {
                group.Prepare(null, null);
                group.Verify();
            }

            Assert.That(!Installed().Any(), "absent mod installed hooks");
        }
    }
}
