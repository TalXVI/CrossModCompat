using System;
using System.Collections;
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
using UnityEngine;
using Object = UnityEngine.Object;

[TestFixture]
public sealed class FarLandsRenderingTests
{
    private const string Owner = "CrossModCompat.FarLands.Rendering";
    private const int LodPrefab = 1;
    private static readonly List<IntPtr> pointers = [];
    private static readonly Dictionary<Object, string> names = [];
    private static readonly Dictionary<Material, Shader> shaders = [];
    private static readonly Dictionary<Renderer, bool> hidden = [];
    private static readonly Dictionary<Renderer, bool> native = [];
    private static readonly Dictionary<Renderer, Material[]> materials = [];
    private static readonly Dictionary<Behaviour, bool> active = [];
    private static readonly Dictionary<Component, Component> companions = [];
    private static readonly Dictionary<Component, Component> parents = [];
    private static readonly Dictionary<GameObject, Component[]> children = [];
    private static readonly Dictionary<LODGroup, LOD[]> lods = [];
    private static readonly Dictionary<Component, Transform> transforms = [];
    private static readonly Dictionary<Material, Dictionary<int, float>> floats = [];
    private static readonly Dictionary<Material, HashSet<string>> keywords = [];
    private static readonly Dictionary<Material, int> queues = [];
    private static readonly Dictionary<string, int> properties = [];
    private static int identity;

    private Assembly? far;
    private Assembly? vpo;

    [OneTimeSetUp]
    public void SetUpFixture()
    {
        string plugins = Path.Combine(Program.Profile, "BepInEx/plugins");
        string? farPath = Directory.GetFiles(plugins, "FarLands.dll", SearchOption.AllDirectories).SingleOrDefault();

        string? vpoPath = Directory
            .GetFiles(plugins, "ValheimPerformanceOptimizations.dll", SearchOption.AllDirectories)
            .SingleOrDefault();

        if (farPath != null)
            far = Assembly.LoadFrom(farPath);

        if (vpoPath != null)
            vpo = Assembly.LoadFrom(vpoPath);
    }

    [OneTimeTearDown]
    public void TearDownFixture() => Program.ResetGroups();

    [Test]
    public void InactiveWhenEitherOptionalModAbsent()
    {
        FarLandsRenderingPatch.Group.Reset();

        try
        {
            FarLandsRenderingPatch.Prepare(null, null);
            FarLandsRenderingPatch.Prepare(typeof(FarLandsRenderingTests).Assembly, null);
            FarLandsRenderingPatch.Prepare(null, typeof(FarLandsRenderingTests).Assembly);
            FarLandsRenderingPatch.Verify();
            Assert.That(!Harmony.HasAnyPatches(Owner), "an absent mod installed a rendering hook");
        }
        finally
        {
            FarLandsRenderingPatch.Group.Reset();
        }
    }

    [Test, ServerOnly]
    public void InactiveOnDedicatedServer()
    {
        (Assembly farAssembly, Assembly vpoAssembly) = RequireMods();
        FarLandsRenderingPatch.Group.Reset();

        try
        {
            FarLandsRenderingPatch.Prepare(farAssembly, vpoAssembly);
            FarLandsRenderingPatch.Verify();
            Assert.That(!Harmony.HasAnyPatches(Owner), "a client rendering integration installed on a server");
        }
        finally
        {
            FarLandsRenderingPatch.Group.Reset();
        }
    }

    [Test, ClientOnly]
    public void RejectsUnauditedTargetBytes()
    {
        (Assembly farAssembly, Assembly vpoAssembly) = RequireMods();
        FarLandsRenderingPatch.Group.Reset();

        try
        {
            try
            {
                FarLandsRenderingPatch.Prepare(typeof(FarLandsRenderingTests).Assembly, vpoAssembly);
                throw new Exception("unknown FarLands accepted");
            }
            catch (NotSupportedException) { }

            try
            {
                FarLandsRenderingPatch.Prepare(farAssembly, typeof(FarLandsRenderingTests).Assembly);
                throw new Exception("unknown VPO accepted");
            }
            catch (NotSupportedException) { }

            Assert.That(!Harmony.HasAnyPatches(Owner), "an unknown target installed a rendering hook");
        }
        finally
        {
            FarLandsRenderingPatch.Group.Reset();
        }
    }

    [Test, ClientOnly]
    public void HidesPiecesRegisteredByVpoAfterFarLands() =>
        WithLab(lab => lab.HidesPiecesRegisteredByVpoAfterFarLands());

    [Test, ClientOnly]
    public void ForgetsUnloadedRenderersWhenFarLandsSkipsTheSetter() =>
        WithLab(lab => lab.ForgetsUnloadedRenderersWhenFarLandsSkipsTheSetter());

    [Test, ClientOnly]
    public void HandoffSuspendsVpoAndRestoresInNativeRange() =>
        WithLab(lab => lab.HandoffSuspendsVpoAndRestoresInNativeRange());

    [Test, ClientOnly]
    public void RestoreRespectsVpoDisableAndLaterReenable() =>
        WithLab(lab => lab.RestoreRespectsVpoDisableAndLaterReenable());

    [Test, ClientOnly]
    public void RetainsHiddenPieceAcrossVpoComponentToggle() =>
        WithLab(lab => lab.RetainsHiddenPieceAcrossVpoComponentToggle());

    [Test, ClientOnly]
    public void LodKeepAndRestoreUpdateVpoDistances() => WithLab(lab => lab.LodKeepAndRestoreUpdateVpoDistances());

    [Test, ClientOnly]
    public void RetainsShaderSelectionAfterVpoMaterialReplacement() =>
        WithShaderFixture(shaderFixture => shaderFixture.RetainsShaderSelectionAfterVpoMaterialReplacement());

    [Test, ClientOnly]
    public void MaterialReadsAndCopiesRetainShaderSemantics() =>
        WithShaderFixture(shaderFixture => shaderFixture.MaterialReadsAndCopiesRetainShaderSemantics());

    [Test, ClientOnly]
    public void RestoresSuspendedInstancesAfterRewriteLosesAnchor() =>
        WithLab(lab => lab.RestoresSuspendedInstancesAfterRewriteLosesAnchor());

    [Test, ClientOnly]
    public void RollsBackGroupWhenVerificationLosesHook() =>
        WithLab(lab => lab.RollsBackGroupWhenVerificationLosesHook());

    [Test, ClientOnly]
    public void RejectsChangedIlWithoutPartialRewrite() => WithLab(lab => lab.RejectsChangedIlWithoutPartialRewrite());

    private (Assembly Far, Assembly Vpo) RequireMods()
    {
        if (far == null || vpo == null)
            Assert.Ignore("FarLands.dll or ValheimPerformanceOptimizations.dll is not installed in PROFILE_PATH.");

        return (far!, vpo!);
    }

    private void WithLab(Action<FarLandsLab> action)
    {
        (Assembly farAssembly, Assembly vpoAssembly) = RequireMods();
        FarLandsRenderingPatch.Group.Reset();
        var errors = new List<string>();
        using var log = LogScope.Capture(error: errors.Add);
        using var lab = new FarLandsLab(farAssembly, vpoAssembly);
        Assert.That(FarLandsRenderingPatch.Group.Enabled, Is.True, string.Join("\n", errors));
        action(lab);
    }

    private void WithShaderFixture(Action<ShaderFixture> action) =>
        WithLab(lab =>
        {
            using var shaderFixture = new ShaderFixture(lab);
            shaderFixture.Activate();
            action(shaderFixture);
        });

    private static T Fake<T>()
        where T : Object => (T)Fake(typeof(T));

    private static Object Fake(Type type)
    {
        var value = (Object)FormatterServices.GetUninitializedObject(type);
        AssignPointer(value);
        return value;
    }

    private static void AssignPointer(Object value)
    {
        IntPtr pointer = Marshal.AllocHGlobal(8);
        pointers.Add(pointer);
        Marshal.WriteInt32(pointer, ++identity);
        AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(value, pointer);
    }

    private static Shader MakeShader(string name)
    {
        Shader shader = Fake<Shader>();
        names[shader] = name;
        return shader;
    }

    private static Material Material(Shader shader)
    {
        Material material = Fake<Material>();
        shaders[material] = shader;
        names[material] = "fixture " + names[shader];
        floats[material] = [];
        keywords[material] = [];
        queues[material] = 2000;
        return material;
    }

    private static bool NameOf(Object __instance, ref string __result)
    {
        __result = names[__instance];
        return false;
    }

    private static bool SetName(Object __instance, string value)
    {
        names[__instance] = value;
        return false;
    }

    private static bool ShaderOf(Material __instance, ref Shader __result)
    {
        __result = shaders[__instance];
        return false;
    }

    private static bool Hidden(Renderer __instance, ref bool __result)
    {
        __result = hidden[__instance];
        return false;
    }

    private static bool SetHidden(Renderer __instance, bool value)
    {
        hidden[__instance] = value;
        return false;
    }

    private static bool Native(Renderer __instance, ref bool __result)
    {
        __result = native[__instance];
        return false;
    }

    private static bool SetNative(Renderer __instance, bool value)
    {
        native[__instance] = value;
        return false;
    }

    private static bool Materials(Renderer __instance, ref Material[] __result)
    {
        __result = (Material[])materials[__instance].Clone();
        return false;
    }

    private static bool Active(Behaviour __instance, ref bool __result)
    {
        __result = active[__instance];
        return false;
    }

    private static bool SetActive(Behaviour __instance, bool value)
    {
        active[__instance] = value;
        return false;
    }

    private static bool ComponentOf(Component __instance, Type type, ref Component __result)
    {
        __result =
            companions.TryGetValue(__instance, out Component found) && type.IsInstanceOfType(found) ? found : null!;
        return false;
    }

    private static bool ParentOf(Component __instance, ref Component __result)
    {
        __result = parents[__instance];
        return false;
    }

    private static bool TryComponent(Component __instance, object[] __args, ref bool __result)
    {
        __result = companions.TryGetValue(__instance, out Component found);
        __args[0] = found;
        return false;
    }

    private static bool Children(GameObject __instance, Type type, IList? resultList, ref Array __result)
    {
        Component[] found = children[__instance].Where(type.IsInstanceOfType).ToArray();

        if (resultList != null)
        {
            resultList.Clear();

            foreach (Component child in found)
                resultList.Add(child);
        }

        __result = Array.CreateInstance(type, found.Length);

        for (int i = 0; i < found.Length; i++)
            __result.SetValue(found[i], i);

        return false;
    }

    private static bool TransformOf(Component __instance, ref Transform __result)
    {
        __result = transforms[__instance];
        return false;
    }

    private static bool RootTransform(GameObject __instance, ref Transform __result)
    {
        __result = (Transform)children[__instance].First(c => c is Transform);
        return false;
    }

    private static bool Scale(ref Vector3 __result)
    {
        __result = Vector3.one;
        return false;
    }

    private static bool Point(Vector3 position, ref Vector3 __result)
    {
        __result = position;
        return false;
    }

    private static bool GetLods(LODGroup __instance, ref LOD[] __result)
    {
        __result = (LOD[])lods[__instance].Clone();
        return false;
    }

    private static bool SetLods(LODGroup __instance, LOD[] lods)
    {
        FarLandsRenderingTests.lods[__instance] = (LOD[])lods.Clone();
        return false;
    }

    private static bool Size(ref float __result)
    {
        __result = 10f;
        return false;
    }

    private static bool ReferencePoint(ref Vector3 __result)
    {
        __result = Vector3.zero;
        return false;
    }

    private static bool Property(string name, ref int __result)
    {
        if (!properties.TryGetValue(name, out int value))
            properties.Add(name, value = properties.Count + 1);

        __result = value;
        return false;
    }

    private static bool Queue(Material __instance, ref int __result)
    {
        __result = queues[__instance];
        return false;
    }

    private static bool SetQueue(Material __instance, int value)
    {
        queues[__instance] = value;
        return false;
    }

    private static bool Create(Material self, Shader shader)
    {
        AssignPointer(self);
        shaders[self] = shader;
        floats[self] = [];
        keywords[self] = [];
        queues[self] = 2000;
        return false;
    }

    private static bool Has(Material __instance, int nameID, ref bool __result)
    {
        __result = floats[__instance].ContainsKey(nameID);
        return false;
    }

    private static bool NoInteger(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool Float(Material __instance, int nameID, ref float __result)
    {
        __result = floats[__instance][nameID];
        return false;
    }

    private static bool SetFloat(Material __instance, int nameID, float value)
    {
        floats[__instance][nameID] = value;
        return false;
    }

    private static bool Keyword(Material __instance, string keyword, ref bool __result)
    {
        __result = keywords[__instance].Contains(keyword);
        return false;
    }

    private static bool EnableKeyword(Material __instance, string keyword)
    {
        keywords[__instance].Add(keyword);
        return false;
    }

    private static IEnumerable<CodeInstruction> ChangeHide(IEnumerable<CodeInstruction> instructions)
    {
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.Calls(AccessTools.PropertySetter(typeof(Renderer), "forceRenderingOff")))
                yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Nop);

            yield return instruction;
        }
    }

    private static bool Compatible(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool Ignore() => false;

    private sealed class FarLandsLab : IDisposable
    {
        internal readonly Assembly far;
        internal readonly Assembly vpo;
        internal readonly Type hiderType;
        internal readonly Type batchedType;
        internal readonly Type instanceType;
        internal readonly Type patchType;
        internal readonly Type replacer;
        internal readonly Dictionary<Material, Material> replacements;
        internal readonly Dictionary<Material, Material> savedReplacements;
        internal readonly object? savedEnabled;
        internal readonly Harmony fixture;
        internal readonly MeshRenderer renderer;
        internal readonly Behaviour instance;
        internal readonly Component batch;
        internal readonly object hider;
        internal readonly object zone;
        internal readonly MethodInfo hide;
        internal readonly MethodInfo restore;
        internal readonly MethodInfo resume;
        internal readonly MethodInfo unity;

        internal FarLandsLab(Assembly far, Assembly vpo)
        {
            this.far = far;
            this.vpo = vpo;

            var indirect = Assembly.LoadFrom(
                Path.Combine(Path.GetDirectoryName(vpo.Location)!, "IndirectRendering.dll")
            );

            hiderType = far.GetType("FarLands.PieceHider", true)!;
            Type zoneType = hiderType.GetNestedType("Zone", BindingFlags.NonPublic)!;
            batchedType = vpo.GetType(
                "ValheimPerformanceOptimizations.Patches.IndirectRendering.VPOBatchedPrefab",
                true
            )!;
            instanceType = indirect.GetType("IndirectRendering.IndirectInstance", true)!;
            patchType = vpo.GetType(
                "ValheimPerformanceOptimizations.Patches.IndirectRendering.IndirectRendererPatches",
                true
            )!;
            replacer = vpo.GetType(
                "ValheimPerformanceOptimizations.Patches.IndirectRendering.PieceMaterialReplacer",
                true
            )!;
            replacements =
                (Dictionary<Material, Material>)AccessTools.Field(replacer, "ReplacementByMaterial").GetValue(null);
            savedReplacements = new Dictionary<Material, Material>(replacements);
            savedEnabled = AccessTools.Field(patchType, "<Enabled>k__BackingField").GetValue(null);
            fixture = new Harmony("CrossModCompat.Tests.FarLandsRendering");
            Prefix(AccessTools.PropertyGetter(typeof(Object), "name"), nameof(NameOf));
            Prefix(AccessTools.PropertySetter(typeof(Object), "name"), nameof(SetName));
            Prefix(AccessTools.PropertyGetter(typeof(Material), "shader"), nameof(ShaderOf));
            Prefix(AccessTools.PropertyGetter(typeof(Renderer), "forceRenderingOff"), nameof(Hidden));
            Prefix(AccessTools.PropertySetter(typeof(Renderer), "forceRenderingOff"), nameof(SetHidden));
            Prefix(AccessTools.PropertyGetter(typeof(Renderer), "enabled"), nameof(Native));
            Prefix(AccessTools.PropertySetter(typeof(Renderer), "enabled"), nameof(SetNative));
            Prefix(AccessTools.PropertyGetter(typeof(Renderer), "sharedMaterials"), nameof(Materials));
            Prefix(AccessTools.PropertyGetter(typeof(Behaviour), "enabled"), nameof(Active));
            Prefix(AccessTools.PropertySetter(typeof(Behaviour), "enabled"), nameof(SetActive));
            Prefix(AccessTools.Method(typeof(Component), "GetComponent", [typeof(Type)]), nameof(ComponentOf));
            Prefix(AccessTools.Method(typeof(Component), "GetComponentInParent", [typeof(Type)]), nameof(ParentOf));
            Prefix(
                AccessTools
                    .GetDeclaredMethods(typeof(Component))
                    .Single(m => m.Name == "TryGetComponent" && m.IsGenericMethod)
                    .MakeGenericMethod(instanceType),
                nameof(TryComponent)
            );
            Prefix(AccessTools.Method(typeof(GameObject), "GetComponentsInternal"), nameof(Children));
            Prefix(AccessTools.PropertyGetter(typeof(Component), "transform"), nameof(TransformOf));
            Prefix(AccessTools.PropertyGetter(typeof(GameObject), "transform"), nameof(RootTransform));
            Prefix(AccessTools.PropertyGetter(typeof(Transform), "lossyScale"), nameof(Scale));
            Prefix(AccessTools.Method(typeof(Transform), "TransformPoint", [typeof(Vector3)]), nameof(Point));
            Prefix(AccessTools.Method(typeof(Transform), "InverseTransformPoint", [typeof(Vector3)]), nameof(Point));
            Prefix(AccessTools.Method(typeof(LODGroup), "GetLODs"), nameof(GetLods));
            Prefix(AccessTools.Method(typeof(LODGroup), "SetLODs"), nameof(SetLods));
            Prefix(AccessTools.PropertyGetter(typeof(LODGroup), "size"), nameof(Size));
            Prefix(AccessTools.PropertyGetter(typeof(LODGroup), "enabled"), nameof(Compatible));
            Prefix(AccessTools.PropertyGetter(typeof(LODGroup), "localReferencePoint"), nameof(ReferencePoint));
            Prefix(AccessTools.Method(typeof(Shader), "PropertyToID"), nameof(Property));
            Prefix(AccessTools.PropertyGetter(typeof(Material), "renderQueue"), nameof(Queue));
            Prefix(AccessTools.PropertySetter(typeof(Material), "renderQueue"), nameof(SetQueue));
            Prefix(AccessTools.PropertySetter(typeof(Object), "hideFlags"), nameof(Ignore));
            Prefix(AccessTools.Method(typeof(Material), "CreateWithShader"), nameof(Create));
            Prefix(AccessTools.Method(typeof(Material), "HasProperty", [typeof(int)]), nameof(Has));
            Prefix(AccessTools.Method(typeof(Material), "HasFloat", [typeof(int)]), nameof(Has));
            Prefix(AccessTools.Method(typeof(Material), "HasInteger", [typeof(int)]), nameof(NoInteger));
            Prefix(AccessTools.Method(typeof(Material), "GetFloat", [typeof(int)]), nameof(Float));
            Prefix(AccessTools.Method(typeof(Material), "SetFloat", [typeof(int), typeof(float)]), nameof(SetFloat));
            Prefix(AccessTools.Method(typeof(Material), "SetColor", [typeof(int), typeof(Color)]), nameof(Ignore));
            Prefix(AccessTools.Method(typeof(Material), "SetTexture", [typeof(int), typeof(Texture)]), nameof(Ignore));
            Prefix(
                AccessTools.Method(typeof(Material), "SetTextureScale", [typeof(int), typeof(Vector2)]),
                nameof(Ignore)
            );
            Prefix(
                AccessTools.Method(typeof(Material), "SetTextureOffset", [typeof(int), typeof(Vector2)]),
                nameof(Ignore)
            );
            Prefix(AccessTools.Method(typeof(Material), "IsKeywordEnabled", [typeof(string)]), nameof(Keyword));
            Prefix(AccessTools.Method(typeof(Material), "EnableKeyword", [typeof(string)]), nameof(EnableKeyword));
            FarLandsRenderingPatch.Prepare(far, vpo);
            FarLandsRenderingPatch.Verify();

            var config = new ConfigFile(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/farlands-rendering.cfg"),
                false
            )
            {
                SaveOnConfigSet = false,
            };

            AccessTools
                .Field(patchType, "<Enabled>k__BackingField")
                .SetValue(null, config.Bind("fixture", "enabled", true));
            renderer = Fake<MeshRenderer>();
            instance = (Behaviour)Fake(instanceType);
            batch = (Component)Fake(batchedType);
            var instances = Array.CreateInstance(instanceType, 1);
            instances.SetValue(instance, 0);
            AccessTools.Field(batchedType, "instances").SetValue(batch, instances);
            AccessTools.Field(batchedType, "toggledRenderers").SetValue(batch, new[] { renderer });
            companions[renderer] = instance;
            companions[instance] = renderer;
            parents[renderer] = batch;
            parents[instance] = batch;
            hidden[renderer] = false;
            native[renderer] = true;
            active[instance] = false;
            active[(Behaviour)batch] = true;
            hider = FormatterServices.GetUninitializedObject(hiderType);
            AccessTools.Field(hiderType, "_clock").SetValue(hider, new System.Diagnostics.Stopwatch());
            AccessTools.Field(hiderType, "_budget").SetValue(hider, double.PositiveInfinity);
            zone = Activator.CreateInstance(zoneType, true)!;
            hide = AccessTools.DeclaredMethod(hiderType, "SwitchOff");
            restore = AccessTools.DeclaredMethod(hiderType, "RestoreSome");
            resume = AccessTools.DeclaredMethod(batchedType, "ResumeIndirectRendering");
            unity = AccessTools.DeclaredMethod(batchedType, "FallbackToUnityRendering");
        }

        internal void Prefix(MethodBase target, string method) =>
            fixture.Patch(
                target,
                prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(FarLandsRenderingTests), method))
            );

        internal void HidesPiecesRegisteredByVpoAfterFarLands()
        {
            companions.Remove(renderer);
            hide.Invoke(hider, [renderer, zone]);
            companions[renderer] = instance;
            resume.Invoke(batch, null);
            Assert.That(hidden[renderer] && !active[instance], "VPO drew a piece FarLands already hid");
            restore.Invoke(hider, [zone]);
            Assert.That(!hidden[renderer] && active[instance], "the late registration stayed hidden");
        }

        internal void ForgetsUnloadedRenderersWhenFarLandsSkipsTheSetter()
        {
            hide.Invoke(hider, [renderer, zone]);
            AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(renderer, IntPtr.Zero);
            restore.Invoke(hider, [zone]);
            Assert.That(hidden[renderer], Is.True, "FarLands touched the unloaded renderer");
            resume.Invoke(batch, null);
            Assert.That(active[instance], Is.True, "the old hide still affected the batch");
        }

        internal void HandoffSuspendsVpoAndRestoresInNativeRange()
        {
            resume.Invoke(batch, null);
            Assert.That(active[instance] && !native[renderer], "VPO did not select its indirect path");
            hide.Invoke(hider, [renderer, zone]);
            bool suspended = !active[instance] && hidden[renderer];
            restore.Invoke(hider, [zone]);
            Assert.That(
                suspended && active[instance] && !hidden[renderer],
                "native hide did not suspend the independent indirect instance"
            );
        }

        internal void RestoreRespectsVpoDisableAndLaterReenable()
        {
            resume.Invoke(batch, null);
            hide.Invoke(hider, [renderer, zone]);
            unity.Invoke(batch, null);
            restore.Invoke(hider, [zone]);
            Assert.That(
                !active[instance] && native[renderer] && !hidden[renderer],
                "restore enabled indirect drawing after VPO disabled it"
            );
            hide.Invoke(hider, [renderer, zone]);
            resume.Invoke(batch, null);
            bool suspended = !active[instance];
            restore.Invoke(hider, [zone]);
            Assert.That(suspended && active[instance], "VPO re-enable escaped the current FarLands hide");
        }

        internal void RetainsHiddenPieceAcrossVpoComponentToggle()
        {
            resume.Invoke(batch, null);
            hide.Invoke(hider, [renderer, zone]);
            active[(Behaviour)batch] = false;
            AccessTools.DeclaredMethod(batchedType, "OnDisable").Invoke(batch, null);
            Assert.That(hidden[renderer] && !active[instance], "disabling the batch exposed the hidden piece");
            active[(Behaviour)batch] = true;
            AccessTools.DeclaredMethod(batchedType, "OnEnable").Invoke(batch, null);
            Assert.That(hidden[renderer] && !active[instance], "re-enabling the batch escaped the FarLands hide");
            restore.Invoke(hider, [zone]);
            Assert.That(!hidden[renderer] && active[instance], "restoring the piece did not resume indirect drawing");
        }

        internal void LodKeepAndRestoreUpdateVpoDistances()
        {
            GameObject root = Fake<GameObject>();
            Transform transform = Fake<Transform>();
            LODGroup group = Fake<LODGroup>();
            children[root] = [transform, group, instance];
            transforms[group] = transform;
            lods[group] = [new LOD(0.05f, [renderer])];
            AccessTools.Field(instanceType, "lodRoot").SetValue(instance, transform);
            Type ranges = vpo.GetType("ValheimPerformanceOptimizations.Patches.IndirectRendering.LodRanges", true)!;
            AccessTools.DeclaredMethod(ranges, "Assign").Invoke(null, [root]);
            Assert.That(
                Math.Abs((float)AccessTools.Field(instanceType, "lodEndDistance").GetValue(instance) - 200f) < 0.001f,
                "VPO did not capture the original terminal cutoff"
            );
            Type keeper = far.GetType("FarLands.GameLods", true)!;
            object owner = Activator.CreateInstance(keeper, [null])!;
            AccessTools.Method(keeper, "Keep", [typeof(int), typeof(GameObject)]).Invoke(owner, [LodPrefab, root]);

            bool extends = float.IsPositiveInfinity(
                (float)AccessTools.Field(instanceType, "lodEndDistance").GetValue(instance)
            );

            AccessTools.PropertySetter(keeper, "On").Invoke(owner, [false]);
            Assert.That(
                extends
                    && Math.Abs((float)AccessTools.Field(instanceType, "lodEndDistance").GetValue(instance) - 200f)
                        < 0.001f,
                "native terminal LOD edits left the indirect distance stale"
            );
        }

        internal void RestoresSuspendedInstancesAfterRewriteLosesAnchor()
        {
            resume.Invoke(batch, null);
            hide.Invoke(hider, [renderer, zone]);
            Assert.That(!active[instance], "fixture did not reach a suspended indirect instance");
            var errors = new List<string>();
            using var _ = LogScope.Capture(error: errors.Add);

            try
            {
                fixture.Patch(
                    hide,
                    transpiler: new HarmonyMethod(
                        AccessTools.DeclaredMethod(typeof(FarLandsRenderingTests), nameof(ChangeHide))
                    )
                    {
                        priority = Priority.First,
                    }
                );

                Assert.That(
                    !active[instance] && errors.Exists(message => message.Contains("NO LONGER APPLIED")),
                    "the rewrite ran Unity cleanup or did not report its loss"
                );
                FarLandsRenderingPatch.Tick();
                Assert.That(
                    active[instance] && hidden[renderer],
                    "a lost rewrite stranded an indirect instance or went unreported"
                );
                restore.Invoke(hider, [zone]);
                Assert.That(
                    !hidden[renderer] && active[instance],
                    "FarLands restore stayed disabled after the integration stopped"
                );
            }
            finally
            {
                fixture.Unpatch(hide, HarmonyPatchType.Transpiler, fixture.Id);
            }
        }

        internal void RollsBackGroupWhenVerificationLosesHook()
        {
            FarLandsRenderingPatch.Group.Reset();
            FarLandsRenderingPatch.Prepare(far, vpo);
            new Harmony(Owner).Unpatch(
                AccessTools.DeclaredMethod(hiderType, "RestoreAll"),
                HarmonyPatchType.Postfix,
                Owner
            );
            FarLandsRenderingPatch.Verify();
            Assert.That(!Harmony.HasAnyPatches(Owner), "verification retained a partial rendering group");
        }

        internal void RejectsChangedIlWithoutPartialRewrite()
        {
            MethodInfo setter = AccessTools.PropertySetter(typeof(Renderer), "forceRenderingOff");

            var code = new List<CodeInstruction>
            {
                new CodeInstruction(System.Reflection.Emit.OpCodes.Ldc_I4_1),
                new CodeInstruction(System.Reflection.Emit.OpCodes.Callvirt, setter),
                new CodeInstruction(System.Reflection.Emit.OpCodes.Ldc_I4_1),
                new CodeInstruction(System.Reflection.Emit.OpCodes.Callvirt, setter),
            };

            CodeInstruction[] unchanged = FarLandsRenderingPatch.RewriteHide(code, hide).ToArray();
            Assert.That(
                unchanged.Length == code.Count
                    && !unchanged.Where((instruction, i) => !ReferenceEquals(instruction, code[i])).Any(),
                "duplicate anchors changed the original input"
            );
        }

        public void Dispose()
        {
            FarLandsRenderingPatch.Group.Reset();
            fixture.UnpatchSelf();
            replacements.Clear();

            foreach (KeyValuePair<Material, Material> item in savedReplacements)
                replacements.Add(item.Key, item.Value);

            AccessTools.Field(patchType, "<Enabled>k__BackingField").SetValue(null, savedEnabled);
            names.Clear();
            shaders.Clear();
            hidden.Clear();
            native.Clear();
            materials.Clear();
            active.Clear();
            companions.Clear();
            parents.Clear();
            children.Clear();
            lods.Clear();
            transforms.Clear();
            floats.Clear();
            keywords.Clear();
            queues.Clear();

            foreach (IntPtr pointer in pointers)
                Marshal.FreeHGlobal(pointer);

            pointers.Clear();
        }
    }

    private sealed class ShaderFixture : IDisposable
    {
        internal readonly FarLandsLab lab;
        internal readonly Shader vpoRock;
        internal readonly Shader vpoPlant;
        internal readonly Material rock;
        internal readonly Material rockCopy;
        internal readonly Material plant;
        internal readonly Material plantCopy;
        internal readonly Type bundle;
        internal readonly object? savedRock;
        internal readonly object? savedPlant;

        internal ShaderFixture(FarLandsLab lab)
        {
            this.lab = lab;
            Shader vanillaRock = MakeShader("Custom/StaticRock");
            vpoRock = MakeShader("VPO/StaticRock");
            Shader vanillaPlant = MakeShader("Custom/Vegetation");
            vpoPlant = MakeShader("VPO/Vegetation");
            rock = Material(vanillaRock);
            rockCopy = Material(vpoRock);
            plant = Material(vanillaPlant);
            plantCopy = Material(vpoPlant);
            lab.replacements.Add(rock, rockCopy);
            lab.replacements.Add(plant, plantCopy);
            lab.Prefix(AccessTools.DeclaredMethod(lab.replacer, "IsCompatible"), nameof(Compatible));
            bundle = lab.vpo.GetType(
                "ValheimPerformanceOptimizations.Patches.IndirectRendering.PieceShaderBundle",
                true
            )!;
            savedRock = AccessTools.Field(bundle, "<StaticRockShader>k__BackingField").GetValue(null);
            savedPlant = AccessTools.Field(bundle, "<VegetationShader>k__BackingField").GetValue(null);
        }

        internal void Activate()
        {
            AccessTools.Field(bundle, "<StaticRockShader>k__BackingField").SetValue(null, vpoRock);
            AccessTools.Field(bundle, "<VegetationShader>k__BackingField").SetValue(null, vpoPlant);

            foreach (Material source in new[] { rock, plant })
                AccessTools.DeclaredMethod(lab.replacer, "TryCreate").Invoke(null, [source, null]);
        }

        public void Dispose()
        {
            AccessTools.Field(bundle, "<StaticRockShader>k__BackingField").SetValue(null, savedRock);
            AccessTools.Field(bundle, "<VegetationShader>k__BackingField").SetValue(null, savedPlant);
        }

        internal void RetainsShaderSelectionAfterVpoMaterialReplacement()
        {
            Assembly far = lab.far;

            Type rocks = far.GetType("FarLands.RockTypes+<>c", true)!;
            Type trees = far.GetType("FarLands.TreeTypes+<>c", true)!;
            Type understorey = far.GetType("FarLands.TreeTypes+<>c__DisplayClass18_0", true)!;
            object shrub = Activator.CreateInstance(understorey)!;

            bool Match(Type type, string method, Material material) =>
                (bool)
                    AccessTools
                        .DeclaredMethod(type, method)
                        .Invoke(AccessTools.Field(type, "<>9").GetValue(null), [material]);

            bool Rejected(Material material) =>
                (bool)AccessTools.DeclaredMethod(understorey, "<IsUnderstorey>b__3").Invoke(shrub, [material]);

            Assert.That(Match(rocks, "<IsBigRock>b__31_0", rockCopy), "a VPO copy stopped being a rock");
            Assert.That(!Match(rocks, "<IsBigRock>b__31_0", plantCopy), "vegetation was accepted as rock");
            Assert.That(Match(rocks, "<IsLeviathan>b__35_1", rockCopy), "a leviathan lost its rock shader");
            Assert.That(
                (bool)
                    AccessTools
                        .DeclaredMethod(far.GetType("FarLands.ModelLayer", true), "HasCopy")
                        .Invoke(null, [rockCopy]),
                "FarLands discarded a leviathan renderer"
            );
            Assert.That(Match(trees, "<IsBigPlant>b__15_2", rockCopy), "a VPO rock became a big plant");
            Assert.That(!Rejected(plantCopy), "a VPO copy stopped being understorey");
            Assert.That(Rejected(rockCopy), "rock was accepted as understorey");
            AccessTools.Field(understorey, "stump").SetValue(shrub, true);
            Assert.That(!Rejected(rockCopy), "a stump lost its rock shader");
        }

        internal void MaterialReadsAndCopiesRetainShaderSemantics()
        {
            MethodInfo unity = lab.unity;
            Component batch = lab.batch;
            MeshRenderer renderer = lab.renderer;
            Behaviour instance = lab.instance;
            Assembly far = lab.far;
            Type replacer = lab.replacer;
            Dictionary<Material, Material> replacements = lab.replacements;
            unity.Invoke(batch, null);
            Shader pieceShader = MakeShader("Custom/Piece");
            Shader indirectPiece = MakeShader("VPO/Piece");
            Material piece = Material(pieceShader);
            Material copy = Material(indirectPiece);
            floats[piece][Shader.PropertyToID("_Cutoff")] = 0.4f;
            floats[piece][Shader.PropertyToID("_Glossiness")] = 0.2f;
            floats[piece][Shader.PropertyToID("_AddSnow")] = 1f;
            replacements.Add(piece, copy);
            AccessTools.DeclaredMethod(replacer, "TryCreate").Invoke(null, [piece, null]);
            materials[renderer] = [copy, plantCopy];
            Type looks = far.GetType("FarLands.GameLooks", true)!;

            var read = (Material[])
                AccessTools.DeclaredMethod(looks, "Materials").Invoke(null, [Fake<GameObject>(), renderer, false]);

            Assert.That(
                ReferenceEquals(read[0], piece)
                    && ReferenceEquals(read[1], plant)
                    && ReferenceEquals(materials[renderer][0], copy),
                "FarLands read replacement shaders or changed the live renderer's materials"
            );
            Type converter = far.GetType("FarLands.FarPieceMaterials", true)!;
            object farMaterials = Activator.CreateInstance(converter, true)!;
            Shader farShader = MakeShader("FarLands/FarPiece");
            AccessTools.Field(converter, "_loaded").SetValue(farMaterials, true);
            AccessTools.Field(converter, "_shader").SetValue(farMaterials, farShader);
            MethodInfo of = AccessTools.DeclaredMethod(converter, "Of");
            Material converted = ((ValueTuple<Material, int>)of.Invoke(farMaterials, [copy])).Item1;
            Assert.That(
                !ReferenceEquals(converted, copy)
                    && ReferenceEquals(shaders[converted], farShader)
                    && floats[converted][Shader.PropertyToID("_Cutoff")] == 0.4f
                    && floats[converted][Shader.PropertyToID("_GlossRgb")] == 1f
                    && keywords[converted].Contains("_FARLANDS_SNOW"),
                "far-piece conversion lost piece alpha, gloss or snow semantics"
            );
            Material unknown = Material(MakeShader("OtherMod/Unknown"));
            Assert.That(
                ReferenceEquals(((ValueTuple<Material, int>)of.Invoke(farMaterials, [unknown])).Item1, unknown),
                "an unknown shader was broadly accepted"
            );
            Assert.That(
                native[renderer] && !active[instance] && ReferenceEquals(shaders[copy], indirectPiece),
                "indirect-off changed the source renderer or shader"
            );
        }
    }
}
