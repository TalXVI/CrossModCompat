using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using Unity.Jobs;

[TestFixture]
public sealed class VpoTerrainBakeTests
{
    private const string Fixture = "CrossModCompat.Tests.VpoTerrainBake";
    private const string Patches = "ValheimPerformanceOptimizations.Patches.HeightmapGeneration.";
    private static readonly List<string> steps = [];

    private readonly Harmony fixture = new Harmony(Fixture);
    private readonly Harmony vpoHooks = new Harmony("dev.ontrigger.vpo");
    private Assembly? vpo;
    private MethodInfo rebuild = null!;
    private FieldInfo instance = null!;
    private object? previous;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string? path = Directory
            .GetFiles(
                Path.Combine(Program.Profile, "BepInEx/plugins"),
                "ValheimPerformanceOptimizations.dll",
                SearchOption.AllDirectories
            )
            .SingleOrDefault();

        if (path == null)
            return;

        vpo = Assembly.LoadFrom(path);
        rebuild = AccessTools.Method(typeof(Heightmap), "RebuildCollisionMesh");
        instance = AccessTools.Field(vpo.GetType(Patches + "VPOTerrainCollisionBaker", true), "_instance");
        previous = instance.GetValue(null);

        MethodInfo write = AccessTools.Method(
            vpo.GetType(Patches + "ThreadedHeightmapCollisionBakePatch", true),
            "RebuildCollisionMeshPatch"
        );

        // Neither Unity's threads nor its meshes exist here, so only the order counts
        fixture.Patch(write, prefix: new HarmonyMethod(typeof(VpoTerrainBakeTests), nameof(Write)));
        fixture.Patch(
            AccessTools.Method(typeof(JobHandle), "Complete"),
            prefix: new HarmonyMethod(typeof(VpoTerrainBakeTests), nameof(Finish))
        );
        vpoHooks.Patch(rebuild, prefix: new HarmonyMethod(write));
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (vpo == null)
            return;

        VpoTerrainBakePatch.Group.Reset();
        vpoHooks.Unpatch(rebuild, HarmonyPatchType.Prefix, vpoHooks.Id);
        fixture.UnpatchSelf();
        instance.SetValue(null, previous);
    }

    [SetUp]
    public void SetUp()
    {
        if (vpo == null)
            Assert.Ignore("ValheimPerformanceOptimizations is not installed");

        steps.Clear();
        VpoTerrainBakePatch.Group.Reset();
        VpoTerrainBakePatch.Prepare(vpo);
        VpoTerrainBakePatch.Verify();
        Assert.That(VpoTerrainBakePatch.Group.Enabled, "the group did not install");
    }

    [Test]
    public void GroundThatIsStillBakingIsFinishedBeforeItChangesAgain()
    {
        var ground = (Heightmap)FormatterServices.GetUninitializedObject(typeof(Heightmap));
        Bake(ground);
        rebuild.Invoke(ground, null);
        Assert.That(steps, Is.EqualTo(new[] { "finish", "write" }));
    }

    // Waiting for somebody else's ground would bring the stutter back that VPO gets rid of
    [Test]
    public void OtherGroundDoesNotWait()
    {
        Bake((Heightmap)FormatterServices.GetUninitializedObject(typeof(Heightmap)));
        rebuild.Invoke(FormatterServices.GetUninitializedObject(typeof(Heightmap)), null);
        Assert.That(steps, Is.EqualTo(new[] { "write" }));
    }

    private void Bake(Heightmap ground)
    {
        Type type = instance.FieldType;
        object baker = FormatterServices.GetUninitializedObject(type);
        Type entry = type.GetNestedType("BakeData", BindingFlags.NonPublic)!;
        FieldInfo waiting = AccessTools.Field(type, "pendingHeightmaps");
        var list = (IList)Activator.CreateInstance(waiting.FieldType);
        list.Add(Activator.CreateInstance(entry, ground, null));
        waiting.SetValue(baker, list);
        instance.SetValue(null, baker);
    }

    private static bool Write(ref bool __result)
    {
        steps.Add("write");
        __result = false;
        return false;
    }

    private static bool Finish()
    {
        steps.Add("finish");
        return false;
    }
}
