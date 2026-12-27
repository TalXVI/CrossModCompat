using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

[TestFixture]
[ClientOnly]
public sealed class FarLandsTileTests
{
    private const string Fixture = "CrossModCompat.Tests.FarLandsTile";
    private static RenderGroupSubscriber land = null!;

    private readonly Harmony fixture = new Harmony(Fixture);
    private readonly FieldInfo current = AccessTools.Field(typeof(RenderGroupSystem), "s_instance");
    private Assembly? far;
    private object? previous;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string? path = Directory
            .GetFiles(Path.Combine(Program.Profile, "BepInEx/plugins"), "FarLands.dll", SearchOption.AllDirectories)
            .SingleOrDefault();

        if (path == null)
            return;

        far = Assembly.LoadFrom(path);
        previous = current.GetValue(null);
        Hook(AccessTools.Method(typeof(GameObject), "GetComponent", [typeof(Type)]), nameof(LandOf));
        Hook(AccessTools.PropertySetter(typeof(Renderer), "enabled"), nameof(Skip));
        Hook(AccessTools.Method(typeof(Object), "Destroy", [typeof(Object)]), nameof(Skip));
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        FarLandsTilePatch.Group.Reset();
        fixture.UnpatchSelf();
        current.SetValue(null, previous);
    }

    // Unity never calls OnDisable on a tile that was never switched on, so nobody but us signs it off
    [Test]
    public void DestroyedSpareTileNoLongerListensForDungeons()
    {
        if (far == null)
            Assert.Ignore("FarLands is not installed");

        FarLandsTilePatch.Group.Reset();
        FarLandsTilePatch.Prepare(far);
        FarLandsTilePatch.Verify();
        Assert.That(FarLandsTilePatch.Group.Enabled, "the group did not install");

        RenderGroupSystem system = Fake<RenderGroupSystem>();
        FieldInfo groups = AccessTools.Field(typeof(RenderGroupSystem), "m_renderGroups");
        groups.SetValue(system, Activator.CreateInstance(groups.FieldType));
        current.SetValue(null, system);
        Type state = groups.FieldType.GetGenericArguments()[1];
        object overworld = Activator.CreateInstance(state, true);
        AccessTools.Method(groups.FieldType, "Add").Invoke(groups.GetValue(system), [RenderGroup.Overworld, overworld]);

        land = Fake<RenderGroupSubscriber>();
        AccessTools.Field(typeof(RenderGroupSubscriber), "m_renderer").SetValue(land, Fake<MeshRenderer>());
        land.Group = RenderGroup.Overworld;
        FieldInfo listeners = AccessTools.Field(state, "GroupChanged");
        Assert.That(listeners.GetValue(overworld) != null, "the tile never signed up");

        Type view = far!.GetType("FarLands.TileView", true);
        object tile = FormatterServices.GetUninitializedObject(view);
        AccessTools.Field(view, "Object").SetValue(tile, Fake<GameObject>());
        AccessTools.Method(view, "Destroy").Invoke(tile, null);
        Assert.That(listeners.GetValue(overworld) == null, "the destroyed tile still gets called at every door");
    }

    private void Hook(MethodBase target, string prefix) =>
        fixture.Patch(target, prefix: new HarmonyMethod(typeof(FarLandsTileTests), prefix));

    private static T Fake<T>()
        where T : Object
    {
        var result = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(result, new IntPtr(97001));
        return result;
    }

    private static bool LandOf(ref Component __result)
    {
        __result = land;
        return false;
    }

    private static bool Skip() => false;
}
