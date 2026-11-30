using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using Object = UnityEngine.Object;

[TestFixture]
public sealed class AmmoCountTests
{
    private const string Ours = "CrossModCompat.MyLittleUI.AmmoCount";
    private const string Fixture = "CrossModCompat.Tests.MyLittleUiAmmo";
    private static readonly List<(object Label, string Text)> writes = [];
    private static readonly List<IntPtr> pointers = [];
    private static Assembly mlui = null!;
    private static Type cell = null!;
    private static Type tmp = null!;
    private static MethodInfo target = null!;
    private static MethodInfo setText = null!;

    private FieldInfo? runtimeInitialized;
    private bool previousRuntimeInitialized;

    [OneTimeSetUp]
    public void SetUpFixture()
    {
        mlui = Assembly.LoadFrom(
            Path.Combine(Program.Profile, "BepInEx", "plugins", "shudnal-MyLittleUI", "MyLittleUI.dll")
        );

        if (Program.IsServer)
            return;

        cell = mlui.GetType("MyLittleUI.AmmoCountIcon+ElementExtraData", true)!;
        target = AccessTools.Method(cell, "UpdateState");
        tmp = AccessTools.Field(cell, "m_ammo").FieldType;
        setText = AccessTools.Method(tmp, "SetText", [typeof(string)]);
        Natives();

        // Touching UpdateState runs MyLittleUI's static ctor (creates a ConfigSync) and CCS Awake never ran offline
        Type ccs =
            AppDomain
                .CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("ConditionalConfigSync.ConditionalConfigSync"))
                .FirstOrDefault(t => t != null)
            ?? Assembly
                .LoadFrom(
                    Path.Combine(
                        Program.Profile,
                        "BepInEx",
                        "plugins",
                        "shudnal-ConditionalConfigSync",
                        "ConditionalConfigSync.dll"
                    )
                )
                .GetType("ConditionalConfigSync.ConditionalConfigSync", true)!;

        runtimeInitialized = AccessTools.Field(ccs, "runtimeInitialized");
        previousRuntimeInitialized = (bool)runtimeInitialized.GetValue(null);
        runtimeInitialized.SetValue(null, true);
    }

    [OneTimeTearDown]
    public void TearDownFixture()
    {
        runtimeInitialized?.SetValue(null, previousRuntimeInitialized);
        Cleanup();
    }

    [SetUp]
    public void SetUp() => Cleanup();

    [TearDown]
    public void TearDown() => Cleanup();

    [Test, ServerOnly]
    public void DedicatedRoleRemainsInactive()
    {
        var infos = new List<string>();
        var errors = new List<string>();
        using var _ = LogScope.Capture(info: infos.Add, error: errors.Add);
        Prepare(mlui);
        Verify();
        Assert.That(
            infos.Exists(m => m.Contains("client-only; inactive on dedicated server")),
            "server reports inactive"
        );
        Assert.That(errors.Count == 0, string.Join(Environment.NewLine, errors));
        Assert.That(
            !Harmony.GetAllPatchedMethods().Any(m => Harmony.GetPatchInfo(m)!.Owners.Contains(Ours)),
            "server has no group hooks"
        );
    }

    // Rewrite reads what Prepare resolved, same as in game
    private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> code)
    {
        Prepare();
        return AmmoCountPatch.Rewrite(code, target);
    }

    [Test, ClientOnly]
    public void RewritesOnlyAmmoLabelCall()
    {
        List<CodeInstruction> original = PatchProcessor.GetOriginalInstructions(target);
        var result = Rewrite(original).ToList();
        MethodInfo setCount = AccessTools.Method(typeof(AmmoCountPatch), "SetCount");
        int index = original.FindIndex(i => i.Calls(setText));
        Assert.That(index >= 0 && result.Count == original.Count - 1, "one call removed");
        Assert.That(
            ILMatch.Sequence(result, index - 2, ILMatch.Is(OpCodes.Ldloc_S), ILMatch.Calls(setCount)),
            "the count is passed by value to the CMC label writer"
        );
        // Aside from the removed SetText, only the count load + replacement call should change
        var trimmed = original.Where((_, i) => i != index).ToList();
        var changed = new List<int>();
        for (int i = 0; i < trimmed.Count; i++)
        {
            Assert.That(
                trimmed[i].labels.SequenceEqual(result[i].labels) && trimmed[i].blocks.SequenceEqual(result[i].blocks),
                "branch and exception targets retained"
            );

            if (trimmed[i].opcode != result[i].opcode || !Equals(trimmed[i].operand, result[i].operand))
                changed.Add(i);
        }

        Assert.That(changed.SequenceEqual([index - 2, index - 1]), "bait write and every other instruction preserved");
        Assert.That(
            changed.All(i => Equals(trimmed[i].operand, result[i].operand) || result[i].Calls(setCount)),
            "the count load keeps its local"
        );
    }

    [Test, ClientOnly]
    public void RejectsChangedIlWithoutAltering()
    {
        FieldInfo baitAmount = AccessTools.Field(cell, "baitAmount");
        for (int variant = 0; variant < 3; variant++)
        {
            List<CodeInstruction> source = PatchProcessor.GetOriginalInstructions(target);
            int index = source.FindIndex(i => i.Calls(setText));

            if (variant == 0)
                source.RemoveAt(index);
            else if (variant == 1)
                source.Insert(index, new CodeInstruction(source[index]));
            else
                source[index - 3] = new CodeInstruction(source[index - 3]) { operand = baitAmount };

            Assert.That(Same(source, Rewrite(source).ToList()), "variant " + variant + " retained its instructions");
        }
    }

    [Test, ClientOnly]
    public void WritesOnlyChangedCountsWithOriginalText()
    {
        object label = FormatterServices.GetUninitializedObject(tmp.Assembly.GetType("TMPro.TextMeshProUGUI", true)!);
        IntPtr pointer = Marshal.AllocHGlobal(sizeof(long));
        pointers.Add(pointer);
        Marshal.WriteInt32(pointer, 1);
        AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(label, pointer);
        FieldInfo textField = AccessTools.Field(tmp, "m_text");
        AccessTools.Field(tmp, "m_IsTextBackingStringDirty").SetValue(label, false);
        new Harmony(Fixture).Patch(setText, prefix: Hook(nameof(Recorded)));
        MethodInfo setCount = AccessTools.Method(typeof(AmmoCountPatch), "SetCount");
        foreach (
            (string? text, int count) in new (string?, int)[]
            {
                ("12", 12),
                ("12", 13),
                ("1", 11),
                ("11", 1),
                ("05", 5),
                ("5 ", 5),
                (" 5", 5),
                ("", 0),
                (null, 1),
                ("0", 0),
                ("-5", -5),
                (int.MaxValue.ToString(), int.MaxValue),
                ("2147483646", int.MaxValue),
            }
        )
        {
            writes.Clear();
            textField.SetValue(label, text);
            setCount.Invoke(null, [label, count]);
            bool expected = count < 0 || text != count.ToString();
            Assert.That(writes.Count == (expected ? 1 : 0), $"count {count} with text '{text}'");
            Assert.That(
                writes.All(write => write.Text == count.ToString() && ReferenceEquals(write.Label, label)),
                "exact original text for " + count
            );
        }

        for (int count = 0; count <= 10000; count++)
        {
            writes.Clear();
            textField.SetValue(label, count.ToString());
            setCount.Invoke(null, [label, count]);
            Assert.That(writes.Count == 0, "unchanged count skipped for " + count);
            writes.Clear();
            textField.SetValue(label, (count + 1).ToString());
            setCount.Invoke(null, [label, count]);
            Assert.That(
                writes.Count == 1 && writes[0].Text == count.ToString() && ReferenceEquals(writes[0].Label, label),
                "changed count written for " + count
            );
        }
    }

    [Test, ClientOnly]
    public void InstallsVerifiesOnceStaysIdempotent()
    {
        var infos = new List<string>();
        var errors = new List<string>();
        using var _ = LogScope.Capture(info: infos.Add, error: errors.Add);
        Prepare();
        Verify();
        Assert.That(errors.Count == 0, string.Join(Environment.NewLine, errors));
        Assert.That(infos.Exists(m => m.StartsWith("MyLittleUI.AmmoCount: APPLIED")), "applied line");
        Assert.That(Harmony.GetPatchInfo(target)?.Transpilers.Count(p => p.owner == Ours) == 1, "one owned transpiler");
        string[] before = Snapshot();
        Prepare();
        Verify();
        // Transpiler + Built manipulator
        Assert.That(
            before.Length == 2 && before.SequenceEqual(Snapshot()),
            "second install kept the same registrations"
        );
    }

    [Test, ClientOnly]
    public void FailedVerificationRemovesOwnGroup()
    {
        new Harmony(Fixture).Patch(target, prefix: Hook(nameof(OtherPrefix)));
        Patch foreign = Harmony.GetPatchInfo(target)!.Prefixes.Single(p => p.owner == Fixture);
        var errors = new List<string>();
        using var logs = LogScope.Capture(info: _ => { }, error: errors.Add);
        Prepare();
        _ = Rewrite([new CodeInstruction(OpCodes.Ret)]).ToArray();
        Verify();
        Assert.That(
            errors.Count == 1 && errors[0].StartsWith("MyLittleUI.AmmoCount: NOT APPLIED"),
            "rollback reported once"
        );
        Assert.That(
            !Harmony.GetAllPatchedMethods().Any(m => Harmony.GetPatchInfo(m)!.Owners.Contains(Ours)),
            "entire group removed"
        );
        Assert.That(Harmony.GetPatchInfo(target)!.Prefixes.Contains(foreign), "foreign prefix survives rollback");
    }

    private static void Prepare() => Prepare(mlui);

    private static void Prepare(Assembly? assembly) => AmmoCountPatch.Prepare(assembly);

    private static void Verify() => AmmoCountPatch.Verify();

    private static string[] Snapshot() =>
        Harmony
            .GetAllPatchedMethods()
            .SelectMany(m =>
                Guard
                    .All(Harmony.GetPatchInfo(m))
                    .Where(h => h.owner == Ours)
                    .Select(h => m.Name + ":" + h.PatchMethod.Name + ":" + h.index)
            )
            .OrderBy(s => s)
            .ToArray();

    private static bool Same(IList<CodeInstruction> a, IList<CodeInstruction> b) =>
        a.Count == b.Count
        && a.Zip(
                b,
                (x, y) =>
                    x.opcode == y.opcode
                    && Equals(x.operand, y.operand)
                    && x.labels.SequenceEqual(y.labels)
                    && x.blocks.SequenceEqual(y.blocks)
            )
            .All(v => v);

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(AmmoCountTests), name));

    private static bool Recorded(object __instance, string __0)
    {
        writes.Add((__instance, __0));
        return false;
    }

    private static void OtherPrefix() { }

    // TMP_Text static ctor creates ProfilerMarkers and MyLittleUI resolves a layer.
    // Stub both icalls so compiling UpdateState doesn't crash.
    private static readonly NativeStub markerStub = MarkerStub;
    private static readonly LayerStub layerStub = Layer;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr NativeStub(IntPtr name, ushort category, int flags, int metadata);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int LayerStub(IntPtr name);

    [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_add_internal_call(string name, IntPtr method);

    private static IntPtr MarkerStub(IntPtr name, ushort category, int flags, int metadata) => IntPtr.Zero;

    private static int Layer(IntPtr name) => 5;

    private static bool natives;

    private static void Natives()
    {
        if (natives)
            return;

        natives = true;
        mono_add_internal_call(
            "Unity.Profiling.LowLevel.Unsafe.ProfilerUnsafeUtility::CreateMarker_Injected",
            Marshal.GetFunctionPointerForDelegate(markerStub)
        );
        mono_add_internal_call(
            "UnityEngine.LayerMask::NameToLayer_Injected",
            Marshal.GetFunctionPointerForDelegate(layerStub)
        );
    }

    private static void Cleanup()
    {
        new Harmony(Fixture).UnpatchSelf();
        AmmoCountPatch.Group.Reset();

        foreach (IntPtr pointer in pointers)
            Marshal.FreeHGlobal(pointer);

        pointers.Clear();
        writes.Clear();
    }
}
