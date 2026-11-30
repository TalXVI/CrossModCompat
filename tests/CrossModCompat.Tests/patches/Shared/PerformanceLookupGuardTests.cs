using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using TMPro;
using UnityEngine;

[TestFixture]
[ClientOnly]
public sealed class PerformanceLookupGuardTests
{
    private const string Foreign = "CrossModCompat.Tests.LookupForeign";
    private const string Deferred = "CrossModCompat.Tests.LookupDeferred";
    private static bool defer;
    private Dictionary<string, Subject> subjects = [];

    private sealed class Subject
    {
        internal PatchGroup Group = null!;
        internal MethodInfo Target = null!;
        internal MethodInfo Anchor = null!;

        // Mutations that are still ok (in-place opcode flips don't care about labels/blocks)
        internal int[] Accepted = [];
        internal Action Prepare = null!;
        internal Action Verify = null!;
        internal Func<List<CodeInstruction>, ILGenerator, IEnumerable<CodeInstruction>> Rewrite = null!;

        // Another mod's transpiler breaking the pattern after startup
        internal string ChangeAnchor = null!;
    }

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        var rune = Assembly.LoadFrom(
            Directory
                .GetFiles(
                    Path.Combine(Program.Profile, "BepInEx/plugins"),
                    "RuneMagic.dll",
                    SearchOption.AllDirectories
                )
                .Single()
        );

        MethodInfo isUnlockable = AccessTools.Method(rune.GetType("ValheimMod.UnlockManager", true), "isUnlockable");
        MethodInfo relocalize = AccessTools.Method(typeof(Localization), "ReLocalizeVisible");

        subjects = new Dictionary<string, Subject>
        {
            ["VisibleLocalization"] = new Subject
            {
                Group = VisibleLocalizationPatch.Group,
                Target = relocalize,
                Anchor = AccessTools
                    .Method(typeof(GameObject), "GetComponentsInChildren", [typeof(bool)])
                    .MakeGenericMethod(typeof(TMP_Text)),
                Accepted = [2, 3],
                Prepare = VisibleLocalizationPatch.Prepare,
                Verify = VisibleLocalizationPatch.Verify,
                Rewrite = (code, _) => VisibleLocalizationPatch.Rewrite(code, relocalize),
                ChangeAnchor = nameof(InsertBeforeTextSearch),
            },
            ["RuneRequirement"] = new Subject
            {
                Group = RuneRequirementPatch.Group,
                Target = isUnlockable,
                Anchor = AccessTools.PropertyGetter(typeof(UnityEngine.Object), "name"),
                Prepare = () => RuneRequirementPatch.Prepare(rune),
                Verify = RuneRequirementPatch.Verify,
                Rewrite = (code, generator) => RuneRequirementPatch.Rewrite(code, generator, isUnlockable),
                ChangeAnchor = nameof(InsertBeforeNameRead),
            },
        };
    }

    [SetUp]
    public void SetUp() => ResetAll();

    [TearDown]
    public void TearDown() => ResetAll();

    [TestCase("VisibleLocalization")]
    [TestCase("RuneRequirement")]
    public void GuardsChangedIlWithoutPartialEdits(string subjectName)
    {
        Subject subject = subjects[subjectName];
        string group = subject.Group.Name;
        string owner = subject.Group.Owner;
        MethodInfo target = subject.Target;
        var errors = new List<string>();
        using var _ = LogScope.Capture(error: errors.Add);

        subject.Prepare();

        for (int variant = 0; variant < 5; variant++)
        {
            List<CodeInstruction> code = PatchProcessor.GetOriginalInstructions(target);
            int site = code.FindIndex(i => i.Calls(subject.Anchor));

            ILGenerator generator = new DynamicMethod("rejected", typeof(void), Type.EmptyTypes).GetILGenerator();

            switch (variant)
            {
                case 0:
                    code.RemoveAt(site);
                    break;
                case 1:
                    code.Insert(site, new CodeInstruction(code[site]));
                    break;
                case 2:
                    code[site].labels.Add(generator.DefineLabel());
                    break;
                case 3:
                    code[site].blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
                    break;
                case 4:
                    code[site - 1].opcode = OpCodes.Nop;
                    break;
            }

            var before = code.Select(i => new CodeInstruction(i)).ToList();
            var rewritten = subject.Rewrite(code, generator).ToList();
            bool accepted = subject.Accepted.Contains(variant);
            Assert.That(
                Same(before, rewritten) != accepted && Same(before, code),
                "mutation " + variant + (accepted ? " was rejected or changed input IL" : " changed input IL")
            );
        }

        subject.Verify();
        Assert.That(errors.Count == 1 && errors[0].StartsWith(group + ": NOT APPLIED"), "rejection was not reported");
        Assert.That(!Harmony.HasAnyPatches(owner), "rejected group remained registered");
    }

    [TestCase("VisibleLocalization")]
    [TestCase("RuneRequirement")]
    public void RollsBackUnexecutedDeferredTranspilerWithoutRemovingOtherOwners(string subjectName)
    {
        Subject subject = subjects[subjectName];
        string group = subject.Group.Name;
        string owner = subject.Group.Owner;
        MethodInfo target = subject.Target;
        var errors = new List<string>();
        using var _ = LogScope.Capture(error: errors.Add);

        new Harmony(Foreign).Patch(target, prefix: Hook(nameof(Noop)));
        new Harmony(Deferred).Patch(
            AccessTools.Method(AccessTools.TypeByName("HarmonyLib.PatchFunctions"), "UpdateWrapper"),
            prefix: Hook(nameof(SkipWrapper))
        );
        defer = true;
        subject.Prepare();
        defer = false;
        new Harmony(Deferred).UnpatchSelf();
        subject.Verify();
        subject.Verify();
        Assert.That(
            errors.Count == 1 && errors[0].StartsWith(group + ": NOT APPLIED"),
            "deferred rejection was not reported once"
        );
        Assert.That(
            !Harmony.HasAnyPatches(owner) && Harmony.GetPatchInfo(target)!.Owners.Contains(Foreign),
            "rollback crossed owners"
        );
    }

    [TestCase("VisibleLocalization")]
    [TestCase("RuneRequirement")]
    public void ReportsLostRewriteWhenLaterModChangesAnchor(string subjectName)
    {
        Subject subject = subjects[subjectName];
        string group = subject.Group.Name;
        string owner = subject.Group.Owner;
        MethodInfo target = subject.Target;
        var errors = new List<string>();
        using var _ = LogScope.Capture(error: errors.Add);

        subject.Prepare();
        subject.Verify();
        subject.Prepare();
        subject.Verify();
        Assert.That(
            Harmony.GetPatchInfo(target)!.Transpilers.Count(p => p.owner == owner) == 1,
            "duplicate installation"
        );
        new Harmony(Foreign).Patch(target, transpiler: Hook(subject.ChangeAnchor, Priority.First));
        new Harmony(Foreign).Patch(target, prefix: Hook(nameof(Noop)));
        Assert.That(
            errors.Count == 1 && errors[0].StartsWith(group + ": NO LONGER APPLIED"),
            "lost rewrite was not reported once"
        );
    }

    private void ResetAll()
    {
        defer = false;
        new Harmony(Deferred).UnpatchSelf();
        new Harmony(Foreign).UnpatchSelf();

        foreach (Subject subject in subjects.Values)
            subject.Group.Reset();
    }

    // Inserting a nop breaks the contiguous IL match
    private static IEnumerable<CodeInstruction> InsertBeforeTextSearch(IEnumerable<CodeInstruction> instructions) =>
        InsertNopBefore(instructions, "GetComponentsInChildren");

    private static IEnumerable<CodeInstruction> InsertBeforeNameRead(IEnumerable<CodeInstruction> instructions) =>
        InsertNopBefore(instructions, "get_name");

    private static IEnumerable<CodeInstruction> InsertNopBefore(
        IEnumerable<CodeInstruction> instructions,
        string method
    )
    {
        var code = instructions.ToList();
        int site = code.FindIndex(i => i.operand is MethodInfo called && called.Name == method);
        code.Insert(site, new CodeInstruction(OpCodes.Nop));
        return code;
    }

    private static bool Same(IList<CodeInstruction> left, IList<CodeInstruction> right) =>
        left.Count == right.Count
        && left.Zip(
                right,
                (a, b) =>
                    a.opcode == b.opcode
                    && Equals(a.operand, b.operand)
                    && a.labels.SequenceEqual(b.labels)
                    && a.blocks.SequenceEqual(b.blocks)
            )
            .All(v => v);

    private static bool SkipWrapper(ref MethodInfo? __result)
    {
        if (!defer)
            return true;

        __result = null;
        return false;
    }

    private static void Noop() { }

    private static HarmonyMethod Hook(string name, int priority = Priority.Normal) =>
        new HarmonyMethod(AccessTools.Method(typeof(PerformanceLookupGuardTests), name)) { priority = priority };
}
