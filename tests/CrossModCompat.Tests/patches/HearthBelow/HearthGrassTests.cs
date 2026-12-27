using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using HearthBelow.VoxelMagic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

[TestFixture]
[ClientOnly]
public sealed class HearthGrassTests
{
    private const string Fixture = "CrossModCompat.Tests.HearthGrass";
    private static readonly Dictionary<Component, Transform> transforms = [];
    private static readonly Dictionary<Transform, Vector3> positions = [];
    private static Camera camera = null!;
    private static int nextPointer = 95000;

    private readonly Harmony fixture = new Harmony(Fixture);
    private readonly Heightmap[] previousMaps = Heightmap.GetAllHeightmaps().ToArray();
    private readonly Player previousPlayer = Player.m_localPlayer;
    private Dictionary<Heightmap, VoxelZone> zones = null!;
    private Heightmap near = null!;
    private Heightmap far = null!;
    private ClutterSystem grass = null!;
    private VoxelZone zone = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        Hook(typeof(Component), "get_transform", nameof(TransformOf));
        Hook(typeof(Transform), "get_position", nameof(PositionOf));
        Hook(typeof(Utils), "GetMainCamera", nameof(CameraOf));
        Hook(typeof(GameCamera), "InFreeFly", nameof(No));
        zones = (Dictionary<Heightmap, VoxelZone>)AccessTools.Field(typeof(VoxelWorld), "Zones").GetValue(null);
        camera = Place(Fake<Camera>(), Vector3.zero);
        near = Map(Vector3.zero);
        far = Map(new Vector3(192f, 0f, 0f));
        grass = Fake<ClutterSystem>();
        grass.m_distance = 48f;
        Player.m_localPlayer = null!;
        Heightmap.GetAllHeightmaps().Clear();
        Heightmap.GetAllHeightmaps().AddRange(new[] { near, far });
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        HearthGrassPatch.Group.Reset();
        fixture.UnpatchSelf();
        zones.Clear();
        transforms.Clear();
        positions.Clear();
        Player.m_localPlayer = previousPlayer;
        Heightmap.GetAllHeightmaps().Clear();
        Heightmap.GetAllHeightmaps().AddRange(previousMaps);
    }

    [SetUp]
    public void SetUp()
    {
        zones.Clear();
        zone = (VoxelZone)FormatterServices.GetUninitializedObject(typeof(VoxelZone));
        zone.Root = Fake<GameObject>();
        Parts("_dirty");
        Parts("_baking");
        HearthGrassPatch.Group.Reset();
        HearthGrassPatch.Prepare(typeof(VoxelZone).Assembly);
        HearthGrassPatch.Verify();
        Assert.That(HearthGrassPatch.Group.Enabled, "the group did not install");
    }

    [TestCase("_dirty")]
    [TestCase("_baking")]
    public void GrassWaitsUntilHearthBelowIsDone(string stage)
    {
        zones[near] = zone;
        HashSet<Vector3Int> parts = Parts(stage);
        parts.Add(Vector3Int.zero);
        Assert.That(!Ready(), "grass goes on the old ground");
        parts.Clear();
        Assert.That(Ready(), "grass never comes back");
    }

    [Test]
    public void GrassDoesNotWaitForGroundItCannotReach()
    {
        zones[far] = zone;
        Parts("_dirty").Add(Vector3Int.zero);
        Assert.That(Ready());
    }

    // The first cave in a zone takes a while, and until then you stand on the game's own ground
    [Test]
    public void GrassDoesNotWaitForNewCave()
    {
        zones[near] = zone;
        Parts("_dirty").Add(Vector3Int.zero);
        AccessTools.Field(typeof(VoxelZone), "_swapPending").SetValue(zone, true);
        Assert.That(Ready());
    }

    private bool Ready() => (bool)AccessTools.Method(typeof(ClutterSystem), "IsHeightmapReady").Invoke(grass, null);

    private HashSet<Vector3Int> Parts(string name)
    {
        FieldInfo field = AccessTools.Field(typeof(VoxelZone), name);

        if (field.GetValue(zone) is not HashSet<Vector3Int> parts)
        {
            parts = [];
            field.SetValue(zone, parts);
        }

        return parts;
    }

    private static Heightmap Map(Vector3 position)
    {
        Heightmap map = Place(Fake<Heightmap>(), position);
        map.m_width = 64;
        map.m_scale = 1f;
        return map;
    }

    private static T Place<T>(T component, Vector3 position)
        where T : Component
    {
        Transform transform = Fake<Transform>();
        transforms[component] = transform;
        positions[transform] = position;
        return component;
    }

    private static T Fake<T>()
        where T : Object
    {
        var result = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(result, new IntPtr(++nextPointer));
        return result;
    }

    private void Hook(Type type, string name, string prefix) =>
        fixture.Patch(AccessTools.Method(type, name), prefix: new HarmonyMethod(typeof(HearthGrassTests), prefix));

    private static bool TransformOf(Component __instance, ref Transform? __result)
    {
        __result = transforms.TryGetValue(__instance, out Transform transform) ? transform : null;
        return false;
    }

    private static bool PositionOf(Transform __instance, ref Vector3 __result)
    {
        __result = positions[__instance];
        return false;
    }

    private static bool CameraOf(ref Camera __result)
    {
        __result = camera;
        return false;
    }

    private static bool No(ref bool __result)
    {
        __result = false;
        return false;
    }
}
