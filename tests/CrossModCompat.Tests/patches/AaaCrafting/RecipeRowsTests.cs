using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

[TestFixture]
public sealed class RecipeRowsTests
{
    private const string Owner = "CrossModCompat.UI.AAARecipeRows";
    private const string Fixture = "CrossModCompat.Tests.AAARecipeRows";
    private const string Other = Fixture + ".Other";
    private static readonly Dictionary<Transform, GameObject> Objects = [];
    private static readonly Dictionary<Transform, List<Transform>> Children = [];
    private static readonly Dictionary<GameObject, bool> Active = [];
    private static readonly HashSet<GameObject> Pending = [];
    private static readonly MethodInfo SetActive = AccessTools.Method(typeof(GameObject), nameof(GameObject.SetActive));

    private static readonly MethodInfo Destroy = AccessTools.Method(
        typeof(Object),
        nameof(Object.Destroy),
        [typeof(Object)]
    );

    private static readonly Type Pair = AccessTools.Inner(typeof(InventoryGui), "RecipeDataPair");
    private static readonly Type PairList = typeof(List<>).MakeGenericType(Pair);

    private static readonly PropertyInfo[] PairProperties = new[]
    {
        "InterfaceElement",
        "Recipe",
        "ItemData",
        "CanCraft",
    }
        .Select(name => AccessTools.Property(Pair, name))
        .ToArray();

    private static int identity;
    private Assembly aaaCrafting = null!;
    private MethodInfo target = null!;
    private AaaCraftingFixture? aaa;
    private Harmony? native;

    [OneTimeSetUp]
    public void SetUpFixture()
    {
        RecipeRowsPatch.Group.Reset();
        aaaCrafting = Assembly.LoadFrom(
            Path.Combine(Program.Profile, "BepInEx/plugins/Azumatt-AAA_Crafting/AzuAntiArthriticCrafting.dll")
        );

        if (Program.IsServer)
            return;

        target = AccessTools.DeclaredMethod(
            aaaCrafting.GetType(
                "AzuAntiArthriticCrafting.Patches.PaginatorPatches+InventoryGuiUpdateRecipeListPatch",
                true
            ),
            "Postfix"
        );
        aaa = new AaaCraftingFixture(aaaCrafting);
        native = new Harmony(Fixture);
        native.Patch(SetActive, transpiler: Hook(nameof(ActivationBody)));
        native.Patch(Destroy, prefix: Hook(nameof(QueueDestroy)));
    }

    [OneTimeTearDown]
    public void TearDownFixture()
    {
        native?.UnpatchSelf();
        native = null;
        aaa?.Dispose();
        aaa = null;
        Program.ResetGroups();
        ClearState();
    }

    [SetUp]
    public void SetUp() => ResetCase();

    [TearDown]
    public void TearDown() => ResetCase();

    [Test, ServerOnly]
    public void ServerRemainsInactive()
    {
        var messages = new List<string>();
        using var _ = LogScope.Capture();
        CompatibilityInstaller.Install(
            guid => guid == "Azumatt.AzuAntiArthriticCrafting" ? aaaCrafting : null,
            messages.Add,
            _ => { },
            error => throw new Exception(error)
        );
        CompatibilityInstaller.Verify();
        Assert.That(
            !Harmony.HasAnyPatches(Owner)
                && messages.Exists(message => message.StartsWith("UI.AAARecipeRows: client-only")),
            "dedicated startup must not install client UI cleanup"
        );
    }

    [Test, ClientOnly]
    public void RowsStayBoundedAcrossRefreshes() => RowsStayBoundedAcrossRefreshes(aaaCrafting, target);

    [Test, ClientOnly]
    public void StayInactiveWithoutAaaAndRejectUnauditedAaa() =>
        RunGuardCase(
            (messages, _) =>
            {
                RecipeRowsPatch.Prepare(null);
                Assert.That(
                    messages.Exists(message =>
                        message.StartsWith("UI.AAARecipeRows: AzuAntiArthriticCrafting absent; inactive.")
                    ) && !Harmony.HasAnyPatches(Owner),
                    "absence leaves no AAA hook"
                );

                try
                {
                    RecipeRowsPatch.Prepare(typeof(Plugin).Assembly);
                    throw new Exception("unsupported AAA was accepted");
                }
                catch (NotSupportedException) { }

                Assert.That(!Harmony.HasAnyPatches(Owner), "an unsupported build must leave no hook");
            }
        );

    [Test, ClientOnly]
    public void RejectChangedDiscardBranchAndRollBackOwnHook() =>
        RunGuardCase(
            (_, errors) =>
            {
                new Harmony(Other).Patch(target, transpiler: Hook(nameof(ChangeDiscard)));
                RecipeRowsPatch.Prepare(aaaCrafting);
                RecipeRowsPatch.Verify();
                Assert.That(
                    errors.Count(message => message.StartsWith("UI.AAARecipeRows: NOT APPLIED")) == 1
                        && !Harmony.HasAnyPatches(Owner),
                    "changed pagination must fail verification and remove its cleanup hook"
                );
                Assert.That(Harmony.GetPatchInfo(target).Owners.Contains(Other), "foreign edit must survive rollback");
            }
        );

    [Test, ClientOnly]
    public void RejectRemovedRegistrationBeforeReportingApplication() =>
        RunGuardCase(
            (messages, errors) =>
            {
                RecipeRowsPatch.Prepare(aaaCrafting);
                new Harmony(Owner).UnpatchSelf();
                RecipeRowsPatch.Verify();
                Assert.That(
                    !messages.Exists(message => message.StartsWith("UI.AAARecipeRows: APPLIED"))
                        && errors.Exists(message => message.StartsWith("UI.AAARecipeRows: NOT APPLIED")),
                    "verification requires the installed registration"
                );
            }
        );

    [Test, ClientOnly]
    public void DisableCleanupAfterLaterIncompatibleHarmonyRewrite() =>
        RunGuardCase(
            (messages, errors) =>
            {
                RecipeRowsPatch.Prepare(aaaCrafting);
                RecipeRowsPatch.Verify();
                Assert.That(
                    messages.Count(message => message.StartsWith("UI.AAARecipeRows: APPLIED")) == 1,
                    "cleanup applies once"
                );
                RecipeRowsPatch.Verify();
                Assert.That(
                    messages.Count(message => message.StartsWith("UI.AAARecipeRows: APPLIED")) == 1,
                    "verification is idempotent"
                );
                Func<RectTransform, IList, IList, int, int, IList> previousBody = Pagination(target);

                new Harmony(Other).Patch(
                    target,
                    transpiler: new HarmonyMethod(AccessTools.Method(typeof(RecipeRowsTests), nameof(ChangeDiscard)))
                    {
                        priority = Priority.First,
                    }
                );

                Assert.That(
                    errors.Count(message => message.StartsWith("UI.AAARecipeRows: NO LONGER APPLIED")) == 1,
                    "lost rewrite must be reported"
                );
                Pending.Clear();
                RectTransform root = Fake<RectTransform>();
                Children[root] = [];
                object[] rows = Enumerable.Range(0, 3).Select(_ => Row(root)).ToArray();
                IList available = List(rows);
                previousBody(root, available, List(rows), 0, 1);
                Assert.That(
                    Pending.Count == 0
                        && Children[root].Count == 3
                        && Active[Element(rows[0])]
                        && !Active[Element(rows[1])]
                        && !Active[Element(rows[2])],
                    "cached cleanup calls must retain AAA visibility without deleting rows after loss"
                );
            }
        );

    private static void ResetCase()
    {
        new Harmony(Other).UnpatchSelf();
        RecipeRowsPatch.Group.Reset();
        ClearState();
    }

    private static void ClearState()
    {
        Objects.Clear();
        Children.Clear();
        Active.Clear();
        Pending.Clear();
    }

    private static void RunGuardCase(Action<List<string>, List<string>> action)
    {
        var messages = new List<string>();
        var errors = new List<string>();
        using var _ = LogScope.Capture(info: messages.Add, error: errors.Add);
        action(messages, errors);
    }

    // Sticks a nop between the false arg and SetActive to break the pattern
    private static IEnumerable<CodeInstruction> ChangeDiscard(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();

        int contains = code.FindIndex(i =>
            i.operand is MethodInfo method
            && method.DeclaringType == typeof(HashSet<GameObject>)
            && method.Name == "Contains"
        );

        Assert.That(contains >= 0, "AAA's discarded-page membership check exists");
        code.Insert(contains + 4, new CodeInstruction(OpCodes.Nop));
        return code;
    }

    private static object Row(Transform root)
    {
        GameObject row = Fake<GameObject>();
        Transform transform = Fake<RectTransform>();
        Objects[transform] = row;
        Children[root].Add(transform);
        Active[row] = true;
        object pair = Activator.CreateInstance(Pair)!;
        object[] values = [row, Fake<Recipe>(), new ItemDrop.ItemData(), identity % 2 == 0];
        for (int i = 0; i < values.Length; i++)
            PairProperties[i].SetValue(pair, values[i]);

        return pair;
    }

    private static GameObject Element(object pair) => (GameObject)PairProperties[0].GetValue(pair);

    private static IList List(IEnumerable<object> pairs)
    {
        var list = (IList)Activator.CreateInstance(PairList)!;
        foreach (object pair in pairs)
            list.Add(pair);

        return list;
    }

    private static T Fake<T>()
        where T : Object
    {
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(value, new IntPtr(++identity));
        return value;
    }

    private static void EndFrame(Transform root)
    {
        Children[root].RemoveAll(child => Pending.Contains(Objects[child]));
        Pending.Clear();
    }

    private static void Activation(GameObject row, bool active) => Active[row] = active;

    private static bool QueueDestroy(Object __0)
    {
        var row = (GameObject)__0;
        Assert.That(!Active[row], "discarded rows must be hidden before deferred destruction");
        Pending.Add(row);
        return false;
    }

    private static IEnumerable<CodeInstruction> ActivationBody() =>
        [
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldarg_1),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(RecipeRowsTests), nameof(Activation))),
            new CodeInstruction(OpCodes.Ret),
        ];

    private static int Count(Transform root) => Children[root].Count;

    private static Transform Child(Transform root, int index) => Children[root][index];

    private static GameObject GameObjectOf(Component component) => Objects[(Transform)component];

    private static Func<RectTransform, IList, IList, int, int, IList> Pagination(MethodInfo target)
    {
        List<CodeInstruction> code = PatchProcessor.GetCurrentInstructions(target);

        int start =
            code.FindIndex(i =>
                i.operand is MethodInfo m && m.Name == "Skip" && m.GetGenericArguments().SequenceEqual([Pair])
            ) - 2;

        Assert.That(start >= 0, "installed AAA page selection exists");

        int end = code.FindIndex(
            start,
            i => i.operand is MethodInfo m && m.DeclaringType == PairList && m.Name == "AddRange"
        );

        Assert.That(end > start, "installed AAA pagination block exists");

        var method = new DynamicMethod(
            "AaaPagination",
            typeof(IList),
            [typeof(RectTransform), typeof(IList), typeof(IList), typeof(int), typeof(int)],
            typeof(RecipeRowsTests),
            true
        );

        ILGenerator il = method.GetILGenerator();

        LocalBuilder[] locals = target
            .GetMethodBody()!
            .LocalVariables.Select(local => il.DeclareLocal(local.LocalType))
            .ToArray();

        foreach (
            (int Argument, int Local) argument in new (int Argument, int Local)[]
            {
                (0, 0),
                (1, 1),
                (2, 3),
                (3, 8),
                (4, 6),
            }
        )
        {
            il.Emit(OpCodes.Ldarg, (short)argument.Argument);

            if (argument.Argument is 1 or 2)
                il.Emit(OpCodes.Castclass, PairList);

            il.Emit(OpCodes.Stloc, locals[argument.Local]);
        }

        CodeInstruction[] block = code.Skip(start).Take(end - start + 1).ToArray();
        var labels = block.SelectMany(i => i.labels).Distinct().ToDictionary(label => label, _ => il.DefineLabel());

        var natives = new Dictionary<MethodInfo, MethodInfo>
        {
            [AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.childCount))] = AccessTools.Method(
                typeof(RecipeRowsTests),
                nameof(Count)
            ),
            [AccessTools.Method(typeof(Transform), nameof(Transform.GetChild))] = AccessTools.Method(
                typeof(RecipeRowsTests),
                nameof(Child)
            ),
            [AccessTools.PropertyGetter(typeof(Component), nameof(Component.gameObject))] = AccessTools.Method(
                typeof(RecipeRowsTests),
                nameof(GameObjectOf)
            ),
        };

        foreach (CodeInstruction instruction in block)
        {
            foreach (Label label in instruction.labels)
                il.MarkLabel(labels[label]);

            OpCode op = instruction.opcode;

            switch (instruction.operand)
            {
                case null:
                    il.Emit(op);
                    break;
                case LocalBuilder local:
                    il.Emit(op, locals[local.LocalIndex]);
                    break;
                case Label label:
                    il.Emit(op, labels[label]);
                    break;
                case MethodInfo call:
                    if (natives.TryGetValue(call, out MethodInfo replacement))
                        il.Emit(OpCodes.Call, replacement);
                    else
                        il.Emit(op, call);

                    break;
                case ConstructorInfo constructor:
                    il.Emit(op, constructor);
                    break;
                case FieldInfo field:
                    il.Emit(op, field);
                    break;
                case int number:
                    il.Emit(op, number);
                    break;
                case byte number:
                    il.Emit(op, number);
                    break;
                default:
                    throw new NotSupportedException("Unexpected pagination instruction: " + instruction);
            }
        }

        il.Emit(OpCodes.Ldloc_1);
        il.Emit(OpCodes.Ret);
        return (Func<RectTransform, IList, IList, int, int, IList>)
            method.CreateDelegate(typeof(Func<RectTransform, IList, IList, int, int, IList>));
    }

    private static HarmonyMethod Hook(string method) =>
        new HarmonyMethod(AccessTools.Method(typeof(RecipeRowsTests), method));

    private static void RowsStayBoundedAcrossRefreshes(Assembly aaaCrafting, MethodInfo target)
    {
        using var _ = LogScope.Capture();
        CompatibilityInstaller.Install(
            guid => guid == "Azumatt.AzuAntiArthriticCrafting" ? aaaCrafting : null,
            _ => { },
            _ => { },
            error => throw new Exception(error)
        );
        CompatibilityInstaller.Verify();
        Func<RectTransform, IList, IList, int, int, IList> paginate = Pagination(target);
        RectTransform root = Fake<RectTransform>();
        Children[root] = [];

        for (int refresh = 0; refresh < 30; refresh++)
        {
            object[] rows = Enumerable.Range(0, 7).Select(_ => Row(root)).ToArray();
            IList filtered = List(FilterRows(refresh, rows));
            object[] expected = ExpectedRows(refresh, rows);
            IList available = List(rows);
            VerifyPage(paginate, root, available, filtered, expected, refresh);
        }
    }

    private static object[] FilterRows(int refresh, object[] rows) =>
        (refresh % 3) switch
        {
            1 => [rows[5], rows[1], rows[3]],
            2 => [],
            _ => rows,
        };

    private static object[] ExpectedRows(int refresh, object[] rows) =>
        (refresh % 3) switch
        {
            1 => [rows[1], rows[3]],
            2 => [],
            _ => [rows[1], rows[2]],
        };

    private static void VerifyPage(
        Func<RectTransform, IList, IList, int, int, IList> paginate,
        RectTransform root,
        IList available,
        IList filtered,
        object[] expected,
        int refresh
    )
    {
        IList result = paginate(root, available, filtered, 1, 2);
        Assert.That(
            ReferenceEquals(result, available) && result.Count == expected.Length,
            "AAA keeps its list instance and the selected page"
        );

        for (int i = 0; i < expected.Length; i++)
        {
            Assert.That(
                PairProperties.All(property => Equals(property.GetValue(result[i]), property.GetValue(expected[i]))),
                "page order, item references and craftability remain intact"
            );
        }

        foreach (object row in expected)
        {
            Assert.That(
                Active[Element(row)] && !Pending.Contains(Element(row)),
                "selected rows remain active and are never scheduled for destruction"
            );
        }

        EndFrame(root);
        Assert.That(
            new HashSet<GameObject>(Children[root].Select(child => Objects[child])).SetEquals(expected.Select(Element)),
            "discarded rows survived pagination refresh " + refresh
        );
    }
}
