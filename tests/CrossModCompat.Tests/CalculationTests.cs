using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Emit;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;

[TestFixture]
[ClientOnly]
public sealed class CalculationTests
{
    private static ResourceStack<object, string> Stack(
        string source,
        int count,
        int quality = 1,
        string name = "fish",
        int world = 0
    ) => new ResourceStack<object, string>(new object(), source, name, quality, world, count, source != "player");

    private static IngredientPlan<object, string>? Select(
        ResourceStack<object, string>[] stacks,
        int amount,
        bool leaveOne = false,
        Func<string, bool>? allowed = null
    ) =>
        IngredientSelector.Select(
            stacks,
            new[] { new ResourceNeed<string>("fish", 5, amount, allowed ?? (_ => true)) },
            0,
            leaveOne
        );

    [Test]
    public void FileHashesUpdateWhenFileChanges()
    {
        string Hash(string file) => Guard.Sha256(file);

        string Expected(byte[] data)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
        }

        string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "hash-" + Guid.NewGuid().ToString("N") + ".bin");
        byte[] first = [1, 2, 3, 4];
        byte[] second = [5, 6, 7, 8];
        byte[] longer = [9, 9, 9, 9, 9];
        var written = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        try
        {
            File.WriteAllBytes(path, first);
            File.SetLastWriteTimeUtc(path, written);
            Assert.That(Hash(path) == Expected(first), "first hash");
            File.WriteAllBytes(path, second);
            File.SetLastWriteTimeUtc(path, written.AddSeconds(1));
            Assert.That(Hash(path) == Expected(second), "new write time rehashes");
            File.WriteAllBytes(path, longer);
            File.SetLastWriteTimeUtc(path, written.AddSeconds(1));
            Assert.That(Hash(path) == Expected(longer), "new size rehashes");
            File.Delete(path);
            Assert.Throws<FileNotFoundException>(() => Hash(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void ContainerEligibility()
    {
        ResourceStack<object, string>[] stacks =
        [
            Stack("player", 1, 1),
            Stack("excluded", 100, 5),
            Stack("eligible", 11, 3),
        ];

        IngredientPlan<object, string> plan = Select(stacks, 12, allowed: source => !Equals(source, "excluded"))!;
        Assert.That(
            plan.Ingredients.Single().Tier == 0 && plan.Allocations.All(a => !Equals(a.Stack.Source, "excluded")),
            "restriction"
        );
        Assert.That(Select(stacks, 13, allowed: source => !Equals(source, "excluded")) == null, "restriction boundary");
    }

    [Test]
    public void LeaveOnePerContainerAndSharedQualityBudget()
    {
        Assert.That(Select([Stack("chest1", 12, 3)], 12, true) == null, "leave one exact");
        Assert.That(Select([Stack("chest1", 13, 3)], 12, true)!.Ingredients.Single().Tier == 3, "leave one sufficient");
        Assert.That(
            Select([Stack("chest1", 12, 3), Stack("chest1", 1, 1)], 12, true)!.Ingredients.Single().Tier == 3,
            "reserve alternative quality"
        );
        Assert.That(Select([Stack("chest1", 6, 3), Stack("chest2", 6, 3)], 11, true) == null, "each container");
    }

    [Test]
    public void WorldLevelFilteringMatchesImpactfulSkills()
    {
        Assert.That(Select([Stack("player", 20, 5, world: -1)], 12) == null, "world level");
    }

    [Test]
    public void MultipleDistinctRequirementsConsumeCorrectQuantities()
    {
        ResourceStack<object, string>[] stacks = [Stack("player", 12, 3), Stack("chest1", 5, name: "linen")];

        ResourceNeed<string>[] needs =
        [
            new ResourceNeed<string>("fish", 5, 12, _ => true),
            new ResourceNeed<string>("linen", 1, 5, _ => true),
        ];

        IngredientPlan<object, string> plan = IngredientSelector.Select(stacks, needs, 0, false)!;
        Assert.That(plan.Ingredients[0].Tier == 3 && plan.Ingredients[1].Tier == 0, "qualities");
        Dictionary<object, int> counts = Commit(plan, stacks);
        Assert.That(counts[stacks[0].Id] == 0 && counts[stacks[1].Id] == 0, "both requirements consumed");
    }

    [Test]
    public void FailedOutputRestoresEverySelectedStack()
    {
        ResourceStack<object, string>[] stacks = [Stack("player", 4, 3), Stack("chest1", 8, 3)];
        Dictionary<object, int> counts = Counts(stacks);
        var reservation = new IngredientReservation<object, string>(Select(stacks, 12)!);
        Assert.That(
            reservation.Reserve(
                s => counts[s.Id],
                a =>
                {
                    counts[a.Stack.Id] -= a.Count;
                    return true;
                },
                (s, count) => counts[s.Id] = count
            ),
            "reserve"
        );
        reservation.Complete(false, (s, count) => counts[s.Id] = count);
        Assert.That(stacks.All(s => counts[s.Id] == s.Count), "rollback");
    }

    [Test]
    public void FailedRemovalAfterMutationRollsBack()
    {
        ResourceStack<object, string>[] stacks = [Stack("player", 4, 3), Stack("chest1", 8, 3)];
        Dictionary<object, int> counts = Counts(stacks);
        var reservation = new IngredientReservation<object, string>(Select(stacks, 12)!);
        Assert.Throws<InvalidOperationException>(() =>
            reservation.Reserve(
                s => counts[s.Id],
                a =>
                {
                    counts[a.Stack.Id] -= a.Count;

                    if (a.Stack.Container)
                        throw new InvalidOperationException("test removal failure");

                    return true;
                },
                (s, count) => counts[s.Id] = count
            )
        );

        Assert.That(stacks.All(s => counts[s.Id] == s.Count), "mutating failure rollback");
    }

    [Test]
    public void ChangedInputsCancelBeforeAnyRemoval()
    {
        ResourceStack<object, string>[] stacks = [Stack("player", 12, 3)];
        var reservation = new IngredientReservation<object, string>(Select(stacks, 12)!);
        bool removed = false;
        Assert.That(
            !reservation.Reserve(
                _ => 11,
                _ =>
                {
                    removed = true;
                    return true;
                },
                (_, __) => { }
            ),
            "changed input"
        );
        Assert.That(!removed, "no partial consumption");
    }

    [Test]
    public void OnlyTheKnownParserIsRewritten()
    {
        List<CodeInstruction> known = [.. Parse(OpCodes.Ldc_I4_0), .. Parse(OpCodes.Ldc_I4_0)];
        Assert.That(DropRangePatch.EditMaximum(known) && known[1].opcode == OpCodes.Ldc_I4_0, "both read the minimum");
        Assert.That(known[6].opcode == OpCodes.Ldc_I4_1, "the second one reads the maximum");
        Assert.That(!DropRangePatch.EditMaximum([.. Parse(OpCodes.Ldc_I4_0)]), "only one call");
        Assert.That(
            !DropRangePatch.EditMaximum([.. Parse(OpCodes.Ldc_I4_1), .. Parse(OpCodes.Ldc_I4_0)]),
            "the first one reads something else"
        );
    }

    // int.TryParse(parts[index], out value)
    private static CodeInstruction[] Parse(OpCode index) =>
        [
            new CodeInstruction(OpCodes.Ldarg_1),
            new CodeInstruction(index),
            new CodeInstruction(OpCodes.Ldelem_Ref),
            new CodeInstruction(OpCodes.Ldloca_S, 0),
            new CodeInstruction(
                OpCodes.Call,
                AccessTools.Method(typeof(int), "TryParse", [typeof(string), typeof(int).MakeByRefType()])
            ),
        ];

    private static Dictionary<object, int> Commit(
        IngredientPlan<object, string> plan,
        ResourceStack<object, string>[] stacks
    )
    {
        Dictionary<object, int> counts = Counts(stacks);
        var reservation = new IngredientReservation<object, string>(plan);
        Assert.That(
            reservation.Reserve(
                s => counts[s.Id],
                a =>
                {
                    counts[a.Stack.Id] -= a.Count;
                    return true;
                },
                (s, count) => counts[s.Id] = count
            ),
            "reservation"
        );
        reservation.Complete(true, (s, count) => counts[s.Id] = count);
        Assert.That(
            !reservation.Reserve(s => counts[s.Id], _ => throw new Exception("double consumption"), (_, __) => { }),
            "idempotence"
        );
        return counts;
    }

    private static Dictionary<object, int> Counts(ResourceStack<object, string>[] stacks) =>
        stacks.ToDictionary(s => s.Id, s => s.Count);
}
