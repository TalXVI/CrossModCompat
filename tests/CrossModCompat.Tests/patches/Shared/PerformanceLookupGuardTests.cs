using System;
using System.Collections.Generic;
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
    }

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        var rune = Assembly.LoadFrom(Program.FindPlugin("RuneMagic.dll")!);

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
            },
            ["RuneRequirement"] = new Subject
            {
                Group = RuneRequirementPatch.Group,
                Target = isUnlockable,
                Anchor = AccessTools.PropertyGetter(typeof(UnityEngine.Object), "name"),
                Prepare = () => RuneRequirementPatch.Prepare(rune),
                Verify = RuneRequirementPatch.Verify,
                Rewrite = (code, generator) => RuneRequirementPatch.Rewrite(code, generator, isUnlockable),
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

    private void ResetAll()
    {
        foreach (Subject subject in subjects.Values)
            subject.Group.Reset();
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
}
