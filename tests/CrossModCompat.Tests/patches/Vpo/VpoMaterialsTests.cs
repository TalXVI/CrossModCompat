using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

[TestFixture]
[ClientOnly]
public sealed class VpoMaterialsTests
{
    private static readonly FieldInfo Pointer = AccessTools.Field(typeof(Object), "m_CachedPtr");
    private static readonly List<IntPtr> Pointers = [];
    private static readonly Dictionary<Object, string> Names = [];
    private static readonly Dictionary<Material, Shader> Shaders = [];
    private static readonly Dictionary<Material, float> Bumps = [];
    private static readonly Dictionary<Material, Texture> Maps = [];
    private static readonly List<Material> Loaded = [];
    private static readonly HashSet<Material> Instanced = [];
    private static int identity;
    private MaterialsFixture? materialsFixture;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string plugins = Path.Combine(Program.Profile, "BepInEx", "plugins");

        string[] vpoFiles = Directory.GetFiles(
            plugins,
            "ValheimPerformanceOptimizations.dll",
            SearchOption.AllDirectories
        );

        string[] visualsFiles = Directory.GetFiles(plugins, "ValheimVisuals.dll", SearchOption.AllDirectories);
        if (vpoFiles.Length == 0 || visualsFiles.Length == 0)
            return;

        materialsFixture = new MaterialsFixture(vpoFiles.Single(), visualsFiles.Single());
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => materialsFixture?.Dispose();

    [SetUp]
    public void SetUp() => ResetCase();

    [TearDown]
    public void TearDown() => ResetCase();

    [Test]
    public void StaysInactiveWhenOptionalModIsAbsent()
    {
        VpoMaterialsPatch.Prepare(null, null);
        VpoMaterialsPatch.Verify();
        Assert.That(!Harmony.HasAnyPatches("CrossModCompat.VPO.Materials"), "a missing mod installed a hook");
    }

    [Test]
    public void RejectsMissingOrChangedVpoBuildsBeforeInstalling()
    {
        MaterialsFixture lab = RequireFixture();
        VpoMaterialsPatch.Prepare(null, lab.Visuals);
        VpoMaterialsPatch.Prepare(lab.Vpo, null);

        try
        {
            VpoMaterialsPatch.Prepare(typeof(VpoMaterialsTests).Assembly, lab.Visuals);
            throw new Exception("unknown VPO build accepted");
        }
        catch (NotSupportedException) { }

        try
        {
            VpoMaterialsPatch.Prepare(lab.Vpo, typeof(VpoMaterialsTests).Assembly);
            throw new Exception("unknown Visuals build accepted");
        }
        catch (NotSupportedException) { }

        Assert.That(
            !Harmony.HasAnyPatches("CrossModCompat.VPO.Materials"),
            "an absent or unknown mod installed a hook"
        );
    }

    [Test]
    public void RollsBackFailedVerificationWithoutRemovingExistingShader()
    {
        MaterialsFixture lab = RequireFixture();
        (_, Shader vpoShader, _) = lab.PrepareShaders();
        Material classifierProbe = Fake<Material>();
        Shaders[classifierProbe] = vpoShader;
        Assert.That(
            !lab.HasNormalMap(classifierProbe),
            "fixture expected the unmodified classifier to reject VPO's shader"
        );
        lab.NamesSet.Add("VPO/Piece");
        var errors = new List<string>();

        using (LogScope.Capture(error: errors.Add))
        {
            VpoMaterialsPatch.Prepare(lab.Vpo, lab.Visuals);
            new Harmony("CrossModCompat.VPO.Materials").UnpatchSelf();
            VpoMaterialsPatch.Verify();
        }

        Assert.That(
            lab.NamesSet.Contains("VPO/Piece")
                && !lab.HasNormalMap(classifierProbe)
                && errors.Exists(e => e.Contains("NOT APPLIED")),
            "failed install left classifier changes or removed a pre-existing name"
        );
    }

    [Test]
    public void InvalidatesCachedShaderClassification()
    {
        MaterialsFixture lab = RequireFixture();
        (_, Shader vpoShader, _) = lab.PrepareShaders();
        Material classifierProbe = Fake<Material>();
        Shaders[classifierProbe] = vpoShader;
        Assert.That(
            !lab.HasNormalMap(classifierProbe),
            "fixture expected the unmodified classifier to reject VPO's shader"
        );
        lab.Install();
        Assert.That(lab.HasNormalMap(classifierProbe), "cached rejection survived installation");
    }

    [Test]
    public void DoesNotMultiplyAlreadyBoostedCopyTwice()
    {
        MaterialsFixture lab = RequireFixture();
        (Shader sourceShader, _, Texture2D texture) = lab.PrepareShaders();
        lab.Install();
        (_, Material clone, _) = lab.CreateBoostedClone(sourceShader, texture);
        Assert.That(Math.Abs(Bumps[clone] - 1.4f) < 0.0001f, $"clone={Bumps[clone]}");
    }

    [Test]
    public void FollowsIntensityChangesAndRestoresOriginalSourceBaseline()
    {
        MaterialsFixture lab = RequireFixture();
        (Shader sourceShader, _, Texture2D texture) = lab.PrepareShaders();
        lab.Install();
        (Material source, Material clone, object settings) = lab.CreateBoostedClone(sourceShader, texture);
        lab.SetIntensity(settings, 2f);
        lab.Apply(settings);
        float beforeRestore = Bumps[clone];
        lab.Restore();
        float afterRestore = Bumps[clone];
        Assert.That(
            Bumps[source] == 1f && Math.Abs(beforeRestore - 2f) < 0.0001f && Math.Abs(afterRestore - 1f) < 0.0001f,
            $"source={Bumps[source]} clone before restore={beforeRestore} after restore={afterRestore}"
        );
    }

    [Test]
    public void MaterialsDiscoveredAfterCopyingKeepOwnBaseline()
    {
        MaterialsFixture lab = RequireFixture();
        (Shader sourceShader, _, Texture2D texture) = lab.PrepareShaders();
        lab.Install();
        (Material untracked, Material second) = lab.CreateUntrackedClone(sourceShader, texture);
        Assert.That(Bumps[untracked] == 4f && Bumps[second] == 4f, $"source={Bumps[untracked]} clone={Bumps[second]}");
    }

    [Test]
    public void RestoresCopiesMadeBeforeVisualsTrackedSource()
    {
        MaterialsFixture lab = RequireFixture();
        (Shader sourceShader, _, Texture2D texture) = lab.PrepareShaders();
        lab.Install();
        (Material untracked, Material second) = lab.CreateUntrackedClone(sourceShader, texture);
        lab.Restore();
        Assert.That(Bumps[untracked] == 2f && Bumps[second] == 2f, "untracked source or copy did not restore");
    }

    [TestCase(false, 1f)]
    [TestCase(true, 0.5f)]
    public void RockCopiesKeepStrengthFromVpo(bool instanced, float baseline)
    {
        MaterialsFixture lab = RequireFixture();
        lab.Install();
        (Material clone, object settings) = lab.CreateRockClone(0.5f, instanced);
        lab.Apply(settings);
        float boosted = Bumps[clone];
        lab.Restore();
        Assert.That(boosted == baseline * 2f && Bumps[clone] == baseline, $"boosted={boosted} restored={Bumps[clone]}");
    }

    private MaterialsFixture RequireFixture()
    {
        if (materialsFixture == null)
            Assert.Ignore(
                "ValheimPerformanceOptimizations.dll or ValheimVisuals.dll is not installed in PROFILE_PATH."
            );

        return materialsFixture!;
    }

    private void ResetCase()
    {
        VpoMaterialsPatch.Group.Reset();
        materialsFixture?.ResetState();
        Names.Clear();
        Shaders.Clear();
        Bumps.Clear();
        Maps.Clear();
        Loaded.Clear();
        Instanced.Clear();

        foreach (IntPtr pointer in Pointers)
            Marshal.FreeHGlobal(pointer);

        Pointers.Clear();
    }

    private sealed class MaterialsFixture : IDisposable
    {
        internal readonly Assembly Vpo;
        internal readonly Assembly Visuals;
        internal readonly HashSet<string> NamesSet;
        private readonly Type replacer;
        private readonly Type materials;
        private readonly Type preset;
        private readonly MethodInfo create;
        private readonly MethodInfo sweep;
        private readonly MethodInfo apply;
        private readonly MethodInfo restore;
        private readonly MethodInfo has;
        private readonly FieldInfo vegetationShader;
        private readonly object? previousShader;
        private readonly FieldInfo rockShader;
        private readonly object? previousRockShader;
        private readonly Dictionary<Material, float> originals;
        private readonly List<Material> freshMaterials;
        private readonly Dictionary<Material, float> previousOriginals;
        private readonly List<Material> previousFresh;
        private readonly object previousApplied;
        private readonly object previousSweep;
        private readonly object normalMapped;
        private readonly Dictionary<int, bool> known;
        private readonly HashSet<string> previousNames;
        private readonly Dictionary<int, bool> previousKnown;
        private readonly Harmony fixture = new Harmony("CrossModCompat.Tests.VpoMaterials");

        internal MaterialsFixture(string vpoPath, string visualsPath)
        {
            Vpo = Assembly.LoadFrom(vpoPath);
            Visuals = Assembly.LoadFrom(visualsPath);
            replacer = Vpo.GetType(
                "ValheimPerformanceOptimizations.Patches.IndirectRendering.PieceMaterialReplacer",
                true
            )!;

            Type bundle = Vpo.GetType(
                "ValheimPerformanceOptimizations.Patches.IndirectRendering.PieceShaderBundle",
                true
            )!;

            materials = Visuals.GetType("ValheimVisuals.Materials", true)!;
            Type loaded = Visuals.GetType("ValheimVisuals.LoadedMaterials", true)!;
            preset = Visuals.GetType("ValheimVisuals.PresetValues", true)!;
            create = AccessTools.DeclaredMethod(replacer, "TryCreate");
            sweep = AccessTools.DeclaredMethod(materials, "Sweep");
            apply = AccessTools.DeclaredMethod(materials, "Apply");
            restore = AccessTools.DeclaredMethod(materials, "Restore");
            vegetationShader = AccessTools.Field(bundle, "<VegetationShader>k__BackingField");
            previousShader = vegetationShader.GetValue(null);
            rockShader = AccessTools.Field(bundle, "<StaticRockShader>k__BackingField");
            previousRockShader = rockShader.GetValue(null);
            originals = (Dictionary<Material, float>)AccessTools.Field(materials, "Original").GetValue(null);
            freshMaterials = (List<Material>)AccessTools.Field(materials, "Fresh").GetValue(null);
            previousOriginals = new Dictionary<Material, float>(originals);
            previousFresh = [.. freshMaterials];
            previousApplied = AccessTools.Field(materials, "_applied").GetValue(null);
            previousSweep = AccessTools.Field(materials, "_nextSweepAt").GetValue(null);
            Type gameShaders = Visuals.GetType("ValheimVisuals.GameShaders", true)!;
            normalMapped = AccessTools.Field(gameShaders, "NormalMapped").GetValue(null);
            has = AccessTools.DeclaredMethod(normalMapped.GetType(), "Has");
            NamesSet = (HashSet<string>)AccessTools.Field(normalMapped.GetType(), "_names").GetValue(normalMapped);
            known = (Dictionary<int, bool>)AccessTools.Field(normalMapped.GetType(), "_known").GetValue(normalMapped);
            previousNames = [.. NamesSet];
            previousKnown = new Dictionary<int, bool>(known);

            Prefix(AccessTools.Method(typeof(Material), "CreateWithMaterial"), nameof(Copy));
            Prefix(AccessTools.PropertyGetter(typeof(Material), nameof(Material.shader)), nameof(ShaderOf));
            Prefix(AccessTools.PropertySetter(typeof(Material), nameof(Material.shader)), nameof(SetShader));
            Prefix(AccessTools.PropertyGetter(typeof(Object), nameof(Object.name)), nameof(NameOf));
            Prefix(AccessTools.PropertySetter(typeof(Object), nameof(Object.name)), nameof(SetName));
            Prefix(
                AccessTools.Method(typeof(Material), nameof(Material.HasProperty), [typeof(string)]),
                nameof(HasProperty)
            );
            Prefix(AccessTools.Method(typeof(Material), nameof(Material.HasFloat), [typeof(int)]), nameof(HasFloat));
            Prefix(
                AccessTools.Method(typeof(Material), nameof(Material.HasTexture), [typeof(int)]),
                nameof(HasTexture)
            );
            Prefix(AccessTools.Method(typeof(Material), nameof(Material.GetFloat), [typeof(int)]), nameof(GetFloat));
            Prefix(
                AccessTools.Method(typeof(Material), nameof(Material.SetFloat), [typeof(int), typeof(float)]),
                nameof(SetFloat)
            );
            Prefix(
                AccessTools.Method(typeof(Material), nameof(Material.GetTexture), [typeof(int)]),
                nameof(GetTexture)
            );
            Prefix(
                AccessTools.Method(typeof(Material), nameof(Material.IsKeywordEnabled), [typeof(string)]),
                nameof(Keyword)
            );
            Prefix(AccessTools.PropertyGetter(typeof(Material), nameof(Material.renderQueue)), nameof(Queue));
            Prefix(AccessTools.PropertySetter(typeof(Material), nameof(Material.renderQueue)), nameof(IgnoreQueue));
            Prefix(
                AccessTools.PropertySetter(typeof(Material), nameof(Material.enableInstancing)),
                nameof(IgnoreInstancing)
            );
            Prefix(
                AccessTools.PropertyGetter(typeof(Material), nameof(Material.enableInstancing)),
                nameof(InstancingOf)
            );
            Prefix(
                AccessTools.Method(typeof(Material), nameof(Material.SetFloat), [typeof(string), typeof(float)]),
                nameof(SetFloat)
            );
            Prefix(AccessTools.Method(typeof(Material), nameof(Material.HasInteger), [typeof(string)]), nameof(No));
            Prefix(AccessTools.Method(typeof(Material), nameof(Material.HasFloat), [typeof(string)]), nameof(No));
            Prefix(AccessTools.DeclaredMethod(replacer, "SetKeyword"), nameof(IgnoreKeyword));
            Prefix(AccessTools.DeclaredMethod(loaded, "Get"), nameof(LoadedMaterials));
        }

        internal (Shader Source, Shader Vpo, Texture2D Texture) PrepareShaders()
        {
            Shader sourceShader = Fake<Shader>();
            Shader vpoShader = Fake<Shader>();
            Texture2D texture = Fake<Texture2D>();
            Names[sourceShader] = "Custom/Vegetation";
            Names[vpoShader] = "VPO/Vegetation";
            vegetationShader.SetValue(null, vpoShader);
            return (sourceShader, vpoShader, texture);
        }

        internal void Install()
        {
            VpoMaterialsPatch.Prepare(Vpo, Visuals);
            VpoMaterialsPatch.Verify();
        }

        internal bool HasNormalMap(Material material) => (bool)has.Invoke(normalMapped, [material]);

        internal (Material Source, Material Clone, object Settings) CreateBoostedClone(
            Shader sourceShader,
            Texture2D texture
        )
        {
            Material source = Fake<Material>();
            Names[source] = "fixture leaf";
            Shaders[source] = sourceShader;
            Bumps[source] = 1f;
            Maps[source] = texture;
            Loaded.Add(source);
            object settings = CreateSettings(1.4f);
            AccessTools.Field(materials, "_nextSweepAt").SetValue(null, float.MaxValue);
            sweep.Invoke(null, null);
            Apply(settings);
            object?[] args = [source, null];
            Assert.That((bool)create.Invoke(null, args), "replacement failed");
            var clone = (Material)args[1]!;
            Loaded.Add(clone);
            Assert.That((bool)create.Invoke(null, [source, null]), "cached replacement failed");
            sweep.Invoke(null, null);
            Apply(settings);
            return (source, clone, settings);
        }

        internal (Material Untracked, Material Clone) CreateUntrackedClone(Shader sourceShader, Texture2D texture)
        {
            Material untracked = Fake<Material>();
            Names[untracked] = "fixture stone";
            Shaders[untracked] = sourceShader;
            Bumps[untracked] = 2f;
            Maps[untracked] = texture;
            object?[] secondArgs = [untracked, null];
            Assert.That((bool)create.Invoke(null, secondArgs), "second replacement failed");
            var second = (Material)secondArgs[1]!;
            Loaded.Add(untracked);
            Loaded.Add(second);
            object settings = CreateSettings(2f);
            AccessTools.Field(materials, "_nextSweepAt").SetValue(null, float.MaxValue);
            sweep.Invoke(null, null);
            Apply(settings);
            return (untracked, second);
        }

        internal (Material Clone, object Settings) CreateRockClone(float bump, bool instanced)
        {
            Shader sourceShader = Fake<Shader>();
            Shader vpoShader = Fake<Shader>();
            Names[sourceShader] = "Custom/StaticRock";
            Names[vpoShader] = "VPO/StaticRock";
            rockShader.SetValue(null, vpoShader);

            Material source = Fake<Material>();
            Names[source] = "fixture rock";
            Shaders[source] = sourceShader;
            Bumps[source] = bump;
            Maps[source] = Fake<Texture2D>();
            Loaded.Add(source);

            if (instanced)
                Instanced.Add(source);

            object settings = CreateSettings(2f);
            AccessTools.Field(materials, "_nextSweepAt").SetValue(null, float.MaxValue);
            sweep.Invoke(null, null);
            Apply(settings);
            object?[] args = [source, null];
            Assert.That((bool)create.Invoke(null, args), "replacement failed");
            return ((Material)args[1]!, settings);
        }

        internal object CreateSettings(float intensity)
        {
            object settings = FormatterServices.GetUninitializedObject(preset);
            AccessTools.Field(preset, "NormalBoostEnabled").SetValue(settings, true);
            SetIntensity(settings, intensity);
            return settings;
        }

        internal void SetIntensity(object settings, float intensity) =>
            AccessTools.Field(preset, "NormalIntensity").SetValue(settings, intensity);

        internal void Apply(object settings) => apply.Invoke(null, [settings]);

        internal void Restore() => restore.Invoke(null, null);

        internal void ResetState()
        {
            NamesSet.Clear();
            NamesSet.UnionWith(previousNames);
            known.Clear();

            foreach (KeyValuePair<int, bool> entry in previousKnown)
                known.Add(entry.Key, entry.Value);

            originals.Clear();

            foreach (KeyValuePair<Material, float> original in previousOriginals)
                originals.Add(original.Key, original.Value);

            freshMaterials.Clear();
            freshMaterials.AddRange(previousFresh);
            AccessTools.Field(materials, "_applied").SetValue(null, previousApplied);
            AccessTools.Field(materials, "_nextSweepAt").SetValue(null, previousSweep);
            (
                (Dictionary<Material, Material>)AccessTools.Field(replacer, "ReplacementByMaterial").GetValue(null)
            ).Clear();
            vegetationShader.SetValue(null, previousShader);
            rockShader.SetValue(null, previousRockShader);
        }

        public void Dispose()
        {
            VpoMaterialsPatch.Group.Reset();
            ResetState();
            fixture.UnpatchSelf();
        }

        private void Prefix(MethodBase target, string method) =>
            fixture.Patch(
                target,
                prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(VpoMaterialsTests), method))
            );
    }

    private static T Fake<T>()
        where T : Object
    {
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AssignPointer(value);
        return value;
    }

    private static void AssignPointer(Object value)
    {
        IntPtr pointer = Marshal.AllocHGlobal(8);
        Pointers.Add(pointer);
        Marshal.WriteInt32(pointer, ++identity);
        Pointer.SetValue(value, pointer);
    }

    private static bool Copy(Material self, Material source)
    {
        AssignPointer(self);
        Names[self] = Names[source];
        Shaders[self] = Shaders[source];
        Bumps[self] = Bumps[source];

        if (Maps.TryGetValue(source, out Texture map))
            Maps[self] = map;

        return false;
    }

    private static bool ShaderOf(Material __instance, ref Shader __result)
    {
        __result = Shaders[__instance];
        return false;
    }

    private static bool SetShader(Material __instance, Shader value)
    {
        Shaders[__instance] = value;
        return false;
    }

    private static bool NameOf(Object __instance, ref string __result)
    {
        __result = Names[__instance];
        return false;
    }

    private static bool SetName(Object __instance, string value)
    {
        Names[__instance] = value;
        return false;
    }

    private static bool HasProperty(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool HasFloat(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool HasTexture(Material __instance, ref bool __result)
    {
        __result = Maps.ContainsKey(__instance);
        return false;
    }

    private static bool GetFloat(Material __instance, ref float __result)
    {
        __result = Bumps[__instance];
        return false;
    }

    private static bool SetFloat(Material __instance, float value)
    {
        Bumps[__instance] = value;
        return false;
    }

    private static bool GetTexture(Material __instance, ref Texture __result)
    {
        __result = Maps[__instance];
        return false;
    }

    private static bool Keyword(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool No(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool InstancingOf(Material __instance, ref bool __result)
    {
        __result = Instanced.Contains(__instance);
        return false;
    }

    private static bool Queue(ref int __result)
    {
        __result = 2000;
        return false;
    }

    private static bool IgnoreQueue() => false;

    private static bool IgnoreInstancing() => false;

    private static bool IgnoreKeyword() => false;

    private static bool LoadedMaterials(ref Material[] __result)
    {
        __result = Loaded.ToArray();
        return false;
    }
}
