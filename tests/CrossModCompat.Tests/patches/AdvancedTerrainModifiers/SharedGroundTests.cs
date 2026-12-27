using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using BepInEx.Logging;
using CrossModCompat;
using HarmonyLib;
using HearthBelow.Patches;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

// Plays both sides in one process: ApplyOperation as whoever swings, RPC_ApplyOperation as the zone's owner
[TestFixture]
public sealed class SharedGroundTests
{
    private const string Fixture = "CrossModCompat.Tests.SharedGround";
    private const long Me = 1;
    private const long Other = 99;

    private static readonly Dictionary<FieldInfo, object?> saved = [];
    private static uint nextId = 88000;
    private static Transform place = null!;
    private static GameObject held = null!;
    private static Component? overlay;
    private static Type overlayType = null!;
    private static ZPackage? sent;
    private static TerrainOp.Settings? made;

    private Assembly? terrain;
    private Harmony fixture = null!;
    private TerrainComp comp = null!;
    private TerrainOp tool = null!;
    private ZDO record = null!;
    private FieldInfo[] scrolled = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string path = Path.Combine(
            Program.Profile,
            "BepInEx/plugins/Searica-AdvancedTerrainModifiers/TerrainTools.dll"
        );

        if (!File.Exists(path))
            return;

        terrain = Assembly.LoadFrom(path);
        fixture = new Harmony(Fixture);
        Type radius = Tools("Core.RadiusModifier");
        Type sharpness = Tools("Core.SharpnessModifier");
        overlayType = Tools("Visualization.OverlayVisualizer");
        scrolled =
        [
            AccessTools.Field(radius, "lastTotalDelta"),
            AccessTools.Field(sharpness, "lastTotalRaiseDelta"),
            AccessTools.Field(sharpness, "lastTotalSmoothDelta"),
            AccessTools.Field(Tools("Core.GroundLevelSpinner"), "<Value>k__BackingField"),
        ];

        foreach (FieldInfo field in scrolled)
            saved[field] = field.GetValue(null);

        place = Fake<Transform>();
        held = Fake<GameObject>();
        FakeGame();
        FakeTools();

        foreach (Type type in new[] { Tools("Core.PreciseTerrainModifier"), radius, sharpness })
            fixture.CreateClassProcessor(type).Patch();
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        SharedGroundPatch.Group.Reset();
        fixture?.UnpatchSelf();

        foreach (KeyValuePair<FieldInfo, object?> field in saved)
            field.Key.SetValue(null, field.Value);

        saved.Clear();
    }

    [SetUp]
    public void SetUp()
    {
        if (terrain == null)
            Assert.Ignore("AdvancedTerrainModifiers is not installed");

        sent = null;
        made = null;
        overlay = null;
        record = Fake<ZDO>();
        record.m_uid = new ZDOID(Me, ++nextId);

        tool.m_settings = new TerrainOp.Settings
        {
            m_level = true,
            m_levelRadius = 2f,
            m_raise = true,
            m_raiseRadius = 3f,
            m_raisePower = .5f,
            m_raiseDelta = .2f,
            m_smooth = true,
            m_smoothRadius = 4f,
            m_smoothPower = 3f,
            m_paintRadius = 2.5f,
        };

        Set(Fake(out ZNetView view), "m_zdo", record);
        Set(comp, "m_nview", view);
        SharedGroundPatch.Group.Reset();
        SharedGroundPatch.Prepare(terrain);
        SharedGroundPatch.Verify();
        Assert.That(SharedGroundPatch.Group.Enabled, "the group did not install");
    }

    [Test]
    public void OwnerUsesTheRadiusAndSharpnessOfWhoeverSwings()
    {
        record.SetOwnerInternal(Other);
        Scroll(1f, -.25f, 5f, 1f);
        Swing();
        Assert.That(record.GetOwner() == Other, "swinging took the zone from its owner");

        record.SetOwnerInternal(Me);
        Scroll(-1f, .25f, -2f, .1f);
        Receive();
        Near(made!.m_levelRadius, 3f, "level radius");
        Near(made.m_raiseRadius, 4f, "raise radius");
        Near(made.m_smoothRadius, 5f, "smooth radius");
        Near(made.m_paintRadius, 3.5f, "paint radius");
        Near(made.m_raisePower, .25f, "raise sharpness");
        Near(made.m_smoothPower, 8f, "smooth sharpness");
        AssertScrolled(-1f, .25f, -2f, .1f);
    }

    // HearthBelow puts its own data into the same message
    [TestCase(false)]
    [TestCase(true)]
    public void OwnerRaisesByTheHeightOfWhoeverSwings(bool hearth)
    {
        var other = new Harmony(Fixture + ".Hearth");
        try
        {
            if (hearth)
            {
                other.CreateClassProcessor(typeof(TerrainOpSettings_Serialize_Patch)).Patch();
                other.CreateClassProcessor(typeof(TerrainOpSettings_Deserialize_Patch)).Patch();
            }

            overlay = (Component)Fake(Tools("Visualization.RaiseGroundOverlayVisualizer"));
            tool.m_settings.m_level = tool.m_settings.m_smooth = tool.m_settings.m_paintCleared = false;
            record.SetOwnerInternal(Other);
            Scroll(0f, 0f, 0f, .35f);
            Swing();
            Assert.That(record.GetOwner() == Other, "swinging took the zone from its owner");

            record.SetOwnerInternal(Me);
            Scroll(0f, 0f, 0f, .8f);
            Receive();
            Near(made!.m_raiseDelta, .35f, "raise height");
            Assert.That(float.IsNegativeInfinity(made.m_raiseRadius), "the raise lost its square");
            AssertScrolled(0f, 0f, 0f, .8f);
        }
        finally
        {
            other.UnpatchSelf();
        }
    }

    [Test]
    public void ZoneWithoutOwnerIsTaken()
    {
        record.SetOwnerInternal(0);
        Swing();
        Assert.That(record.GetOwner() == Me, "nobody is left to make the change");
    }

    private void Swing()
    {
        AccessTools.Method(typeof(TerrainComp), "ApplyOperation").Invoke(comp, [tool]);
        Assert.That(sent != null, "the change was not sent");
    }

    private void Receive()
    {
        sent!.SetPos(0);
        AccessTools.Method(typeof(TerrainComp), "RPC_ApplyOperation").Invoke(comp, [Other, sent]);
        Assert.That(made != null, "the owner did not make the change");
    }

    private void Scroll(params float[] values)
    {
        for (int i = 0; i < values.Length; i++)
            scrolled[i].SetValue(null, values[i]);
    }

    private void AssertScrolled(params float[] values)
    {
        for (int i = 0; i < values.Length; i++)
            Near((float)scrolled[i].GetValue(null), values[i], "the owner's own " + scrolled[i].Name);
    }

    private void FakeGame()
    {
        Hook(typeof(Component), "get_transform", nameof(Place));
        Hook(typeof(Component), "get_gameObject", nameof(Held));
        Hook(typeof(Component), "GetComponentInChildren", nameof(Overlay), typeof(Type), typeof(bool));
        Hook(typeof(Transform), "get_position", nameof(Position));
        Hook(typeof(Object), "get_name", nameof(Name));
        Hook(typeof(ZNetView), "InvokeRPC", nameof(Send), typeof(string), typeof(object[]));
        Hook(typeof(ZDOMan), "ClientChanged", nameof(Skip));
        Hook(typeof(ZNet), "IsServer", nameof(Yes));
        Hook(typeof(TerrainComp), "Save", nameof(Skip));
        Hook(typeof(Heightmap), "Poke", nameof(Skip));

        fixture.Patch(
            AccessTools.Method(typeof(TerrainComp), "InternalDoOperation"),
            prefix: new HarmonyMethod(typeof(SharedGroundTests), nameof(Make)) { priority = Priority.Last }
        );

        Set(Fake(out ZDOMan man), "m_sessionID", Me);
        Replace(typeof(ZDOMan), "s_instance", man);
        Replace(typeof(ZNet), "m_instance", Fake<ZNet>());
        comp = Fake<TerrainComp>();
        Set(comp, "m_initialized", true);
        Set(comp, "m_hmap", Fake<Heightmap>());
        tool = Fake<TerrainOp>();

        Set(
            Fake(out ObjectDB database),
            "m_terrainOpsByHash",
            new Dictionary<int, TerrainOp> { ["hoe".GetStableHashCode()] = tool }
        );

        Replace(typeof(ObjectDB), "m_instance", database);
    }

    private void FakeTools()
    {
        Type main = Tools("TerrainTools");
        object plugin = Fake(main);

        var config = new ConfigFile(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox", "shared-ground.cfg"),
            false
        );

        Set(plugin, "maxRadius", config.Bind("fixture", "radius", 10f));
        Replace(main, "Instance", plugin);
        Replace(terrain!.GetType("Logging.Log", true), "logSource", new ManualLogSource(Fixture));
    }

    private Type Tools(string name)
    {
        Type? type = terrain!.GetType("TerrainTools." + name);
        return type ?? throw new TypeLoadException(name);
    }

    private static void Replace(Type type, string name, object value)
    {
        FieldInfo field = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.Name, name);
        saved[field] = field.GetValue(null);
        field.SetValue(null, value);
    }

    private static T Fake<T>()
        where T : class => (T)Fake(typeof(T));

    private static T Fake<T>(out T made)
        where T : class => made = Fake<T>();

    private static object Fake(Type type)
    {
        object result = FormatterServices.GetUninitializedObject(type);

        if (typeof(Object).IsAssignableFrom(type))
            Set(result, "m_CachedPtr", new IntPtr(++nextId));

        return result;
    }

    private static void Set(object target, string name, object value) =>
        (
            AccessTools.Field(target.GetType(), name) ?? throw new MissingFieldException(target.GetType().Name, name)
        ).SetValue(target, value);

    private void Hook(Type type, string name, string prefix, params Type[] arguments) =>
        fixture.Patch(
            AccessTools.Method(type, name, arguments.Length == 0 ? null : arguments),
            prefix: new HarmonyMethod(typeof(SharedGroundTests), prefix)
        );

    private static void Near(float value, float expected, string what) =>
        Assert.That(Math.Abs(value - expected) < .001f, $"{what}: {value} != {expected}");

    private static bool Place(ref Transform __result)
    {
        __result = place;
        return false;
    }

    private static bool Held(ref GameObject __result)
    {
        __result = held;
        return false;
    }

    private static bool Overlay(Type __0, ref Component? __result)
    {
        __result = __0 == overlayType ? overlay : null;
        return false;
    }

    private static bool Position(ref Vector3 __result)
    {
        __result = Vector3.zero;
        return false;
    }

    private static bool Name(ref string __result)
    {
        __result = "hoe";
        return false;
    }

    private static bool Send(object[] __1)
    {
        sent = (ZPackage)__1[0];
        return false;
    }

    private static bool Make(TerrainOp.Settings modifier)
    {
        made = (TerrainOp.Settings)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(modifier, null);
        return false;
    }

    private static bool Yes(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool Skip() => false;
}
