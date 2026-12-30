using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using BepInEx;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class GpuGrassTerrainTests
{
    private const string FixtureOwner = "CrossModCompat.Tests.GpuGrass";

    private Assembly? steady;
    private Assembly? far;
    private Assembly hearth = null!;

    [OneTimeSetUp]
    public void SetUpFixture()
    {
        if (Program.IsServer)
            return;

        steady = Load(Program.Profile, "Ivvty-SteadyFrame", "SteadyFrame.dll");
        far = Load(Program.Profile, "Ivvty-FarLands", "FarLands.dll");
        hearth = Load(Program.Profile, "Azumatt-HearthBelow", "HearthBelow.dll")!;
    }

    [TearDown]
    public void TearDown() => GpuGrassTerrainPatch.Group.Reset();

    [TestCase("SteadyFrame")]
    [TestCase("FarLands")]
    [ClientOnly]
    public void ModKeepsColliderConstruction(string modName)
    {
        Assembly? mod = modName == "SteadyFrame" ? steady : far;
        if (mod == null)
            Assert.Ignore(modName + ".dll is not installed in PROFILE_PATH.");

        using var scene = new Scene(steady, far);
        Type gpu = mod.GetType("ValheimMods.Shared.GpuGrass", true)!;
        Assert.That(!scene.NativeConstruction(gpu, true), "unpatched ordinary mode did not reproduce suppression");
        GpuGrassTerrainPatch.Prepare(hearth, mod == steady ? steady : null, mod == far ? far : null);
        GpuGrassTerrainPatch.Verify();

        Assert.That(scene.NativeConstruction(gpu, true), "native construction suppressed");
    }

    [Test, ClientOnly]
    public void HearthBelowOrHelperAbsenceAltersNothing()
    {
        using var scene = new Scene(steady, far);
        GpuGrassTerrainPatch.Prepare(null, steady, far);
        Assert.That(!Harmony.HasAnyPatches(GpuGrassTerrainPatch.Group.Owner), "HearthBelow absence installed hooks");
        GpuGrassTerrainPatch.Prepare(hearth, null, null);
        Assert.That(!Harmony.HasAnyPatches(GpuGrassTerrainPatch.Group.Owner), "helper absence installed hooks");
    }

    [Test, ClientOnly]
    public void CachedAndForeignHooksCannotRestoreHeightmapConstruction()
    {
        using var scene = new Scene(steady, far);
        Type gpu = (steady ?? far)!.GetType("ValheimMods.Shared.GpuGrass", true)!;
        Assert.That(!scene.NativeConstruction(gpu, true), "ordinary-mode control did not build off thread");
        new Harmony(FixtureOwner).Patch(
            AccessTools.Method(typeof(ClutterSystem), "GenerateVegPatch"),
            prefix: new HarmonyMethod(typeof(GpuGrassTerrainTests), nameof(Observe))
        );
        Assert.That(!scene.NativeConstruction(gpu, true), "the mod no longer caches the original foreign-hook answer");
        GpuGrassTerrainPatch.Prepare(hearth, steady, far);
        GpuGrassTerrainPatch.Verify();
        Assert.That(scene.NativeConstruction(gpu, true), "cached false bypassed collider construction");
        new Harmony(FixtureOwner).Patch(
            AccessTools.Method(gpu, "ForeignBuild"),
            prefix: new HarmonyMethod(typeof(GpuGrassTerrainTests), nameof(Observe))
        );
        new Harmony(FixtureOwner).Patch(
            AccessTools.Method(gpu, "BuildPass"),
            prefix: new HarmonyMethod(typeof(GpuGrassTerrainTests), nameof(Observe))
        );
        Assert.That(scene.NativeConstruction(gpu, true), "Harmony repatching restored the array-only worker");
        new Harmony(FixtureOwner).UnpatchSelf();
        Assert.That(scene.NativeConstruction(gpu, true), "foreign-hook removal restored the array-only worker");
    }

    [Test, ClientOnly]
    public void RejectsUnknownProvidersAndRollsBackIncompleteGroup()
    {
        using var scene = new Scene(steady, far);
        _ = Assert.Catch<NotSupportedException>(
            () => GpuGrassTerrainPatch.Prepare(hearth, typeof(GpuGrassTerrainTests).Assembly, null),
            "unknown mod bytes accepted"
        );
        Assert.That(!Harmony.HasAnyPatches(GpuGrassTerrainPatch.Group.Owner), "unknown build left hooks");
        GpuGrassTerrainPatch.Prepare(hearth, steady, far);
        Type gpu = (steady ?? far)!.GetType("ValheimMods.Shared.GpuGrass", true)!;
        new Harmony(GpuGrassTerrainPatch.Group.Owner).Unpatch(
            AccessTools.Method(gpu, "ForeignBuild"),
            HarmonyPatchType.Prefix,
            GpuGrassTerrainPatch.Group.Owner
        );
        var errors = new List<string>();
        using (LogScope.Capture(error: errors.Add))
            GpuGrassTerrainPatch.Verify();

        Assert.That(
            !Harmony.HasAnyPatches(GpuGrassTerrainPatch.Group.Owner) && errors.Exists(m => m.Contains("NOT APPLIED")),
            "incomplete group stayed partially active"
        );
    }

    [Test, ServerOnly]
    public void DedicatedBuildIsInactive()
    {
        Assembly invalid = typeof(GpuGrassTerrainTests).Assembly;
        GpuGrassTerrainPatch.Prepare(invalid, invalid, invalid);
        GpuGrassTerrainPatch.Verify();
        Assert.That(
            !Harmony.HasAnyPatches(GpuGrassTerrainPatch.Group.Owner),
            "dedicated server installed graphics hooks"
        );
    }

    private static Assembly? Load(string profile, string package, string name)
    {
        string path = Path.Combine(profile, "BepInEx", "plugins", package, name);
        return File.Exists(path) ? Assembly.LoadFrom(path) : null;
    }

    private static object? Call(Type type, string name, params object[] arguments) =>
        AccessTools.Method(type, name).Invoke(null, arguments);

    private static void Set(Type type, string name, object? instance, object? value) =>
        AccessTools.Field(type, name).SetValue(instance, value);

    private static void Observe() { }

    private sealed class Scene : IDisposable
    {
        private readonly Stack<Action> restore = new Stack<Action>();
        private readonly NativeFakes native = new();
        private readonly ClutterSystem clutter;

        internal Scene(Assembly? steady, Assembly? far)
        {
            clutter = native.Fake<ClutterSystem>();
            GpuGrassTerrainPatch.Group.Reset();
            string sandbox = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox");
            AccessTools
                .Method(typeof(Paths), "SetExecutablePath")
                .Invoke(
                    null,
                    [
                        Path.Combine(sandbox, "valheim.exe"),
                        Path.Combine(sandbox, "BepInEx"),
                        Path.GetDirectoryName(typeof(ClutterSystem).Assembly.Location)!,
                        Array.Empty<string>(),
                    ]
                );

            var config = new ConfigFile(Path.Combine(sandbox, "grass-never-written.cfg"), false)
            {
                SaveOnConfigSet = false,
            };

            mono_add_internal_call(
                "UnityEngine.SystemInfo::SupportsComputeShaders",
                Marshal.GetFunctionPointerForDelegate(compute)
            );
            Field(typeof(ClutterSystem), "m_instance", clutter);
            Field(
                typeof(ClutterSystem),
                "m_patches",
                Activator.CreateInstance(AccessTools.Field(typeof(ClutterSystem), "m_patches").FieldType),
                clutter
            );
            clutter.m_clutter = [new ClutterSystem.Clutter { m_enabled = true }];

            foreach (Assembly mod in new[] { steady, far }.Where(a => a != null).Cast<Assembly>())
            {
                Type gpu = mod.GetType("ValheimMods.Shared.GpuGrass", true)!;
                Field(gpu, "_log", BepInEx.Logging.Logger.CreateLogSource(FixtureOwner));
                Field(gpu, "_buildFor", clutter);
                Field(gpu, "_foreignChecked", null);
                Field(gpu, "_foreign", false);
                Field(gpu, "_buildOn", false);
                Field(gpu, "_buildLast", false);
                Field(gpu, "_holding", false);
                Field(gpu, "_buildBroken", false);
                Field(gpu, "BuildPaused", false);
                Field(gpu, "_buildKindsFrame", Time.frameCount);
                Field(gpu, "_buildKindsOk", true);
                Type kind = gpu.GetNestedType("BuildKind", BindingFlags.NonPublic)!;
                var kinds = Array.CreateInstance(kind, 1);
                kinds.SetValue(Activator.CreateInstance(kind, true), 0);
                Field(gpu, "_buildKinds", kinds);
            }

            if (steady != null)
            {
                Type settings = steady.GetType("SteadyFrame.Core.SteadySettings", true)!;
                object values = FormatterServices.GetUninitializedObject(settings);
                Type verification = steady.GetType("SteadyFrame.Core.Verification", true)!;
                var all = (IList)AccessTools.Field(verification, "All").GetValue(null);
                int count = all.Count;

                object check = Activator.CreateInstance(
                    verification,
                    BindingFlags.Instance | BindingFlags.NonPublic,
                    null,
                    [config, "GPU grass", "fixture", ""],
                    null
                )!;

                restore.Push(() =>
                {
                    while (all.Count > count)
                        all.RemoveAt(all.Count - 1);
                });

                Set(settings, "VerifyGpuGrass", values, check);
                Field(steady.GetType("SteadyFrame.SteadyFramePlugin", true)!, "Cfg", values);
            }
        }

        internal bool NativeConstruction(Type gpu, bool drawing)
        {
            Call(gpu, "BuildPass", drawing);
            Type build = gpu.GetNestedType("Patch_Build", BindingFlags.NonPublic)!;
            try
            {
                Call(build, "Prefix", clutter);
                return clutter.m_clutter[0].m_enabled;
            }
            finally
            {
                Call(build, "Finalizer", clutter);
            }
        }

        internal void Field(Type type, string name, object? value, object? instance = null)
        {
            FieldInfo field = AccessTools.Field(type, name);
            object? original = field.GetValue(instance);
            restore.Push(() => field.SetValue(instance, original));
            field.SetValue(instance, value);
        }

        public void Dispose()
        {
            GpuGrassTerrainPatch.Group.Reset();
            new Harmony(FixtureOwner).UnpatchSelf();

            while (restore.Count > 0)
                restore.Pop()();

            native.Dispose();
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Compute();

    private static readonly Compute compute = () => 1;

    [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_add_internal_call(string name, IntPtr method);
}
