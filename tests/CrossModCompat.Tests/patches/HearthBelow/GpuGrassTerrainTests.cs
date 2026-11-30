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
    private const string GpuSlot = "ValheimMods.Shared.GpuGrass";
    private const string VcpOwner = "MidnightsFX.ValheimCommunityPatch";

    private Assembly? steady;
    private Assembly? far;
    private Assembly? vcp;
    private GpuGrassLab lab = null!;

    [OneTimeSetUp]
    public void SetUpFixture()
    {
        if (Program.IsServer)
            return;

        steady = Load(Program.Profile, "Ivvty-SteadyFrame", "SteadyFrame.dll");
        far = Load(Program.Profile, "Ivvty-FarLands", "FarLands.dll");
        Assembly hearth = Load(Program.Profile, "Azumatt-HearthBelow", "HearthBelow.dll")!;
        vcp = Load(Program.Profile, "MidnightMods-ValheimCommunityPatch", "ValheimCommunityPatch.dll");
        lab = new GpuGrassLab(Program.Profile, hearth, steady, far);
    }

    [TearDown]
    public void TearDown() => GpuGrassTerrainPatch.Group.Reset();

    [Test, ClientOnly]
    public void OptionalAbsenceLeavesConstructionAndDrawingUntouched()
    {
        GpuGrassTerrainPatch.Prepare(null, null, null);
        GpuGrassTerrainPatch.Verify();
        Assert.That(!Harmony.HasAnyPatches(GpuGrassTerrainPatch.Group.Owner), "absence installed hooks");
    }

    [TestCase("SteadyFrame")]
    [TestCase("FarLands")]
    [ClientOnly]
    public void ModKeepsColliderConstruction(string modName)
    {
        Assembly? mod = modName == "SteadyFrame" ? steady : far;
        if (mod == null)
            Assert.Ignore(modName + ".dll is not installed in PROFILE_PATH.");

        WithScene(scene => lab.ModKeepsColliderConstruction(scene, mod));
    }

    [Test, ClientOnly]
    public void HearthBelowOrHelperAbsenceAltersNothing() =>
        WithScene(_ => lab.HearthBelowOrHelperAbsenceAltersNothing());

    [Test, ClientOnly]
    public void CachedAndForeignHooksCannotRestoreHeightmapConstruction() =>
        WithScene(lab.CachedAndForeignHooksCannotRestoreHeightmapConstruction);

    [Test, ClientOnly]
    public void ElectsOneCopyAndPreservesRendererActivity() => WithScene(lab.ElectsOneCopyAndPreservesRendererActivity);

    [Test, ClientOnly]
    public void VcpInstanceGrowthSurvivesGpuGrassProviders()
    {
        if (vcp == null)
            Assert.Ignore("ValheimCommunityPatch.dll is not installed in PROFILE_PATH.");

        if (steady == null && far == null)
            Assert.Ignore("SteadyFrame.dll and FarLands.dll are not installed in PROFILE_PATH.");

        WithScene(scene => lab.VcpInstanceGrowthSurvivesGpuGrassProviders(scene, vcp));
    }

    [Test, ClientOnly]
    public void RejectsUnknownProvidersAndRollsBackIncompleteGroup() =>
        WithScene(_ => lab.RejectsUnknownProvidersAndRollsBackIncompleteGroup());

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

    private void WithScene(Action<Scene> action)
    {
        using var scene = new Scene(steady, far);
        action(scene);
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

    private sealed class GpuGrassLab
    {
        private readonly string profile;
        private readonly Assembly hearth;
        private readonly Assembly? steady;
        private readonly Assembly? far;

        internal GpuGrassLab(string profile, Assembly hearth, Assembly? steady, Assembly? far)
        {
            this.profile = profile;
            this.hearth = hearth;
            this.steady = steady;
            this.far = far;
        }

        internal void ModKeepsColliderConstruction(Scene scene, Assembly mod)
        {
            Type gpu = mod.GetType("ValheimMods.Shared.GpuGrass", true)!;
            Type mapType = gpu.GetNestedType("TerrainCopy", BindingFlags.NonPublic)!;
            object map = Activator.CreateInstance(mapType, true)!;
            Set(mapType, "Width", map, 1);
            Set(mapType, "Scale", map, 1f);
            Set(mapType, "Heights", map, new[] { 10f, 10f, 10f, 10f });
            object[] ground = [map, 0f, 0f, 0f, Vector3.zero];
            Call(gpu, "GroundOf", ground);
            Assert.That(
                (float)ground[3] == 10f,
                "the real worker should still read its baseline, not the voxel fixture's height 2"
            );
            Assert.That(!scene.NativeConstruction(gpu, true), "unpatched ordinary mode did not reproduce suppression");
            GpuGrassTerrainPatch.Prepare(hearth, mod == steady ? steady : null, mod == far ? far : null);
            GpuGrassTerrainPatch.Verify();

            foreach (bool verification in new[] { false, true })
            {
                scene.Verification(verification);

                foreach (bool drawing in new[] { false, true })
                {
                    Assert.That(
                        scene.NativeConstruction(gpu, drawing),
                        $"native construction suppressed with drawing={drawing}, verification={verification}"
                    );
                }
            }
        }

        internal void HearthBelowOrHelperAbsenceAltersNothing()
        {
            GpuGrassTerrainPatch.Prepare(null, steady, far);
            Assert.That(
                !Harmony.HasAnyPatches(GpuGrassTerrainPatch.Group.Owner),
                "HearthBelow absence installed hooks"
            );
            GpuGrassTerrainPatch.Prepare(hearth, null, null);
            Assert.That(!Harmony.HasAnyPatches(GpuGrassTerrainPatch.Group.Owner), "helper absence installed hooks");
        }

        internal void CachedAndForeignHooksCannotRestoreHeightmapConstruction(Scene scene)
        {
            Type gpu = (steady ?? far)!.GetType("ValheimMods.Shared.GpuGrass", true)!;
            Assert.That(!scene.NativeConstruction(gpu, true), "ordinary-mode control did not build off thread");
            new Harmony(FixtureOwner).Patch(
                AccessTools.Method(typeof(ClutterSystem), "GenerateVegPatch"),
                prefix: new HarmonyMethod(typeof(GpuGrassTerrainTests), nameof(Observe))
            );
            Assert.That(
                !scene.NativeConstruction(gpu, true),
                "the mod no longer caches the original foreign-hook answer"
            );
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

        internal void ElectsOneCopyAndPreservesRendererActivity(Scene scene)
        {
            GpuGrassTerrainPatch.Prepare(hearth, steady, far);
            GpuGrassTerrainPatch.Verify();

            foreach (bool steadyRuns in steady == null ? new[] { false } : [true, false])
                ElectionRound(scene, steadyRuns);
        }

        internal void ElectionRound(Scene scene, bool steadyRuns)
        {
            {
                var offers = new List<object[]>();
                scene.Domain(GpuSlot, offers);
                scene.Domain(GpuSlot + ".elected", null);
                string? installed = null;
                foreach (Assembly mod in new[] { far, steady }.Where(a => a != null).Cast<Assembly>())
                {
                    Type gpu = mod.GetType("ValheimMods.Shared.GpuGrass", true)!;
                    bool runs = mod != steady || steadyRuns;
                    Call(
                        gpu,
                        "Offer",
                        mod == steady ? Mods.SteadyFrame : Mods.FarLands,
                        (Func<bool?>)(() => true),
                        () => runs
                    );
                    // Stub just the renderer install callback, let Offer/Elect run for real
                    offers[offers.Count - 1][2] = (Action)(() => installed = mod.GetName().Name);
                }

                Call((steady ?? far)!.GetType("ValheimMods.Shared.GpuGrass", true)!, "Elect");
                string? expected = null;
                if (steadyRuns)
                    expected = "SteadyFrame";
                else if (far != null)
                    expected = "FarLands";

                Assert.That(installed == expected, "wrong elected helper: " + installed);

                if (expected == null)
                    return;

                Type winner = (expected == "SteadyFrame" ? steady : far)!.GetType("ValheimMods.Shared.GpuGrass", true)!;
                scene.Domain(
                    GpuSlot + ".active",
                    (Func<bool>)
                        Delegate.CreateDelegate(typeof(Func<bool>), AccessTools.PropertyGetter(winner, "Active"))
                );

                foreach (bool ready in new[] { false, true })
                {
                    foreach (bool wanted in new[] { false, true })
                    {
                        scene.Field(winner, "_ready", ready);
                        scene.Field(winner, "_wanted", wanted);
                        bool active = (bool)AccessTools.PropertyGetter(winner, "AnyActive").Invoke(null, null);
                        Assert.That(
                            active == (ready && wanted),
                            "construction integration changed renderer readiness or its request"
                        );
                        Assert.That(
                            scene.NativeConstruction(winner, active),
                            "elected renderer suppressed native construction"
                        );
                        scene.Radius(profile, active);
                    }
                }
            }
        }

        // VCP decides from the hooks on its own targets; the GPU grass providers add only postfixes there
        internal void VcpInstanceGrowthSurvivesGpuGrassProviders(Scene scene, Assembly vcp)
        {
            Type memory = vcp.GetType("ValheimCommunityPatch.Patches.Performance.GrassInstanceMemoryPatch", true)!;

            MethodInfo grow = AccessTools.Method(
                memory.GetNestedType("GrowthHooks", BindingFlags.NonPublic),
                "AddInstancePrefix"
            );

            MethodInfo add = AccessTools.Method(typeof(InstanceRenderer), "AddInstance", [typeof(Matrix4x4)]);
            Type gpu = (steady ?? far)!.GetType("ValheimMods.Shared.GpuGrass", true)!;
            var provider = new Harmony("ValheimMods.Shared.GpuGrass");
            scene.Field(
                vcp.GetType("ValheimCommunityPatch.ValheimCommunityPatch", true)!,
                "Log",
                BepInEx.Logging.Logger.CreateLogSource(FixtureOwner)
            );

            try
            {
                foreach (string hook in new[] { "Patch_SetInstance", "Patch_SetInstances", "Patch_SetBillboard" })
                    _ = provider.CreateClassProcessor(gpu.GetNestedType(hook, BindingFlags.NonPublic)).Patch();

                new Harmony(VcpOwner).Patch(add, prefix: new HarmonyMethod(grow));
                GpuGrassTerrainPatch.Prepare(hearth, steady, far);
                GpuGrassTerrainPatch.Verify();

                foreach (object check in (Array)AccessTools.Field(memory, "Takeovers").GetValue(null))
                {
                    AccessTools.Field(check.GetType(), "_checked").SetValue(check, false);
                    Assert.That(
                        !(bool)AccessTools.Property(check.GetType(), "TakenOver").GetValue(check),
                        "GPU grass providers made VCP's instance memory fix stand down"
                    );
                }

                var renderer = (InstanceRenderer)FormatterServices.GetUninitializedObject(typeof(InstanceRenderer));
                FieldInfo matrices = AccessTools.Field(typeof(InstanceRenderer), "m_instances");
                FieldInfo count = AccessTools.Field(typeof(InstanceRenderer), "m_instanceCount");
                matrices.SetValue(renderer, new Matrix4x4[16]);
                count.SetValue(renderer, 16);
                add.Invoke(renderer, [Matrix4x4.identity]);
                Assert.That(
                    ((Matrix4x4[])matrices.GetValue(renderer)).Length == 32 && (int)count.GetValue(renderer) == 17,
                    "VCP's growth hook did not grow the real renderer array"
                );
            }
            finally
            {
                provider.UnpatchSelf();
                new Harmony(VcpOwner).Unpatch(add, grow);
            }
        }

        internal void RejectsUnknownProvidersAndRollsBackIncompleteGroup()
        {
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
                !Harmony.HasAnyPatches(GpuGrassTerrainPatch.Group.Owner)
                    && errors.Exists(m => m.Contains("NOT APPLIED")),
                "incomplete group stayed partially active"
            );
        }
    }

    private sealed class Scene : IDisposable
    {
        private readonly Stack<Action> restore = new Stack<Action>();
        private readonly IntPtr pointer = Marshal.AllocHGlobal(8);

        private readonly ClutterSystem clutter = (ClutterSystem)
            FormatterServices.GetUninitializedObject(typeof(ClutterSystem));

        private readonly ConfigFile config;

        internal Scene(Assembly? steady, Assembly? far)
        {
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

            config = new ConfigFile(Path.Combine(sandbox, "grass-never-written.cfg"), false)
            {
                SaveOnConfigSet = false,
            };

            mono_add_internal_call(
                "UnityEngine.SystemInfo::SupportsComputeShaders",
                Marshal.GetFunctionPointerForDelegate(compute)
            );
            Set(typeof(UnityEngine.Object), "m_CachedPtr", clutter, pointer);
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
                    [config, "GPU grass", "fixture"],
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

        internal void Verification(bool enabled) => config.Bind("9 - Verification", "GPU grass", false).Value = enabled;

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

        internal void Domain(string name, object? value)
        {
            object? original = AppDomain.CurrentDomain.GetData(name);
            restore.Push(() => AppDomain.CurrentDomain.SetData(name, original));
            AppDomain.CurrentDomain.SetData(name, value);
        }

        internal void Radius(string profile, bool active)
        {
            Assembly? visuals = Load(profile, "Ivvty-ValheimVisuals", "ValheimVisuals.dll");
            if (visuals == null)
                return;

            Type bridge = visuals.GetType("ValheimVisuals.SteadyFrameBridge", true)!;
            Type preset = visuals.GetType("ValheimVisuals.PresetValues", true)!;
            Field(
                visuals.GetType("ValheimVisuals.VisualsPlugin", true)!,
                "Log",
                BepInEx.Logging.Logger.CreateLogSource(FixtureOwner)
            );
            Field(bridge, "_logged", true);
            Field(bridge, "_last", active);
            object request = Activator.CreateInstance(preset)!;
            Set(preset, "UseClutterDistance", request, true);
            Set(preset, "ClutterDistance", request, 200f);
            object result = Call(bridge, "Yield", request)!;
            Assert.That(
                (bool)AccessTools.Field(preset, "UseClutterDistance").GetValue(result) == active
                    && (float)AccessTools.Field(preset, "ClutterDistance").GetValue(result) == 200f,
                "Visuals lost its 200 m request or its actual-GPU gate"
            );
        }

        public void Dispose()
        {
            GpuGrassTerrainPatch.Group.Reset();
            new Harmony(FixtureOwner).UnpatchSelf();

            while (restore.Count > 0)
                restore.Pop()();

            Marshal.FreeHGlobal(pointer);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Compute();

    private static readonly Compute compute = () => 1;

    [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_add_internal_call(string name, IntPtr method);
}
