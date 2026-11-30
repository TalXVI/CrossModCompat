using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using ItemData = ItemDrop.ItemData;

[TestFixture]
public sealed class MagicRevampCraftingTests
{
    private const string Fixture = "CrossModCompat.Tests.MagicRevamp.Crafting";
    private const string ItemManagerOwner = "org.bepinex.helpers.ItemDataManager";
    private static readonly List<string> errors = [];

    private static readonly ItemData.SharedData shared = new ItemData.SharedData
    {
        m_name = "$bmr_scroll_test",
        m_maxStackSize = 100,
        m_itemType = ItemData.ItemType.Ammo,
    };

    private static readonly HarmonyPatchType[] allKinds =
    [
        HarmonyPatchType.Prefix,
        HarmonyPatchType.Postfix,
        HarmonyPatchType.Transpiler,
        HarmonyPatchType.Finalizer,
        HarmonyPatchType.ILManipulator,
    ];

    internal static GameObject prefab = null!;
    internal static ItemDrop prototype = null!;
    internal static Inventory? book;
    internal static bool missing;
    private static GameObject spawned = null!;
    private static ItemDrop produced = null!;
    private static ObjectDB database = null!;
    private static IntPtr nativeId;
    private static ItemData? postfixResult;
    private static int postfixStack;
    private static int postfixBookCount;
    private static Player player = null!;
    private static MethodInfo add = null!;
    private static Assembly? magic;
    private static Assembly? backpacks;
    private static MethodInfo magicRevampPostfix = null!;
    private static bool rejectRollback;
    private static List<(MethodBase Target, HarmonyPatchType Kind, Patch Patch)>? itemManagerPatches;

    private IDisposable? environment;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        LoadAssemblies();

        if (!Program.IsServer && magic != null && backpacks != null)
            environment = EnterClientEnvironment(out _);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        environment?.Dispose();
        environment = null;
        MagicRevampCraftingPatch.Group.Reset();
    }

    [SetUp]
    public void SetUp()
    {
        MagicRevampCraftingPatch.Group.Reset();
        errors.Clear();

        if (Program.IsServer || magic == null || backpacks == null)
            return;

        missing = false;
        book = null;
        rejectRollback = false;
        shared.m_maxQuality = 0;
        new Harmony(Fixture + ".Conflict").UnpatchSelf();
        new Harmony(Fixture + ".Duplicate").UnpatchSelf();
        new Harmony(Fixture + ".Refusal").UnpatchSelf();
        new Harmony(Fixture + ".Rollback").UnpatchSelf();
        RestoreSingleMagicRevampPostfix();
    }

    [Test]
    public void InactiveWithoutOptionalComposition()
    {
        var messages = new List<string>();
        using var _ = LogScope.Capture(info: messages.Add);
        MagicRevampCraftingPatch.Prepare(null, null);
        MagicRevampCraftingPatch.Verify();
        Assert.That(
            messages.Exists(m => m.Contains(": MagicRevamp absent; inactive."))
                && !Harmony.HasAnyPatches(MagicRevampCraftingPatch.Group.Owner),
            "absent composition was not reported"
        );
    }

    [Test]
    [ServerOnly]
    public void InactiveOnDedicatedServers()
    {
        RequireMods();
        var messages = new List<string>();
        using var _ = LogScope.Capture(info: messages.Add);
        MagicRevampCraftingPatch.Prepare(magic, backpacks);
        MagicRevampCraftingPatch.Verify();
        Assert.That(
            messages.Exists(m => m.Contains("inactive on dedicated server")),
            "dedicated role was not reported"
        );
    }

    [Test]
    [ClientOnly]
    public void MissingMagicRevampPostfix()
    {
        RequireMods();

        new Harmony(Mods.MagicRevamp).Unpatch(add, HarmonyPatchType.Postfix, Mods.MagicRevamp);
        errors.Clear();
        MagicRevampCraftingPatch.Prepare(magic, backpacks);
        MagicRevampCraftingPatch.Verify();
        Assert.That(
            errors.Count == 1
                && errors[0].Contains("NOT APPLIED")
                && !Harmony.HasAnyPatches(MagicRevampCraftingPatch.Group.Owner),
            "missing MagicRevamp hook must leave no crafting hooks"
        );
        errors.Clear();
    }

    [Test]
    [ClientOnly]
    public void DuplicateMagicRevampPostfix()
    {
        RequireMods();

        var duplicate = new Harmony(Fixture + ".Duplicate");
        try
        {
            duplicate.Patch(add, postfix: new HarmonyMethod(magicRevampPostfix));
            errors.Clear();
            MagicRevampCraftingPatch.Prepare(magic, backpacks);
            MagicRevampCraftingPatch.Verify();
            Assert.That(
                errors.Count == 1
                    && errors[0].Contains("NOT APPLIED")
                    && !Harmony.HasAnyPatches(MagicRevampCraftingPatch.Group.Owner),
                "duplicate MagicRevamp hook must leave no crafting hooks"
            );
        }
        finally
        {
            duplicate.UnpatchSelf();
            RestoreSingleMagicRevampPostfix();
            errors.Clear();
        }
    }

    [Test]
    [ClientOnly]
    public void FreshOutput()
    {
        InstallCraftingPatch();

        Inventory source = PlayerInventory(player);
        book = new Inventory("book", null, 3, 1);
        ItemData? result = Output(source, variant: 3);
        bool movedOut = result != null && result.m_stack == 5 && source.GetAllItems().Count == 0;

        bool meta =
            book.GetAllItems().Single().m_stack == 5
            && book.GetAllItems().Single().m_variant == 3
            && book.GetAllItems().Single().m_crafterName == "test";

        Assert.That(movedOut && meta, "fresh output or metadata changed");
        Assert.That(
            ReferenceEquals(postfixResult, result) && postfixStack == 5 && postfixBookCount == 0,
            "existing postfix did not observe original output before transfer"
        );
    }

    [Test]
    [ClientOnly]
    public void FreshMerge()
    {
        InstallCraftingPatch();

        foreach (
            (int targetCount, int expectedTarget, int expectedTotal, int expectedStacks) in new[]
            {
                (10, 15, 15, 1),
                (98, 100, 103, 2),
            }
        )
        {
            Inventory source = PlayerInventory(player);
            book = new Inventory("book", null, 2, 1);
            ItemData target = Item(targetCount);

            target.m_shared = new ItemData.SharedData
            {
                m_name = shared.m_name,
                m_maxStackSize = 100,
                m_itemType = shared.m_itemType,
            };

            target.m_durability = 10;
            target.m_crafterID = 100;
            target.m_crafterName = "test";
            book.GetAllItems().Add(target);
            ItemData? result = Output(source);

            bool output =
                result != null
                && result.m_stack == 5
                && result.m_crafterID == 100
                && result.m_crafterName == "test"
                && ReferenceEquals(postfixResult, result);

            bool stacks =
                target.m_stack == expectedTarget
                && book.GetAllItems().Sum(item => item.m_stack) == expectedTotal
                && book.GetAllItems().Count == expectedStacks
                && source.GetAllItems().Count == 0;

            Assert.That(output && stacks, "fresh output did not merge first while preserving the returned object");
        }
    }

    [Test]
    [ClientOnly]
    public void EquippedSource()
    {
        InstallCraftingPatch();

        Inventory source = PlayerInventory(player);
        book = new Inventory("book", null, 3, 1);
        ItemData old = Item(20);
        old.m_equipped = true;
        old.m_variant = 7;
        old.m_customData["mark"] = "stored";
        source.GetAllItems().Add(old);
        ItemData? result = Output(source, variant: 3);
        ItemData moved = book.GetAllItems().Single();
        bool sourceKept = result != null && old.m_stack == 20 && old.m_equipped;

        bool movedState =
            moved.m_stack == 5 && !moved.m_equipped && moved.m_variant == 7 && moved.m_customData["mark"] == "stored";

        Assert.That(sourceKept && movedState, "merged source state was not preserved");
    }

    [Test]
    [ClientOnly]
    public void Metadata()
    {
        InstallCraftingPatch();

        Inventory original = PlayerInventory(player);
        book = new Inventory("book", null, 3, 1);
        ItemData existing = Item(20);
        ItemData stored = Item(10);
        original.GetAllItems().Add(existing);
        book.GetAllItems().Add(stored);
        Type extensions = backpacks!.GetType("ItemDataManager.ItemExtensions", true)!;
        Type infoType = backpacks.GetType("ItemDataManager.ItemInfo", true)!;
        object info = AccessTools.Method(extensions, "Data", [typeof(ItemData)]).Invoke(null, [stored]);
        infoType.GetProperty("Item")!.SetValue(info, "blocked", ["test"]);
        Assert.That(
            Output(original) != null
                && existing.m_stack == 20
                && stored.m_stack == 10
                && book.GetAllItems().Count == 2
                && book.GetAllItems().Sum(item => item.m_stack) == 15,
            "Backpacks metadata must prevent merging different stored items"
        );

        foreach (
            Action<ItemData> difference in new Action<ItemData>[]
            {
                item => item.m_variant++,
                item => item.m_crafterID++,
                item => item.m_crafterName = "other",
                item => item.m_durability++,
                item => item.m_pickedUp = !item.m_pickedUp,
                item => item.m_cheated = !item.m_cheated,
                item => item.m_customData["mark"] = "other",
            }
        )
        {
            Inventory source = PlayerInventory(player);
            book = new Inventory("book", null, 3, 1);
            ItemData old = Item(20);
            old.m_crafterName = "old";
            old.m_customData["mark"] = "original";
            source.GetAllItems().Add(old);
            ItemData target = old.Clone();
            target.m_stack = 10;
            difference(target);
            book.GetAllItems().Add(target);
            ItemData? result = Output(source);
            ItemData separate = book.GetAllItems().Single(item => !ReferenceEquals(item, target));
            bool stacks = result != null && old.m_stack == 20 && target.m_stack == 10 && separate.m_stack == 5;

            bool cloned =
                separate.m_variant == old.m_variant
                && separate.m_cheated == old.m_cheated
                && separate.m_crafterID == old.m_crafterID
                && separate.m_crafterName == old.m_crafterName;

            bool rest =
                separate.m_durability == old.m_durability
                && separate.m_pickedUp == old.m_pickedUp
                && separate.m_customData["mark"] == "original";

            Assert.That(stacks && cloned && rest, "metadata-different stacks merged");
        }

        Inventory qualitySource = PlayerInventory(player);
        book = new Inventory("book", null, 3, 1);
        ItemData qualityItem = Item(20);
        ItemData lowerQuality = Item(10);
        qualityItem.m_quality = 2;
        qualityItem.m_shared.m_maxQuality = 1;
        qualitySource.GetAllItems().Add(qualityItem);
        book.GetAllItems().Add(lowerQuality);

        ItemData? qualityResult = qualitySource.AddItem(
            "BMR_TestScroll",
            5,
            2,
            0,
            100,
            "test",
            new Vector2i(-1, -1),
            false,
            false,
            false
        );

        Assert.That(
            qualityResult != null
                && qualityItem.m_stack == 20
                && lowerQuality.m_stack == 10
                && book.GetAllItems().Count == 2
                && book.GetAllItems().Single(item => item != lowerQuality).m_quality == 2,
            "different actual qualities merged"
        );
    }

    [Test]
    [ClientOnly]
    public void Capacity()
    {
        InstallCraftingPatch();

        Inventory source = PlayerInventory(player);
        book = new Inventory("book", null, 3, 1);
        ItemData first = Item(98);
        ItemData second = Item(95);
        first.m_gridPos = new Vector2i(0, 0);
        second.m_gridPos = new Vector2i(1, 0);
        source.GetAllItems().AddRange([first, second]);
        ItemData? result = Output(source, amount: 8);
        bool credited = result != null && result.m_stack == 1;

        bool debited =
            first.m_stack == 98
            && second.m_stack == 95
            && book.GetAllItems().Sum(item => item.m_stack) == 8
            && source.GetAllItems().Count == 2;

        Assert.That(credited && debited, "split credits changed");
        source = PlayerInventory(player);
        book = new Inventory("book", null, 1, 1);
        result = Output(source, amount: 205);
        Assert.That(
            result != null
                && result.m_stack == 5
                && book.GetAllItems().Sum(item => item.m_stack) == 100
                && source.GetAllItems().Sum(item => item.m_stack) == 105,
            "partial capacity did not conserve output"
        );
    }

    [Test]
    [ClientOnly]
    public void NullAndFull()
    {
        InstallCraftingPatch();

        Inventory source = PlayerInventory(player);
        book = new Inventory("book", null, 1, 1);
        book.GetAllItems().Add(Item(1));
        ItemData? result = Output(source);
        Assert.That(
            result != null
                && source.GetAllItems().Sum(item => item.m_stack) == 5
                && book.GetAllItems().Single().m_stack == 1,
            "full book changed output"
        );
        missing = true;

        try
        {
            Assert.That(
                source.AddItem("missing", 1, 1, 0, 0, "", new Vector2i(-1, -1), false, false, false) == null,
                "null result changed"
            );
        }
        finally
        {
            missing = false;
        }

        source = new Inventory("full", null, 1, 1);
        AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(player, source);
        ItemData existing = Item(98);
        source.GetAllItems().Add(existing);
        book = new Inventory("book", null, 1, 1);
        Assert.That(
            Output(source) == null && existing.m_stack == 100 && book.GetAllItems().Count == 0,
            "native partial failure must keep its original inventory result"
        );
    }

    [Test]
    [ClientOnly]
    public void RefusedTransfer()
    {
        InstallCraftingPatch();

        var refusal = new Harmony(Fixture + ".Refusal");
        try
        {
            MethodInfo remove = AccessTools.Method(typeof(Inventory), "RemoveItem", [typeof(ItemData)]);

            MethodInfo addAt = AccessTools.Method(
                typeof(Inventory),
                "AddItem",
                [typeof(ItemData), typeof(int), typeof(int), typeof(int), typeof(bool)]
            );

            foreach (
                string hook in new[]
                {
                    nameof(DenyRemove),
                    nameof(DenyDestination),
                    nameof(PartiallyAccept),
                    nameof(ThrowDestination),
                    nameof(PartiallyAcceptThenThrow),
                }
            )
            {
                RefusalVariant(refusal, remove, addAt, hook);
            }
        }
        finally
        {
            refusal.UnpatchSelf();
            errors.Clear();
        }
    }

    [Test]
    [ClientOnly]
    public void OriginalFailure()
    {
        InstallCraftingPatch();

        var refusal = new Harmony(Fixture + ".Refusal");
        try
        {
            Inventory source = PlayerInventory(player);
            book = new Inventory("book", null, 1, 1);
            HarmonyMethod failure = Hook(nameof(ThrowPrefab));
            failure.priority = Priority.First;
            refusal.Patch(AccessTools.Method(typeof(ObjectDB), "GetItemPrefab", [typeof(string)]), prefix: failure);
            errors.Clear();

            try
            {
                Output(source);
                throw new Exception("original failure was suppressed");
            }
            catch (InvalidOperationException error) when (error.Message == "original add failure") { }

            Assert.That(
                errors.Count == 0 && source.GetAllItems().Count == 0 && book.GetAllItems().Count == 0,
                "original failure must propagate without transfer or transfer diagnostic"
            );
        }
        finally
        {
            refusal.UnpatchSelf();
            errors.Clear();
        }
    }

    [Test]
    [ClientOnly]
    public void InstalledOnce()
    {
        InstallCraftingPatch();

        errors.Clear();
        MagicRevampCraftingPatch.Prepare(magic, backpacks);
        MagicRevampCraftingPatch.Verify();
        Patches addHooks = Harmony.GetPatchInfo(add);
        Patches magicRevampHooks = Harmony.GetPatchInfo(magicRevampPostfix);
        Assert.That(
            errors.Count == 0
                && addHooks.Prefixes.Count(p => p.owner == MagicRevampCraftingPatch.Group.Owner) == 1
                && addHooks.Transpilers.Count(p => p.owner == MagicRevampCraftingPatch.Group.Owner) == 1
                && addHooks.Finalizers.Count(p => p.owner == MagicRevampCraftingPatch.Group.Owner) == 1
                && magicRevampHooks.Prefixes.Count(p => p.owner == MagicRevampCraftingPatch.Group.Owner) == 1,
            "repeated installation must retain exactly the four owned hooks"
        );
    }

    [Test]
    [ClientOnly]
    public void LaterConflict()
    {
        InstallCraftingPatch();

        var conflict = new Harmony(Fixture + ".Conflict");
        try
        {
            errors.Clear();

            conflict.Patch(
                add,
                transpiler: new HarmonyMethod(AccessTools.Method(typeof(MagicRevampCraftingTests), nameof(AlterEntry)))
                {
                    priority = Priority.First,
                }
            );

            Assert.That(
                errors.Count == 1 && errors[0].Contains("NO LONGER APPLIED"),
                "later conflict must disable the group"
            );
            MagicRevampBehavior();
            MagicRevampCraftingPatch.Prepare(magic, backpacks);
            MagicRevampCraftingPatch.Verify();
            Assert.That(
                errors.Count == 1
                    && Harmony.GetPatchInfo(add).Transpilers.Count(p => p.owner == MagicRevampCraftingPatch.Group.Owner)
                        == 1,
                "repeat installation after conflict must not duplicate or reactivate hooks"
            );
            MagicRevampBehavior();
        }
        finally
        {
            conflict.UnpatchSelf();
            errors.Clear();
        }
    }

    [Test]
    [ClientOnly]
    public void InitialConflict()
    {
        RequireMods();

        MagicRevampCraftingPatch.Group.Reset();
        var conflict = new Harmony(Fixture + ".Conflict");
        try
        {
            conflict.Patch(
                add,
                transpiler: new HarmonyMethod(AccessTools.Method(typeof(MagicRevampCraftingTests), nameof(AlterEntry)))
                {
                    priority = Priority.First,
                }
            );

            errors.Clear();
            MagicRevampCraftingPatch.Prepare(magic, backpacks);
            MagicRevampCraftingPatch.Verify();
            Assert.That(
                errors.Count == 1
                    && errors[0].Contains("NOT APPLIED")
                    && !Harmony.HasAnyPatches(MagicRevampCraftingPatch.Group.Owner),
                "initial mismatch must remove all owned hooks"
            );
            MagicRevampBehavior();
        }
        finally
        {
            conflict.UnpatchSelf();
            errors.Clear();
        }
    }

    // Break the IL after hooks are registered so rollback actually has to undo stuff
    [Test]
    [ClientOnly]
    public void RollbackFailure()
    {
        RequireMods();

        MagicRevampCraftingPatch.Group.Reset();
        var rollback = new Harmony(Fixture + ".Rollback");
        var conflict = new Harmony(Fixture + ".Conflict");
        try
        {
            conflict.Patch(
                add,
                transpiler: new HarmonyMethod(AccessTools.Method(typeof(MagicRevampCraftingTests), nameof(AlterEntry)))
                {
                    priority = Priority.First,
                }
            );

            rollback.Patch(
                AccessTools.Method(
                    typeof(Harmony),
                    nameof(Harmony.Unpatch),
                    [typeof(MethodBase), typeof(HarmonyPatchType), typeof(string)]
                ),
                prefix: Hook(nameof(RejectRollback))
            );
            rejectRollback = true;
            errors.Clear();
            MagicRevampCraftingPatch.Prepare(magic, backpacks);
            MagicRevampCraftingPatch.Verify();
            Assert.That(
                errors.Count == 1 && errors[0].Contains("rollback failed"),
                "rollback failure must be reported"
            );
        }
        finally
        {
            rejectRollback = false;
            rollback.UnpatchSelf();
            MagicRevampCraftingPatch.Group.Reset();
            conflict.UnpatchSelf();
            errors.Clear();
        }
    }

    [Test]
    [ClientOnly]
    public void Unsupported()
    {
        RequireMods();

        MagicRevampCraftingPatch.Group.Reset();

        try
        {
            MagicRevampCraftingPatch.Prepare(typeof(MagicRevampCraftingTests).Assembly, backpacks);
            throw new Exception("unsupported build accepted");
        }
        catch (NotSupportedException) { }

        MagicRevampCraftingPatch.Prepare(magic, backpacks);
        MagicRevampCraftingPatch.Verify();
    }

    internal static IDisposable? EnterClientEnvironment(out Player activePlayer)
    {
        LoadAssemblies();

        if (magic == null || backpacks == null)
        {
            activePlayer = null!;
            return null;
        }

        var scope = new ClientEnvironment();
        activePlayer = player;
        return scope;
    }

    private static void RequireMods()
    {
        if (magic == null || backpacks == null)
            Assert.Ignore("MagicRevamp.dll or Backpacks.dll is not installed in PROFILE_PATH.");
    }

    internal static void InstallCraftingPatch()
    {
        RequireMods();
        errors.Clear();
        MagicRevampCraftingPatch.Prepare(magic, backpacks);
        MagicRevampCraftingPatch.Verify();
        Assert.That(errors.Count == 0, string.Join("\n", errors));
    }

    internal static void RestoreSingleMagicRevampPostfix()
    {
        var magicRevamp = new Harmony(Mods.MagicRevamp);
        magicRevamp.Unpatch(add, HarmonyPatchType.Postfix, Mods.MagicRevamp);
        magicRevamp.Patch(add, postfix: new HarmonyMethod(magicRevampPostfix));
    }

    internal static Inventory PlayerInventory(Player owner)
    {
        var inventory = new Inventory("player", null, 8, 1);
        AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(owner, inventory);
        return inventory;
    }

    internal static T Fake<T>()
        where T : UnityEngine.Object
    {
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(value, nativeId);
        return value;
    }

    internal static ItemData Item(int stack) =>
        new ItemData
        {
            m_shared = shared,
            m_stack = stack,
            m_quality = 1,
            m_dropPrefab = prefab,
        };

    private static void LoadAssemblies()
    {
        if (magic != null && backpacks != null)
            return;

        string plugins = Path.Combine(Program.Profile, "BepInEx/plugins");
        string[] magicFiles = Directory.GetFiles(plugins, "MagicRevamp.dll", SearchOption.AllDirectories);
        string[] backpackFiles = Directory.GetFiles(plugins, "Backpacks.dll", SearchOption.AllDirectories);
        if (magicFiles.Length == 0 || backpackFiles.Length == 0)
            return;

        magic = Assembly.LoadFrom(magicFiles.Single());
        backpacks = Assembly.LoadFrom(backpackFiles.Single());
    }

    private static void EnsureItemDataManager(bool managerAlreadyInstalled)
    {
        if (itemManagerPatches == null)
            CaptureItemDataManagerPatches();
        else if (!managerAlreadyInstalled)
            RestoreItemDataManagerPatches();

        Assert.That(Harmony.HasAnyPatches(ItemManagerOwner), "Backpacks ItemDataManager hooks did not register");
    }

    private static void CaptureItemDataManagerPatches()
    {
        RuntimeHelpers.RunClassConstructor(backpacks!.GetType("ItemDataManager.ItemInfo", true)!.TypeHandle);
        itemManagerPatches = Harmony
            .GetAllPatchedMethods()
            .SelectMany(method =>
            {
                Patches? info = Harmony.GetPatchInfo(method);
                return allKinds.SelectMany(kind =>
                    Guard.Of(info, kind).Where(p => p.owner == ItemManagerOwner).Select(patch => (method, kind, patch))
                );
            })
            .ToList();
    }

    private static void RestoreItemDataManagerPatches()
    {
        var manager = new Harmony(ItemManagerOwner);
        foreach ((MethodBase target, HarmonyPatchType kind, Patch patch) in itemManagerPatches!)
        {
            var hook = new HarmonyMethod(patch.PatchMethod, patch.priority, patch.before, patch.after, patch.debug);
            manager.Patch(
                target,
                prefix: kind == HarmonyPatchType.Prefix ? hook : null,
                postfix: kind == HarmonyPatchType.Postfix ? hook : null,
                transpiler: kind == HarmonyPatchType.Transpiler ? hook : null,
                finalizer: kind == HarmonyPatchType.Finalizer ? hook : null,
                ilmanipulator: kind == HarmonyPatchType.ILManipulator ? hook : null
            );
        }
    }

    private sealed class ClientEnvironment : IDisposable
    {
        private readonly Player previousPlayer;
        private readonly bool previousExists;
        private readonly bool managerAlreadyInstalled;
        private readonly FieldInfo managerGuid;
        private readonly object? previousManagerGuid;
        private readonly Harmony fixture;
        private readonly Harmony magicRevamp;
        private readonly LogScope logScope;

        internal ClientEnvironment()
        {
            string sandbox = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox");
            AccessTools
                .Method(typeof(BepInEx.Paths), "SetExecutablePath")
                .Invoke(
                    null,
                    [
                        typeof(MagicRevampCraftingTests).Assembly.Location,
                        Path.Combine(sandbox, "BepInEx"),
                        Program.Managed,
                        new[] { Path.Combine(Program.Profile, "BepInEx", "core") },
                    ]
                );
            previousPlayer = Player.m_localPlayer;
            previousExists = Player.m_localPlayerExists;
            managerAlreadyInstalled = Harmony.HasAnyPatches(ItemManagerOwner);
            managerGuid = AccessTools.Field(backpacks!.GetType("ItemDataManager.ItemInfo", true), "_modGuid");
            previousManagerGuid = managerGuid.GetValue(null);
            fixture = new Harmony(Fixture);
            magicRevamp = new Harmony(Mods.MagicRevamp);
            nativeId = Marshal.AllocHGlobal(sizeof(long));
            Marshal.WriteInt64(nativeId, 1);
            logScope = LogScope.Capture(info: _ => { }, error: errors.Add);

            try
            {
                prefab = Fake<GameObject>();
                spawned = Fake<GameObject>();
                prototype = Fake<ItemDrop>();
                produced = Fake<ItemDrop>();
                database = Fake<ObjectDB>();
                prototype.m_itemData = Item(1);
                add = AccessTools.Method(
                    typeof(Inventory),
                    "AddItem",
                    [
                        typeof(string),
                        typeof(int),
                        typeof(int),
                        typeof(int),
                        typeof(long),
                        typeof(string),
                        typeof(Vector2i),
                        typeof(bool),
                        typeof(bool),
                        typeof(bool),
                    ]
                );
                List<CodeInstruction> instructions = PatchProcessor.GetOriginalInstructions(add);

                var getComponent = (MethodInfo)
                    instructions.First(i => i.operand is MethodInfo m && m.Name == "GetComponent").operand;

                var instantiate = (MethodInfo)
                    instructions.First(i => i.operand is MethodInfo m && m.Name == "Instantiate").operand;

                fixture.Patch(AccessTools.PropertyGetter(typeof(ObjectDB), "instance"), prefix: Hook(nameof(Database)));
                fixture.Patch(
                    AccessTools.Method(typeof(ObjectDB), "GetItemPrefab", [typeof(string)]),
                    prefix: Hook(nameof(Prefab))
                );
                fixture.Patch(getComponent, prefix: Hook(nameof(Component)));
                fixture.Patch(instantiate, prefix: Hook(nameof(Instantiate)));
                fixture.Patch(
                    AccessTools.Method(typeof(UnityEngine.Object), "Destroy", [typeof(UnityEngine.Object)]),
                    prefix: Hook(nameof(Skip))
                );
                fixture.Patch(AccessTools.Method(typeof(ItemDrop), "SetQuality"), prefix: Hook(nameof(SetQuality)));
                fixture.Patch(
                    AccessTools.Method(typeof(ItemData), "GetMaxDurability"),
                    prefix: Hook(nameof(Durability))
                );

                foreach (string method in new[] { "Log", "LogWarning", "LogError" })
                {
                    fixture.Patch(
                        AccessTools.Method(typeof(ZLog), method, [typeof(object)]),
                        prefix: Hook(nameof(Skip))
                    );
                }

                fixture.Patch(
                    AccessTools.PropertyGetter(typeof(UnityEngine.Object), "name"),
                    prefix: Hook(nameof(Name))
                );
                Type cycle = magic!.GetType("MagicRevamp.Functions.CycleSpells", true)!;
                fixture.Patch(AccessTools.Method(cycle, "SpellBookContainer"), prefix: Hook(nameof(Book)));
                player = Fake<Player>();
                Player.m_localPlayer = player;
                Player.m_localPlayerExists = true;
                EnsureItemDataManager(managerAlreadyInstalled);
                managerGuid.SetValue(null, "org.bepinex.plugins.backpacks");
                magicRevampPostfix = AccessTools.Method(
                    magic.GetType("MagicRevamp.Patches.InventoryPatch", true),
                    "AddItem_Postfix"
                );
                magicRevamp.Patch(add, postfix: new HarmonyMethod(magicRevampPostfix));
                fixture.Patch(add, postfix: Hook(nameof(Observe)));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            missing = false;
            book = null;
            rejectRollback = false;
            MagicRevampCraftingPatch.Group.Reset();
            new Harmony(Fixture + ".Conflict").UnpatchSelf();
            new Harmony(Fixture + ".Duplicate").UnpatchSelf();
            new Harmony(Fixture + ".Refusal").UnpatchSelf();
            new Harmony(Fixture + ".Rollback").UnpatchSelf();

            if (!managerAlreadyInstalled)
                new Harmony(ItemManagerOwner).UnpatchSelf();

            managerGuid.SetValue(null, previousManagerGuid);
            magicRevamp.UnpatchSelf();
            fixture.UnpatchSelf();
            logScope.Dispose();
            Player.m_localPlayer = previousPlayer;
            Player.m_localPlayerExists = previousExists;

            if (nativeId != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(nativeId);
                nativeId = IntPtr.Zero;
            }
        }
    }

    private static void MagicRevampBehavior()
    {
        Inventory source = PlayerInventory(player);
        ItemData old = Item(20);
        source.GetAllItems().Add(old);
        book = new Inventory("book", null, 3, 1);
        ItemData? result = Output(source);
        Assert.That(
            result != null && old.m_stack == 25 && book.GetAllItems().Sum(x => x.m_stack) == 5,
            "MagicRevamp full merge did not reproduce duplication"
        );
        missing = true;

        try
        {
            source.AddItem("missing", 1, 1, 0, 0, "", new Vector2i(-1, -1), false, false, false);
            throw new Exception("MagicRevamp null did not throw");
        }
        catch (NullReferenceException) { }
        finally
        {
            missing = false;
        }
    }

    private static void RefusalVariant(Harmony refusal, MethodInfo remove, MethodInfo addAt, string hook)
    {
        Inventory source = PlayerInventory(player);
        book = new Inventory("book", null, 1, 1);
        refusal.Patch(hook == nameof(DenyRemove) ? remove : addAt, prefix: Hook(hook));
        errors.Clear();
        ItemData? result = Output(source);
        bool partial = hook is (nameof(PartiallyAccept)) or (nameof(PartiallyAcceptThenThrow));
        bool interrupted = hook is (nameof(ThrowDestination)) or (nameof(PartiallyAcceptThenThrow));

        bool output =
            result != null
            && result.m_stack == 5
            && result.m_crafterID == 100
            && ReferenceEquals(result, postfixResult);

        bool conserved =
            source.GetAllItems().Single().m_stack == (partial ? 3 : 5)
            && book.GetAllItems().Sum(item => item.m_stack) == (partial ? 2 : 0)
            && ReferenceEquals(result, source.GetAllItems().Single()) != partial;

        bool reported =
            errors.Count == 1
            && errors[0].Contains(interrupted ? "spell output transfer interrupted" : "output transfer rejected")
            && (!interrupted || errors[0].Contains(partial ? "partial destination failure" : "destination failure"));

        Assert.That(
            output && conserved && reported,
            hook + " must conserve output, preserve the return, and report the refusal"
        );
        refusal.UnpatchSelf();
    }

    private static ItemData? Output(Inventory inventory, int amount = 5, int variant = 0) =>
        inventory.AddItem("BMR_TestScroll", amount, 1, variant, 100, "test", new Vector2i(-1, -1), false, false, false);

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(MagicRevampCraftingTests), name));

    private static bool Database(ref ObjectDB __result)
    {
        __result = database;
        return false;
    }

    private static bool Prefab(ref GameObject? __result)
    {
        __result = missing ? null : prefab;
        return false;
    }

    private static bool Component(GameObject __instance, ref ItemDrop __result)
    {
        __result = ReferenceEquals(__instance, prefab) ? prototype : produced;
        return false;
    }

    private static bool Instantiate(ref GameObject __result)
    {
        produced.m_itemData = Item(1);
        __result = spawned;
        return false;
    }

    private static bool SetQuality(ItemDrop __instance, int __0)
    {
        __instance.m_itemData.m_quality = __0;
        return false;
    }

    private static bool Durability(ref float __result)
    {
        __result = 10;
        return false;
    }

    private static bool Book(ref Inventory? __result)
    {
        __result = book;
        return false;
    }

    private static bool Name(ref string __result)
    {
        __result = "BMR_TestScroll";
        return false;
    }

    private static bool Skip() => false;

    private static void Observe(ItemData? __result)
    {
        postfixResult = __result;
        postfixStack = __result?.m_stack ?? 0;
        postfixBookCount = book?.GetAllItems().Count ?? 0;
    }

    private static bool DenyDestination(Inventory __instance, ref bool __result)
    {
        if (!ReferenceEquals(__instance, book))
            return true;

        __result = false;
        return false;
    }

    private static bool DenyRemove(Inventory __instance, ref bool __result)
    {
        if (!ReferenceEquals(__instance, Player.m_localPlayer.GetInventory()))
            return true;

        __result = false;
        return false;
    }

    private static bool PartiallyAccept(Inventory __instance, ItemData __0, ref bool __result)
    {
        if (!ReferenceEquals(__instance, book))
            return true;

        ItemData accepted = __0.Clone();
        accepted.m_stack = 2;
        __0.m_stack -= 2;
        __instance.GetAllItems().Add(accepted);
        __result = false;
        return false;
    }

    private static bool ThrowDestination(Inventory __instance)
    {
        if (ReferenceEquals(__instance, book))
            throw new InvalidOperationException("destination failure");

        return true;
    }

    private static bool PartiallyAcceptThenThrow(Inventory __instance, ItemData __0, ref bool __result)
    {
        if (!ReferenceEquals(__instance, book))
            return true;

        PartiallyAccept(__instance, __0, ref __result);
        throw new InvalidOperationException("partial destination failure");
    }

    private static void ThrowPrefab() => throw new InvalidOperationException("original add failure");

    private static void RejectRollback(Harmony __instance)
    {
        if (rejectRollback && __instance.Id == MagicRevampCraftingPatch.Group.Owner)
            throw new InvalidOperationException("injected rollback failure");
    }

    private static IEnumerable<CodeInstruction> AlterEntry(IEnumerable<CodeInstruction> instructions) =>
        new[] { new CodeInstruction(OpCodes.Nop) }.Concat(instructions);
}
