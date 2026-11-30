using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using CrossModCompat;
using HarmonyLib;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using NUnit.Framework;

[TestFixture]
public sealed class PatchGroupTests
{
    [Test]
    public void RequiresDependency()
    {
        var dependency = new PatchGroup("Tests.Dependency");
        var dependent = new PatchGroup("Tests.Dependent", requires: dependency);

        List<string> errors = Logged(() =>
        {
            try
            {
                _ = Assert.Catch<InvalidOperationException>(
                    () => dependent.Prefix(Method(nameof(Dependent)), Hook),
                    "A group registered a hook before the group it requires was installed."
                );
                Assert.That(
                    !dependent.Installed && !Harmony.HasAnyPatches(dependent.Owner),
                    "A group registered a hook before the group it requires was installed."
                );
                dependency.Prefix(Method(nameof(Dependency)), Hook);
                dependent.Prefix(Method(nameof(Dependent)), Hook);
                Assert.That(
                    !dependent.Confirm("test") && !Harmony.HasAnyPatches(dependent.Owner),
                    "A group confirmed while the group it requires was still pending."
                );
                dependent.Prefix(Method(nameof(Dependent)), Hook);
                dependency.Reset();
                Assert.That(
                    dependent.Pending && !dependent.Confirm("test") && !Harmony.HasAnyPatches(dependent.Owner),
                    "A group confirmed after the group it requires was rolled back."
                );
            }
            finally
            {
                dependent.Reset();
                dependency.Reset();
            }
        });

        string rejected = "Tests.Dependent: NOT APPLIED; Tests.Dependency is not applied";
        Assert.That(
            errors.Count == 2 && errors[0].StartsWith(rejected) && errors[1].StartsWith(rejected),
            "The rejection did not name the missing group: " + string.Join(Environment.NewLine, errors)
        );
    }

    [Test]
    public void DependencyLossCascades()
    {
        var dependency = new PatchGroup("Tests.Dependency");
        var dependent = new PatchGroup("Tests.Dependent", requires: dependency);
        var transitive = new PatchGroup("Tests.Transitive", requires: dependent);

        void Apply()
        {
            dependency.Prefix(Method(nameof(Dependency)), Hook);
            Assert.That(dependency.Confirm("test"), "The required group did not confirm.");
            dependent.Prefix(Method(nameof(Dependent)), Hook);
            Assert.That(dependent.Confirm("test"), "The dependent group did not confirm.");
        }

        List<string> errors = Logged(() =>
        {
            try
            {
                Apply();
                transitive.Prefix(Method(nameof(Transitive)), Hook);
                Assert.That(transitive.Confirm("test"), "The transitive group did not confirm.");
                dependency.Lose("test");
                Assert.That(dependent.Lost, "A group stayed applied after the group it requires was lost.");
                Assert.That(transitive.Lost, "A group stayed applied after a group two levels down was lost.");
                transitive.Reset();
                dependent.Reset();
                dependency.Reset();
                Apply();
                dependency.Reset();
                Assert.That(dependent.Lost, "A group stayed applied after the group it requires was rolled back.");
                dependency.Prefix(Method(nameof(Dependency)), Hook);
                Assert.That(
                    dependency.Confirm("test") && dependent.Lost,
                    "A lost group came back when the group it requires was applied again."
                );
            }
            finally
            {
                transitive.Reset();
                dependent.Reset();
                dependency.Reset();
            }
        });

        string cascade = "Tests.Dependent: NO LONGER APPLIED; Tests.Dependency is no longer applied";
        Assert.That(
            errors.Count == 4
                && errors[1].StartsWith(cascade)
                && errors[2].StartsWith("Tests.Transitive: NO LONGER APPLIED; Tests.Dependent is no longer applied")
                && errors[3].StartsWith(cascade),
            "The dependent group did not report each loss once: " + string.Join(Environment.NewLine, errors)
        );
    }

    [Test]
    public void TypedState()
    {
        var group = new PatchGroup<string>("Tests.Typed");

        _ = Logged(() =>
        {
            try
            {
                _ = Assert.Catch<InvalidOperationException>(
                    () => _ = group.State,
                    "An unprepared group returned members."
                );
                group.State = "members";
                group.Prefix(Method(nameof(Typed)), Hook);
                Assert.That(!group.Active(out _), "A pending group reported active members.");
                Assert.That(
                    group.Confirm("test") && group.Active(out string? members) && members == "members",
                    "An enabled group did not report its members."
                );
                group.Lose("test");
                Assert.That(
                    !group.Active(out _) && group.State == "members",
                    "A lost group reported active members or dropped the members its hooks read."
                );
                group.Reset();
                _ = Assert.Catch<InvalidOperationException>(
                    () => _ = group.State,
                    "A rolled-back group kept its members."
                );
            }
            finally
            {
                group.Reset();
            }
        });
    }

    [Test]
    public void StateClearsOnlyAfterRollback()
    {
        int cleared = 0;
        var group = new PatchGroup("Tests.Lifecycle", clearState: () => cleared++);
        MethodInfo target = Method(nameof(Lifecycle));

        _ = Logged(() =>
        {
            try
            {
                group.Prefix(target, Hook);
                Assert.That(group.Confirm("test"), "The group did not confirm its own hook.");
                group.Lose("test");
                Assert.That(
                    group.Lost && cleared == 0,
                    "A lost group cleared the state that its still-registered hooks read."
                );
                group.Reset();
                Assert.That(
                    cleared == 1 && !group.Installed && !Harmony.HasAnyPatches(group.Owner),
                    "Reset did not unpatch the group and clear its state."
                );
                group.Prefix(target, Hook);
                group.Fail("test");
                Assert.That(
                    cleared == 2 && !group.Installed && !Harmony.HasAnyPatches(group.Owner),
                    "A failed group did not unpatch and clear its state."
                );
            }
            finally
            {
                group.Reset();
            }
        });
    }

    [Test]
    public void ConfirmRejectsStrayRegistration()
    {
        var group = new PatchGroup("Tests.Stray");
        MethodInfo target = Method(nameof(Stray));

        List<string> errors = Logged(() =>
        {
            try
            {
                group.Prefix(target, Hook);
                new Harmony(group.Owner).Patch(target, postfix: new HarmonyMethod(Method(nameof(Other))));
                Assert.That(!group.Confirm("test"), "The group confirmed with a registration it did not make.");
                Assert.That(!Harmony.HasAnyPatches(group.Owner), "The rejected group kept registrations.");
            }
            finally
            {
                new Harmony(group.Owner).UnpatchSelf();
                group.Reset();
            }
        });

        Assert.That(
            errors.Count == 1
                && errors[0].StartsWith("Tests.Stray: NOT APPLIED; unexpected CrossModCompat.Tests.Stray"),
            "The rejection did not name the stray registration: " + string.Join(Environment.NewLine, errors)
        );
    }

    // Harmony's UnpatchSelf removes a patch method from every owner, and every group shares Built
    [Test]
    public void RollbackKeepsOtherGroupsOnSharedTarget()
    {
        var kept = new PatchGroup("Tests.Kept");
        var failed = new PatchGroup("Tests.Failed");
        MethodInfo target = Method(nameof(Shared));

        List<string> errors = Logged(() =>
        {
            try
            {
                kept.Prefix(target, Hook);
                failed.Postfix(target, Other);
                failed.Fail("test");
                Assert.That(kept.Confirm("test"), "Another group's rollback took this group's hooks with it.");
            }
            finally
            {
                kept.Reset();
                failed.Reset();
            }
        });

        Assert.That(
            errors.Count == 1 && errors[0].StartsWith("Tests.Failed: NOT APPLIED; test"),
            "Unexpected rollback diagnostics: " + string.Join(Environment.NewLine, errors)
        );
    }

    private static PatchGroup? manipulatorGroup;
    private static bool acceptManipulator;

    [Test]
    public void ManipulatorVerifiesAndCircuitBreaks()
    {
        var group = new PatchGroup("Tests.Manipulator");
        MethodInfo target = Method(nameof(Manipulated));
        var other = new Harmony("CrossModCompat.Tests.ManipulatorOther");
        manipulatorGroup = group;
        acceptManipulator = false;

        List<string> errors = Logged(() =>
        {
            try
            {
                group.ILManipulator(target, EditManipulated);
                Assert.That(
                    !group.Confirm("test") && !Harmony.HasAnyPatches(group.Owner),
                    "A rejected manipulator confirmed or left hooks behind."
                );
                Assert.That(Manipulated() == 7, "A rejected manipulator mutated the target.");

                acceptManipulator = true;
                group.ILManipulator(target, EditManipulated);
                Assert.That(group.Confirm("test"), "A matching manipulator did not confirm.");
                Assert.That(Manipulated() == 8, "A confirmed manipulator edit did not execute.");

                acceptManipulator = false;
                other.Patch(target, prefix: new HarmonyMethod(Method(nameof(Hook))));
                Assert.That(group.Lost, "A later manipulator rejection did not mark the group lost.");
                Assert.That(Manipulated() == 7, "A lost manipulator kept modifying the target.");
            }
            finally
            {
                other.UnpatchSelf();
                group.Reset();
                manipulatorGroup = null;
            }
        });

        Assert.That(
            errors.Count == 2
                && errors[0].StartsWith("Tests.Manipulator: NOT APPLIED; expected constant missing")
                && errors[1].StartsWith("Tests.Manipulator: NO LONGER APPLIED; expected constant missing"),
            "Unexpected manipulator diagnostics: " + string.Join(Environment.NewLine, errors)
        );
    }

    private static void EditManipulated(ILContext il, MethodBase original) =>
        manipulatorGroup!.Manipulate(
            original,
            il,
            "expected constant missing",
            context =>
            {
                if (!acceptManipulator)
                    return false;

                Instruction? constant = null;
                foreach (Instruction instruction in context.Instrs)
                {
                    if (instruction.OpCode == OpCodes.Ldc_I4_7)
                    {
                        constant = instruction;
                        break;
                    }
                }

                if (constant == null)
                    return false;

                constant.OpCode = OpCodes.Ldc_I4_8;
                return true;
            }
        );

    private static List<string> Logged(Action run)
    {
        var errors = new List<string>();
        using var _ = LogScope.Capture(info: _ => { }, error: errors.Add);
        run();
        return errors;
    }

    private static MethodInfo Method(string name) => AccessTools.DeclaredMethod(typeof(PatchGroupTests), name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Lifecycle() => 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Stray() => 2;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Dependency() => 3;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Dependent() => 4;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Typed() => 5;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Transitive() => 6;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Manipulated() => 7;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Shared() => 8;

    private static void Hook() { }

    private static void Other() { }
}
