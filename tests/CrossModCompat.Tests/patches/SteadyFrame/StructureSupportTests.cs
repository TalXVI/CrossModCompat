using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class StructureSupportTests
{
    private const string FixtureOwner = "CrossModCompat.Tests.SteadyFrameStructures";
    private const string FixtureVpoOwner = FixtureOwner + ".VPO";
    private static readonly Transform transform = Fake<Transform>();

    private static readonly AccessTools.FieldRef<ZNetScene, List<ZDO>> AlternatePending = AccessTools.FieldRefAccess<
        ZNetScene,
        List<ZDO>
    >("m_tempCurrentObjects2");

    private static readonly FreeCallback free = _ => { };
    private Assembly? steady;
    private Assembly? vpo;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        if (Program.IsServer)
            return;

        string steadyPath = Path.Combine(Program.Profile, "BepInEx/plugins/Ivvty-SteadyFrame/SteadyFrame.dll");

        string vpoPath = Path.Combine(
            Program.Profile,
            "BepInEx/plugins/ontrigger-ValheimPerformanceOptimizations/VPO/ValheimPerformanceOptimizations.dll"
        );

        if (!File.Exists(steadyPath) || !File.Exists(vpoPath))
            return;

        steady = Assembly.LoadFrom(steadyPath);
        vpo = Assembly.LoadFrom(vpoPath);
    }

    [Test]
    [ClientOnly]
    public void ReproducesQueueMismatchAndRestoresVpoHold()
    {
        using Scene scene = OpenScene();
        ZDO support = scene.Add();
        Assert.That(
            scene.Near.Count == 1 && scene.MayUpdate(31f) && scene.Sectors.Count == 0,
            "unpatched VPO mismatch did not reproduce"
        );
        scene.Native.Add(support);
        scene.Frame();
        Assert.That(
            !scene.MayUpdate(31f) && scene.Sectors.Count == 1,
            "same native-list entry did not activate the original hold"
        );
        scene.Native.Clear();
        scene.Install();
        scene.Frame();
        Assert.That(
            !scene.MayUpdate(31f) && scene.Sectors.Count == 1,
            "adapter did not preserve the hold after vanilla's 30-second grace"
        );
        Assert.That(!scene.MayUpdate(120f) && scene.MayUpdate(120.01f), "original 120-second boundary changed");
    }

    [Test]
    [ClientOnly]
    public void UsesMutableQueuesAndKeepsFrameCache()
    {
        using Scene scene = OpenScene();
        scene.Install();
        Assert.That(scene.MayUpdate(31f), "empty queue held the piece");
        ZDO support = scene.Add();
        Assert.That(scene.MayUpdate(31f), "VPO's same-frame cache unexpectedly refreshed");
        scene.Frame();
        Assert.That(!scene.MayUpdate(31f), "next collection ignored a newly queued support");
        support.Created = true;
        scene.Frame();
        Assert.That(scene.MayUpdate(31f), "created entry extended the hold");
        support.Created = false;
        scene.Frame();
        Assert.That(!scene.MayUpdate(31f), "mutable Created state was cached beyond a frame");
        scene.Remove();
        scene.Frame();
        Assert.That(scene.MayUpdate(31f), "queue drain did not release the hold");
    }

    [Test]
    [ClientOnly]
    public void KeepsPrefabAndAdjacentSectorFiltering()
    {
        using Scene scene = OpenScene();
        scene.Install();
        scene.Add(new Vector3(64f, 0f, -64f));
        Assert.That(!scene.MayUpdate(31f), "adjacent sector was ignored");
        scene.Remove();
        scene.Add(new Vector3(128f, 0f, 0f));
        scene.Frame();
        Assert.That(scene.MayUpdate(31f), "distant sector held this piece");
        scene.Remove();
        scene.Add(prefab: 999);
        scene.Frame();
        Assert.That(scene.MayUpdate(31f), "missing prefab extended the hold");
    }

    [Test]
    [ClientOnly]
    public void RepeatedPreparationKeepsOneAdapter()
    {
        using Scene scene = OpenScene();
        scene.Add();
        scene.Install();
        scene.Install();
        scene.Frame();
        Assert.That(!scene.MayUpdate(31f), "repeated preparation lost the adapter");
        Assert.That(
            Harmony.GetPatchInfo(scene.Collect)!.Transpilers.Count(p => p.owner == StructureSupportPatch.Group.Owner)
                == 1,
            "duplicate adapter"
        );
    }

    [Test]
    [ClientOnly]
    public void InactiveVpoRollsBackWithoutAnError()
    {
        using Scene scene = OpenScene();
        StructureSupportPatch.Prepare(steady, vpo);
        StructureSupportPatch.Verify();
        Assert.That(!Harmony.HasAnyPatches(StructureSupportPatch.Group.Owner), "inactive VPO retained an adapter");
        Assert.That(
            scene.Errors.Count == 0,
            "inactive VPO was reported as an error: " + string.Join("\n", scene.Errors)
        );
    }

    [Test]
    [ClientOnly]
    public void RejectsUnsupportedVpoBytes()
    {
        using Scene _ = OpenScene();

        foreach (bool badSteady in new[] { true, false })
        {
            Assert.Throws<NotSupportedException>(() =>
                StructureSupportPatch.Prepare(
                    badSteady ? typeof(StructureSupportTests).Assembly : steady,
                    badSteady ? vpo : typeof(StructureSupportTests).Assembly
                )
            );
            Assert.That(!Harmony.HasAnyPatches(StructureSupportPatch.Group.Owner), "unsupported build left hooks");
        }
    }

    [Test]
    [ClientOnly]
    public void RejectsChangedIlOnRepatch()
    {
        using Scene scene = OpenScene();
        scene.Add();
        scene.Install();

        new Harmony(FixtureOwner).Patch(
            scene.Collect,
            transpiler: new HarmonyMethod(typeof(StructureSupportTests), nameof(ChangeSource))
            {
                priority = Priority.First,
            }
        );

        scene.Frame();
        Assert.That(scene.MayUpdate(31f), "failed rewrite leaked its queue changes into native IL");
        Assert.That(
            scene.Errors.Exists(message => message.Contains("NO LONGER APPLIED")),
            "repatch rejection was silent"
        );
        StructureSupportPatch.Group.Reset();
        StructureSupportPatch.Prepare(steady, vpo);
        StructureSupportPatch.Verify();
        Assert.That(!Harmony.HasAnyPatches(StructureSupportPatch.Group.Owner), "changed IL passed group verification");
    }

    [Test]
    [ClientOnly]
    public void RejectsLabelInReplacedStack()
    {
        using Scene scene = OpenScene();
        scene.Add();

        new Harmony(FixtureOwner).Patch(
            scene.Collect,
            transpiler: new HarmonyMethod(typeof(StructureSupportTests), nameof(LabelSource))
            {
                priority = Priority.First,
            }
        );

        scene.Vpo();
        StructureSupportPatch.Prepare(steady, vpo);
        StructureSupportPatch.Verify();
        scene.Frame();
        Assert.That(
            !Harmony.HasAnyPatches(StructureSupportPatch.Group.Owner) && scene.MayUpdate(31f),
            "labelled stack sequence was rewritten"
        );
    }

    [Test]
    [ServerOnly]
    public void ServerKeepsAdapterInactive()
    {
        StructureSupportPatch.Prepare(typeof(StructureSupportTests).Assembly, typeof(StructureSupportTests).Assembly);
        StructureSupportPatch.Verify();
        Assert.That(
            !Harmony.HasAnyPatches(StructureSupportPatch.Group.Owner),
            "dedicated role installed the client adapter"
        );
    }

    private Scene OpenScene()
    {
        if (steady == null || vpo == null)
            Assert.Ignore("SteadyFrame.dll or ValheimPerformanceOptimizations.dll is not installed in PROFILE_PATH.");

        return new Scene(steady!, vpo!);
    }

    private sealed class Scene : IDisposable
    {
        private readonly Assembly steady;
        private readonly Assembly vpo;
        private readonly Type guard;
        private readonly Type management;
        private readonly Stack<Action> restore = new Stack<Action>();
        private readonly IntPtr pointer = Marshal.AllocHGlobal(8);
        private readonly ZNetScene scene = Fake<ZNetScene>();
        private readonly Func<WearNTear, float, bool> shouldUpdate;
        private readonly IDictionary indices;
        private uint id;
        internal readonly WearNTear Piece = Fake<WearNTear>();
        internal readonly List<ZDO> Native = [];
        internal readonly List<string> Errors = [];
        internal readonly IList Near;
        internal readonly HashSet<int> Sectors;
        internal readonly MethodInfo Collect;

        internal Scene(Assembly steady, Assembly vpo)
        {
            Assert.That(!Harmony.HasAnyPatches(Mods.Vpo), "VPO fixture requires an unpatched owner");
            this.steady = steady;
            this.vpo = vpo;
            guard = steady.GetType("SteadyFrame.Structures.StructureGuard", true)!;
            management = vpo.GetType(
                "ValheimPerformanceOptimizations.Patches.ObjectManagement.ZNetSceneObjectManagementPatch",
                true
            )!;
            NativeStubs.ProfilerMarkers();
            mono_add_internal_call(
                "UnityEngine.Bindings.BindingsAllocator::Free",
                Marshal.GetFunctionPointerForDelegate(free)
            );
            Near = (IList)AccessTools.Field(management, "QueuedNearObjects").GetValue(null);
            indices = (IDictionary)AccessTools.Field(management, "QueuedNearObjectIndices").GetValue(null);
            Assert.That(Near.Count == 0 && indices.Count == 0, "VPO fixture queue was not empty");
            Sectors = (HashSet<int>)AccessTools.Field(guard, "PendingSectors").GetValue(null);
            Collect = AccessTools.Method(guard, "Collect");
            Save(guard, "_collectedFrame", -1);
            Set(typeof(UnityEngine.Object), "m_CachedPtr", scene, pointer);
            Set(typeof(UnityEngine.Object), "m_CachedPtr", Piece, pointer);
            Set(typeof(UnityEngine.Object), "m_CachedPtr", transform, pointer);
            Save(typeof(ZNetScene), "s_instance", scene);
            Set(typeof(ZNetScene), "m_tempCurrentObjects2", scene, Native);
            GameObject prefab = Fake<GameObject>();
            Set(typeof(UnityEngine.Object), "m_CachedPtr", prefab, pointer);
            Set(typeof(ZNetScene), "m_namedPrefabs", scene, new Dictionary<int, GameObject> { [1234] = prefab });
            Type plugin = steady.GetType("SteadyFrame.SteadyFramePlugin", true)!;
            Type settings = steady.GetType("SteadyFrame.Core.SteadySettings", true)!;
            object config = FormatterServices.GetUninitializedObject(settings);

            var file = new ConfigFile(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox", "structures-never-written.cfg"),
                false
            )
            {
                SaveOnConfigSet = false,
            };

            Set(settings, "Enabled", config, file.Bind("fixture", "Enabled", true));
            Save(plugin, "Cfg", config);
            Action<string> previousError = CompatibilityInstaller.Error;
            restore.Push(() => CompatibilityInstaller.Error = previousError);
            CompatibilityInstaller.Error = Errors.Add;
            var fixture = new Harmony(FixtureOwner);
            fixture.Patch(
                AccessTools.PropertyGetter(typeof(Component), "transform"),
                prefix: new HarmonyMethod(typeof(StructureSupportTests), nameof(TransformOf))
            );
            fixture.Patch(
                AccessTools.PropertyGetter(typeof(Transform), "position"),
                prefix: new HarmonyMethod(typeof(StructureSupportTests), nameof(PositionOf))
            );
            new Harmony(FixtureVpoOwner).PatchAll(
                steady.GetType("SteadyFrame.Structures.Patch_WearNTear_ShouldUpdate_Guard", true)!
            );
            shouldUpdate =
                (Func<WearNTear, float, bool>)
                    Delegate.CreateDelegate(
                        typeof(Func<WearNTear, float, bool>),
                        AccessTools.Method(typeof(WearNTear), "ShouldUpdate")
                    );
        }

        internal bool MayUpdate(float time) => shouldUpdate(Piece, time);

        internal void Frame() => AccessTools.Field(guard, "_collectedFrame").SetValue(null, -1);

        internal ZDO Add(Vector3 position = default, int prefab = 1234)
        {
            var support = (ZDO)FormatterServices.GetUninitializedObject(typeof(ZDO));
            support.m_uid = new ZDOID(123L, ++id);
            Set(typeof(ZDO), "m_position", support, position);
            Set(typeof(ZDO), "m_prefab", support, prefab);
            Assert.That(
                (bool)AccessTools.Method(management, "AddQueuedObject").Invoke(null, [Near, indices, support]),
                "real VPO queue refused entry"
            );
            return support;
        }

        internal void Remove() => AccessTools.Method(management, "RemoveQueuedNearObjectAt").Invoke(null, [0]);

        internal void Vpo() =>
            new Harmony(Mods.Vpo).Patch(
                AccessTools.Method(typeof(ZNetScene), "CreateDestroyObjects"),
                prefix: new HarmonyMethod(AccessTools.Method(management, "ZNetScene_CreateDestroyObjects_Prefix"))
            );

        internal void Install()
        {
            if (!Harmony.HasAnyPatches(Mods.Vpo))
                Vpo();

            StructureSupportPatch.Prepare(steady, vpo);
            StructureSupportPatch.Verify();
            Assert.That(
                Harmony.HasAnyPatches(StructureSupportPatch.Group.Owner) && Errors.Count == 0,
                string.Join("\n", Errors)
            );
        }

        private void Save(Type type, string name, object? value)
        {
            FieldInfo field = AccessTools.Field(type, name);
            object? previous = field.GetValue(null);
            restore.Push(() => field.SetValue(null, previous));
            field.SetValue(null, value);
        }

        public void Dispose()
        {
            StructureSupportPatch.Group.Reset();

            foreach (string owner in new[] { FixtureOwner, FixtureVpoOwner, Mods.Vpo })
            {
                new Harmony(owner).UnpatchSelf();
            }

            Near.Clear();
            indices.Clear();
            Sectors.Clear();

            while (restore.Count != 0)
                restore.Pop()();

            Marshal.FreeHGlobal(pointer);
        }
    }

    private static IEnumerable<CodeInstruction> ChangeSource(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.Select(i => new CodeInstruction(i)).ToList();
        code.Single(i =>
            i.opcode == OpCodes.Ldsfld && i.operand is FieldInfo field && field.Name == "Pending"
        ).operand = AccessTools.Field(typeof(StructureSupportTests), nameof(AlternatePending));
        return code;
    }

    private static IEnumerable<CodeInstruction> LabelSource(
        IEnumerable<CodeInstruction> instructions,
        ILGenerator generator
    )
    {
        var code = instructions.Select(i => new CodeInstruction(i)).ToList();
        code.Single(i => i.opcode == OpCodes.Ldind_Ref).labels.Add(generator.DefineLabel());
        return code;
    }

    private static bool TransformOf(ref Transform __result)
    {
        __result = transform;
        return false;
    }

    private static bool PositionOf(ref Vector3 __result)
    {
        __result = Vector3.zero;
        return false;
    }

    private static T Fake<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));

    private static void Set(Type type, string field, object instance, object value) =>
        AccessTools.Field(type, field).SetValue(instance, value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeCallback(IntPtr memory);

    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_add_internal_call(string name, IntPtr method);
}
