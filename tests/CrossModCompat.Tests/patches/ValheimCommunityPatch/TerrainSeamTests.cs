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
using Object = UnityEngine.Object;

// Two zones side by side with ValheimCommunityPatch's own code. Building the ground is faked, everything about when it
// happens is the game's
[TestFixture]
public sealed class TerrainSeamTests
{
    private const string Fixture = "CrossModCompat.Tests.TerrainSeam";
    private const int Width = 2;
    private const int Row = Width + 1;

    private static readonly List<Zone> zones = [];
    private static readonly Dictionary<FieldInfo, object?> saved = [];
    private static MethodInfo built = null!;
    private static int nextPointer = 123000;

    private readonly Harmony fixture = new Harmony(Fixture);
    private Assembly? vcp;
    private Type seams = null!;
    private Zone west = null!;
    private Zone east = null!;

    private sealed class Zone
    {
        internal Heightmap Ground { get; } = Fake<Heightmap>();
        internal TerrainComp Changes { get; } = Fake<TerrainComp>();
        internal Transform Place { get; } = Fake<Transform>();
        internal Vector3 Position { get; set; }
        internal float Height { get; set; }

        // Its changes are saved but not in the world yet
        internal bool Waiting { get; set; }
        internal List<float> Heights => (List<float>)AccessTools.Field(typeof(Heightmap), "m_heights").GetValue(Ground);
    }

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string? path = Directory
            .GetFiles(
                Path.Combine(Program.Profile, "BepInEx/plugins"),
                "ValheimCommunityPatch.dll",
                SearchOption.AllDirectories
            )
            .SingleOrDefault();

        if (path == null)
            return;

        vcp = Assembly.LoadFrom(path);
        seams = vcp.GetType("ValheimCommunityPatch.Patches.Terrain.HeightSeamReconcilePatch", true);
        built = AccessTools.Method(seams, "ApplyModifiersPostfix");

        Hook(typeof(Heightmap), "Regenerate", nameof(Build));
        Hook(typeof(Heightmap), "TrySetPaintOnlyRequest", nameof(Skip));
        Hook(typeof(Heightmap), "FindHeightmap", nameof(GroundAt), typeof(Vector3));
        Hook(typeof(TerrainComp), "FindTerrainCompiler", nameof(ChangesAt));
        Hook(typeof(Component), "get_transform", nameof(PlaceOf));
        Hook(typeof(Transform), "get_position", nameof(PositionOf));
        Hook(typeof(Object), "GetInstanceID", nameof(IdOf));
        Hook(
            vcp.GetType("ValheimCommunityPatch.Patches.Terrain.TerrainCompDuplicatePatch", true),
            "FindSavedCompilers",
            nameof(IsSaved)
        );

        FieldInfo enabled = AccessTools.Field(seams, "Enabled");
        object toggle = FormatterServices.GetUninitializedObject(enabled.FieldType);
        FieldInfo off = AccessTools.Field(enabled.FieldType, "_switch");
        off.SetValue(toggle, FormatterServices.GetUninitializedObject(off.FieldType));

        var config = new ConfigFile(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox", "terrain-seams.cfg"),
            false
        );

        AccessTools
            .Field(enabled.FieldType, "_entry")
            .SetValue(toggle, config.Bind("fixture", "Fix Terrain Height Seams", true));
        Replace(enabled, toggle);
        Hook(vcp.GetType("ValheimCommunityPatch.Logger", true), "LogInfo", nameof(Skip));
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        TerrainSeamPatch.Group.Reset();
        fixture.UnpatchSelf();

        if (vcp != null)
            Forget();

        foreach (KeyValuePair<FieldInfo, object?> field in saved)
            field.Key.SetValue(null, field.Value);

        saved.Clear();
        zones.Clear();
    }

    [SetUp]
    public void SetUp()
    {
        if (vcp == null)
            Assert.Ignore("ValheimCommunityPatch is not installed");

        Forget();
        zones.Clear();
        east = Add(Width);
        west = Add(0f);
        west.Ground.Poke();
        east.Ground.Poke();
        TerrainSeamPatch.Group.Reset();
        TerrainSeamPatch.Prepare(vcp);
        TerrainSeamPatch.Verify();
        Assert.That(TerrainSeamPatch.Group.Enabled, "the group did not install");
    }

    // The west zone changes first and asks the east one to rebuild, which then changes too before it gets to that
    [TestCase(true)]
    [TestCase(false)]
    public void DiggingAlongTheEdgeLeavesNoStep(bool yours)
    {
        var steps = new List<string>();
        for (int dig = 1; dig <= 6; dig++)
        {
            foreach (Zone zone in new[] { west, east })
            {
                zone.Height = dig % 2 * 3f;

                if (yours)
                {
                    Dig(zone);
                    NextFrame();
                }
                else
                {
                    Hear(zone);
                }
            }

            NextFrame();
            NextFrame();

            for (int z = 0; z < Row; z++)
            {
                float left = west.Heights[z * Row + Width];
                float right = east.Heights[z * Row];
                if (left != west.Height || right != west.Height)
                    steps.Add($"dig {dig}: {left} and {right} instead of {west.Height}");
            }
        }

        Assert.That(steps, Is.Empty);
    }

    [Test]
    public void GroundThatNeverStaysTheSameIsStillLeftAlone()
    {
        int rebuilds = 0;
        for (; rebuilds < 50 && (rebuilds == 0 || zones.Exists(IsQueued)); rebuilds++)
        {
            west.Height++;
            east.Height--;

            if (rebuilds == 0)
                west.Ground.Poke(1);

            NextFrame();
        }

        Assert.That(rebuilds, Is.LessThan(50), "both zones keep rebuilding each other");
    }

    [Test]
    public void NeighbourThatIsForgottenMeanwhileIsLeftOut()
    {
        west.Height = 3f;
        east.Ground.Poke(1);
        east.Waiting = true;
        Assert.DoesNotThrow(() => west.Ground.Poke());
        Assert.That(west.Heights, Is.All.EqualTo(3f));

        east.Waiting = false;
        east.Height = 3f;
        east.Ground.Poke();
        NextFrame();
        Assert.That(west.Heights.Concat(east.Heights), Is.All.EqualTo(3f));
    }

    private static void Dig(Zone zone)
    {
        AccessTools
            .Method(typeof(TerrainComp), "InternalDoOperation")
            .Invoke(zone.Changes, [Vector3.zero, Vector3.zero, new TerrainOp.Settings { m_paintCleared = false }]);
        zone.Ground.Poke(1);
    }

    private static void Hear(Zone zone)
    {
        var contents = new ZPackage();
        contents.Write(2);
        contents.Write(1);
        contents.Write(Vector3.zero);
        contents.Write(1f);
        contents.Write(0);
        contents.Write(0);
        contents.Write(0d);
        ZDO zdo = ((ZNetView)AccessTools.Field(typeof(TerrainComp), "m_nview").GetValue(zone.Changes)).GetZDO();
        ZDOExtraData.Set(zdo.m_uid, ZDOVars.s_TCData, Utils.Compress(contents.GetArray()));
        Assert.That(AccessTools.Method(typeof(TerrainComp), "Load").Invoke(zone.Changes, null), Is.True);
        zone.Ground.Poke();
    }

    private static bool IsQueued(Zone zone) => (int)Waits.GetValue(zone.Ground) > 0;

    private static FieldInfo Waits => AccessTools.Field(typeof(Heightmap), "m_doLateUpdate");

    // Each zone rebuilds in its own LateUpdate, so one that already had its turn waits until the next frame
    private static void NextFrame()
    {
        foreach (Zone zone in zones)
            AccessTools.Method(typeof(Heightmap), "LateUpdate").Invoke(zone.Ground, null);
    }

    private void Forget() => ((IDictionary)AccessTools.Field(seams, "Borders").GetValue(null)).Clear();

    private static Zone Add(float x)
    {
        var zone = new Zone { Position = new Vector3(x, 0f, 0f) };
        Set(zone.Ground, "m_width", Width);
        Set(zone.Ground, "m_scale", 1f);
        Set(zone.Ground, "m_heights", Enumerable.Repeat(0f, Row * Row).ToList());
        var zdo = (ZDO)FormatterServices.GetUninitializedObject(typeof(ZDO));
        zdo.m_uid = new ZDOID(1, (uint)++nextPointer);
        ZNetView view = Fake<ZNetView>();
        Set(view, "m_zdo", zdo);
        Set(zone.Changes, "m_nview", view);
        Set(zone.Changes, "m_hmap", zone.Ground);

        Set(zone.Changes, "m_width", Width);
        Set(zone.Changes, "m_snowSettled", Array.Empty<bool>());

        foreach (string list in new[] { "m_modifiedHeight", "m_modifiedPaint" })
            Set(zone.Changes, list, Array.Empty<bool>());

        zones.Add(zone);
        return zone;
    }

    private static T Fake<T>()
        where T : Object
    {
        var made = (T)FormatterServices.GetUninitializedObject(typeof(T));
        Set(made, "m_CachedPtr", new IntPtr(++nextPointer));
        return made;
    }

    private static void Set(object target, string name, object value) =>
        (
            AccessTools.Field(target.GetType(), name) ?? throw new MissingFieldException(target.GetType().Name, name)
        ).SetValue(target, value);

    private static void Replace(FieldInfo field, object value)
    {
        saved[field] = field.GetValue(null);
        field.SetValue(null, value);
    }

    private void Hook(Type type, string name, string prefix, params Type[] arguments) =>
        fixture.Patch(
            AccessTools.Method(type, name, arguments.Length == 0 ? null : arguments),
            prefix: new HarmonyMethod(typeof(TerrainSeamTests), prefix)
        );

    private static bool Skip() => false;

    private static bool Build(Heightmap __instance)
    {
        Zone zone = zones.Single(zone => ReferenceEquals(zone.Ground, __instance));
        Waits.SetValue(__instance, 0);

        for (int i = 0; i < zone.Heights.Count; i++)
            zone.Heights[i] = zone.Height;

        built.Invoke(null, [__instance]);
        return false;
    }

    private static bool GroundAt(Vector3 __0, ref Heightmap? __result)
    {
        Vector3 point = __0;
        __result = zones.Find(zone => (zone.Position - point).sqrMagnitude < .01f)?.Ground;
        return false;
    }

    private static bool ChangesAt(Vector3 __0, ref TerrainComp? __result)
    {
        Vector3 point = __0;
        __result = zones.Find(zone => !zone.Waiting && (zone.Position - point).sqrMagnitude < .01f)?.Changes;
        return false;
    }

    private static bool IsSaved(Heightmap __0, ref bool __result)
    {
        Heightmap ground = __0;
        __result = zones.Exists(zone => zone.Waiting && ReferenceEquals(zone.Ground, ground));
        return false;
    }

    private static bool PlaceOf(Component __instance, ref Transform __result)
    {
        Component component = __instance;
        __result = zones.Single(zone => ReferenceEquals(zone.Ground, component)).Place;
        return false;
    }

    private static bool PositionOf(Transform __instance, ref Vector3 __result)
    {
        Transform place = __instance;
        __result = zones.Single(zone => ReferenceEquals(zone.Place, place)).Position;
        return false;
    }

    private static bool IdOf(Object __instance, ref int __result)
    {
        __result = ((IntPtr)AccessTools.Field(typeof(Object), "m_CachedPtr").GetValue(__instance)).ToInt32();
        return false;
    }
}
