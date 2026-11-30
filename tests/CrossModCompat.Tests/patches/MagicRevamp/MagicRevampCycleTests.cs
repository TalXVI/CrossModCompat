using System;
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
using SpellHud = (
    int CurrentStack,
    string CurrentSpell,
    int NextStack,
    string NextSpell,
    int PreviousStack,
    string PreviousSpell
);
using ItemData = ItemDrop.ItemData;

[TestFixture]
public sealed class MagicRevampCycleTests
{
    private const string Fixture = "CrossModCompat.Tests.MagicRevamp.Cycle";
    private const string Conflict = Fixture + ".Conflict";
    private const string RollbackOwner = Fixture + ".Rollback";
    private const string Ammo = "$ammo_spells";
    private static readonly List<string> errors = [];
    private static Assembly? magic;
    private static Assembly? backpacks;
    private static MethodInfo cycle = null!;
    private static MethodInfo names = null!;
    private static MethodInfo count = null!;
    private static MethodInfo next = null!;
    private static FieldInfo ammoField = null!;
    private static Player player = null!;
    private static Inventory inventory = null!;
    private static Inventory? book;
    private static ItemData weapon = null!;
    private static ItemData? equipped;
    private static string message = "";
    private static int equipCalls;
    private static int showCalls;
    private static bool staff = true;
    private static bool changeNext;
    private static bool rejectRollback;

    private Player? previousPlayer;
    private bool clientReady;
    private LogScope? logScope;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string plugins = Path.Combine(Program.Profile, "BepInEx/plugins");
        string[] magicFiles = Directory.GetFiles(plugins, "MagicRevamp.dll", SearchOption.AllDirectories);
        string[] backpackFiles = Directory.GetFiles(plugins, "Backpacks.dll", SearchOption.AllDirectories);

        if (magicFiles.Length == 0)
            return;

        magic = Assembly.LoadFrom(magicFiles.Single());

        if (Program.IsServer || backpackFiles.Length == 0)
            return;

        backpacks = Assembly.LoadFrom(backpackFiles.Single());
        Type type = magic.GetType("MagicRevamp.Functions.CycleSpells", true)!;
        cycle = AccessTools.Method(type, "CycleSpell");
        names = AccessTools.Method(type, "GetSpellHudNames");
        count = AccessTools.Method(type, "CountSpellStacks");
        next = AccessTools.Method(type, "EquipNextSpell");
        ammoField = AccessTools.Field(typeof(Humanoid), "m_ammoItem");
        previousPlayer = Player.m_localPlayer;
        var fixture = new Harmony(Fixture);
        fixture.Patch(AccessTools.Method(type, "SpellBookContainer"), prefix: Hook(nameof(Book)));
        fixture.Patch(AccessTools.Method(type, "StavesEquipped"), prefix: Hook(nameof(Staff)));
        fixture.Patch(AccessTools.Method(type, "ShowSpellEquipped"), prefix: Hook(nameof(Show)));
        fixture.Patch(AccessTools.Method(typeof(Humanoid), "GetCurrentWeapon"), prefix: Hook(nameof(Weapon)));
        fixture.Patch(
            AccessTools.Method(typeof(Humanoid), "EquipItem", [typeof(ItemData), typeof(bool)]),
            prefix: Hook(nameof(Equip))
        );
        fixture.Patch(
            AccessTools.Method(
                typeof(Player),
                "Message",
                [typeof(MessageHud.MessageType), typeof(string), typeof(int), typeof(Sprite), typeof(bool)]
            ),
            prefix: Hook(nameof(Message))
        );
        player = (Player)FormatterServices.GetUninitializedObject(typeof(Player));
        inventory = new Inventory("fixture", null, 8, 3);
        AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(player, inventory);
        Player.m_localPlayer = player;
        logScope = LogScope.Capture(info: _ => { }, error: errors.Add);
        clientReady = true;
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        logScope?.Dispose();
        logScope = null;
        rejectRollback = false;
        changeNext = false;
        MagicRevampCyclePatch.Group.Reset();
        new Harmony(RollbackOwner).UnpatchSelf();
        new Harmony(Conflict).UnpatchSelf();
        new Harmony(Fixture).UnpatchSelf();

        if (clientReady)
        {
            Player.m_localPlayer = previousPlayer!;
            book = null;
            clientReady = false;
        }
    }

    [SetUp]
    public void SetUp()
    {
        errors.Clear();
        rejectRollback = false;
        changeNext = false;
        MagicRevampCyclePatch.Group.Reset();
        new Harmony(RollbackOwner).UnpatchSelf();
        new Harmony(Conflict).UnpatchSelf();
    }

    [Test]
    public void InactiveWithoutMagicRevamp()
    {
        var messages = new List<string>();
        using var _ = LogScope.Capture(info: messages.Add);
        MagicRevampCyclePatch.Prepare(null, null);
        MagicRevampCyclePatch.Verify();
        Assert.That(
            messages.Exists(m => m.Contains(": MagicRevamp absent; inactive.")),
            "absent mod is reported inactive"
        );
    }

    [Test]
    [ClientOnly]
    public void InactiveWithoutBackpacks()
    {
        if (magic == null)
            Assert.Ignore("MagicRevamp.dll is not installed in PROFILE_PATH.");

        var messages = new List<string>();
        using var _ = LogScope.Capture(info: messages.Add);
        MagicRevampCyclePatch.Prepare(magic, null);
        MagicRevampCyclePatch.Verify();
        Assert.That(
            !MagicRevampCyclePatch.Group.Installed && messages.Exists(m => m.Contains(": Backpacks absent; inactive.")),
            "absent Backpacks is reported inactive without installing hooks"
        );
    }

    [Test]
    [ServerOnly]
    public void InactiveOnDedicatedServers()
    {
        if (magic == null)
            Assert.Ignore("MagicRevamp.dll is not installed in PROFILE_PATH.");

        var messages = new List<string>();
        using var _ = LogScope.Capture(info: messages.Add);
        MagicRevampCyclePatch.Prepare(magic, null);
        MagicRevampCyclePatch.Verify();
        Assert.That(
            messages.Exists(m => m.Contains("client-only; inactive on dedicated server")),
            "server role is reported inactive"
        );
    }

    [Test]
    [ClientOnly]
    public void Guards()
    {
        RequireClient();

        // MagicRevamp requires Backpacks, should just report absent
        MagicRevampCyclePatch.Prepare(magic, null);

        if (MagicRevampCyclePatch.Group.Installed)
            throw new Exception("missing dependency installed hooks");

        try
        {
            MagicRevampCyclePatch.Prepare(typeof(MagicRevampCycleTests).Assembly, backpacks);
            throw new Exception("unsupported MagicRevamp accepted");
        }
        catch (NotSupportedException) { }

        try
        {
            MagicRevampCyclePatch.Prepare(magic, typeof(MagicRevampCycleTests).Assembly);
            throw new Exception("unsupported Backpacks accepted");
        }
        catch (NotSupportedException) { }

        MagicRevampCyclePatch.Prepare(null, backpacks);
        MagicRevampCyclePatch.Verify();
        Assert.That(
            Harmony.GetPatchInfo(cycle)?.Transpilers.All(p => p.owner != MagicRevampCyclePatch.Group.Owner) != false,
            "failed and absent guards add no cycle hook"
        );
    }

    [Test]
    [ClientOnly]
    public void Idempotence()
    {
        InstallCyclePatch();

        MagicRevampCyclePatch.Prepare(magic, backpacks);
        MagicRevampCyclePatch.Verify();
        Assert.That(
            errors.Count == 0
                && Harmony.GetPatchInfo(cycle).Transpilers.Count(p => p.owner == MagicRevampCyclePatch.Group.Owner) == 1
                && Harmony.GetPatchInfo(names).Prefixes.Count(p => p.owner == MagicRevampCyclePatch.Group.Owner) == 1,
            "repeated installation keeps exactly one hook on each method"
        );
    }

    [Test]
    [ClientOnly]
    public void Hotbar()
    {
        InstallCyclePatch();

        for (int x = 0; x < 8; x++)
        {
            Reset();
            ItemData utility = Scroll("portal", x, 0);
            ItemData first = Scroll("fire", 0, 1);
            ItemData last = Scroll("ice", 1, 1);
            inventory.GetAllItems().AddRange([utility, first, last]);
            Current(last);
            InvokeCycle();
            Assert.That(ReferenceEquals(equipped, first), "wrap must skip player hotbar slot " + x);
            Assert.That(
                (int)count.Invoke(null, null) == 3,
                "MagicRevamp's shared manual-availability count remains unchanged"
            );
        }
    }

    [Test]
    [ClientOnly]
    public void GridOrder()
    {
        InstallCyclePatch();

        Reset();
        ItemData utility = Scroll("portal", 0, 0);
        ItemData first = Scroll("fire", 0, 1);
        ItemData last = Scroll("ice", 3, 1);
        ItemData arrow = Scroll("arrow", 2, 1);
        arrow.m_shared.m_name = "$item_arrowwood";
        arrow.m_shared.m_ammoType = "arrow";
        inventory.GetAllItems().AddRange([last, utility, arrow, first]);
        Current(null);
        Assert.That(
            Preview().NextSpell == first.m_shared.m_name,
            "no-current preview chooses the first grid candidate"
        );
        InvokeCycle();
        Assert.That(ReferenceEquals(equipped, first), "no-current cycle chooses the first grid candidate");
        SpellHud preview = Preview();
        Assert.That(
            preview.CurrentSpell == first.m_shared.m_name
                && preview.NextSpell == last.m_shared.m_name
                && preview.PreviousSpell == last.m_shared.m_name,
            "preview shows actual current, next and previous candidates"
        );
        InvokeCycle();
        Assert.That(ReferenceEquals(equipped, last), "next follows grid order, not list order");
        Assert.That(Preview().NextSpell == first.m_shared.m_name, "preview agrees with wrap");
        InvokeCycle();
        Assert.That(ReferenceEquals(equipped, first), "wrap returns to the first candidate");
    }

    [Test]
    [ClientOnly]
    public void Duplicates()
    {
        InstallCyclePatch();

        Reset();
        ItemData firstCopy = Scroll("fire", 5, 1);
        ItemData laterCopy = Scroll("fire", 0, 1);
        ItemData middle = Scroll("ice", 1, 1);
        ItemData nextSpell = Scroll("wind", 3, 1);
        inventory.GetAllItems().AddRange([firstCopy, laterCopy, middle, nextSpell]);
        Current(middle);
        InvokeCycle();
        Assert.That(ReferenceEquals(equipped, nextSpell), "list-first duplicate retains its later grid position");
        InvokeCycle();
        Assert.That(ReferenceEquals(equipped, firstCopy), "first physical representative is selected");
        InvokeCycle();
        Assert.That(ReferenceEquals(equipped, middle), "duplicate is not an extra cycle entry");
    }

    [Test]
    [ClientOnly]
    public void SpellBook()
    {
        InstallCyclePatch();

        Reset();
        ItemData hotbar = Scroll("portal", 0, 0);
        inventory.GetAllItems().Add(hotbar);
        book = new Inventory("book", null, 6, 2);
        ItemData first = Scroll("fire", 0, 0);
        ItemData second = Scroll("ice", 1, 0);
        book.GetAllItems().AddRange([second, first]);
        Current(null);
        InvokeCycle();
        Assert.That(ReferenceEquals(equipped, first), "book row zero remains eligible");
        Assert.That(Preview().NextSpell == second.m_shared.m_name, "book preview follows its own inventory");
        InvokeCycle();
        Assert.That(ReferenceEquals(equipped, second), "book cycle includes both first-row slots");
        InvokeCycle();
        Assert.That(ReferenceEquals(equipped, first), "book cycle wraps without using player hotbar");
        Current(hotbar);
        Assert.That(
            Preview().CurrentSpell == hotbar.m_shared.m_name && Preview().NextSpell == first.m_shared.m_name,
            "a manually selected player hotbar scroll remains current with a book equipped"
        );
        InvokeCycle();
        Assert.That(ReferenceEquals(equipped, first), "a manual player scroll cycles into the equipped book");
    }

    [Test]
    [ClientOnly]
    public void ManualSelection()
    {
        InstallCyclePatch();

        Reset();
        ItemData manual = Scroll("portal", 0, 0);
        ItemData only = Scroll("fire", 0, 1);
        inventory.GetAllItems().AddRange([manual, only]);
        Current(manual);
        SpellHud preview = Preview();
        Assert.That(
            preview.CurrentSpell == manual.m_shared.m_name && preview.NextSpell == only.m_shared.m_name,
            "manually selected hotbar spell remains current while the preview shows the eligible spell"
        );
        InvokeCycle();
        Assert.That(ReferenceEquals(equipped, only), "one candidate is reachable from a different manual spell");
        InvokeCycle();
        Assert.That(
            equipCalls == 1 && message.Contains("$bmr_onlyhaveonespell"),
            "one unchanged candidate retains MagicRevamp's message"
        );
        Reset();
        inventory.GetAllItems().Add(manual);
        Current(manual);
        InvokeCycle();
        Assert.That(
            equipCalls == 0 && message.Contains("$bmr_nospellinventory"),
            "no cycle candidates do not re-equip the manual spell"
        );
        Assert.That(
            (int)count.Invoke(null, null) == 1 && ReferenceEquals(ammoField.GetValue(player), manual),
            "shared count and manually equipped hotbar spell remain available"
        );
        preview = Preview();
        Assert.That(
            preview.CurrentSpell == manual.m_shared.m_name && preview.NextSpell == "" && preview.PreviousSpell == "",
            "manual-only preview shows current without a fictitious next"
        );
        Reset();
        inventory.GetAllItems().Add(only);
        Current(null);
        InvokeCycle();
        Assert.That(ReferenceEquals(equipped, only), "one candidate is reachable with no current spell");
    }

    [Test]
    [ClientOnly]
    public void RemovedCurrent()
    {
        InstallCyclePatch();

        foreach (bool useBook in new[] { false, true })
        {
            Reset();
            Inventory source = useBook ? book = new Inventory("book", null, 6, 2) : inventory;
            int row = useBook ? 0 : 1;
            ItemData consumed = Scroll("fire", 0, row);
            ItemData remaining = Scroll("fire", 1, row);
            source.GetAllItems().AddRange([consumed, remaining]);
            Current(consumed);
            Assert.That(
                source.RemoveItem(consumed, 1) && !source.GetAllItems().Contains(consumed),
                "the game removes the consumed stack"
            );
            SpellHud preview = Preview();
            Assert.That(
                preview.CurrentSpell == "" && preview.NextSpell == remaining.m_shared.m_name,
                "a removed current stack is not shown as active"
            );
            InvokeCycle();
            Assert.That(ReferenceEquals(equipped, remaining), "a remaining stack of the same spell is selectable");
            source.RemoveItem(remaining, 1);
            preview = Preview();
            Assert.That(
                preview.CurrentSpell == "" && preview.NextSpell == "" && preview.PreviousSpell == "",
                "removing the final stack leaves no stale current or preview"
            );
        }
    }

    [Test]
    [ClientOnly]
    public void UnrelatedBehavior()
    {
        InstallCyclePatch();

        Reset();
        inventory.GetAllItems().Add(Scroll("fire", 0, 1));
        staff = false;
        InvokeCycle();
        Assert.That(equipCalls == 0 && showCalls == 0 && message == "", "staff gate remains authoritative");
        staff = true;
        weapon.m_shared.m_ammoType = "arrow";
        ItemData arrow = Scroll("arrow", 2, 1);
        arrow.m_shared.m_name = "$item_arrowwood";
        arrow.m_shared.m_ammoType = "arrow";
        inventory.GetAllItems().Add(arrow);
        Current(arrow);
        Assert.That(
            Preview().CurrentSpell == "$item_arrowwood",
            "nonspell preview retains the original MagicRevamp enumeration"
        );
        InvokeCycle();
        Assert.That(message.Contains("$bmr_onlyhaveonespell"), "nonspell weapon keeps MagicRevamp's cycle behavior");
    }

    [Test]
    [ClientOnly]
    public void LaterConflict()
    {
        InstallCyclePatch();

        var conflict = new Harmony(Conflict);
        try
        {
            errors.Clear();
            changeNext = false;

            conflict.Patch(
                cycle,
                transpiler: new HarmonyMethod(AccessTools.Method(typeof(MagicRevampCycleTests), nameof(ChangeCount)))
                {
                    priority = Priority.First,
                }
            );

            Assert.That(
                errors.Count == 1 && errors[0].Contains("NO LONGER APPLIED"),
                "changed call site disables the group"
            );
            MagicRevampBehavior();
            MagicRevampCyclePatch.Prepare(magic, backpacks);
            MagicRevampCyclePatch.Verify();
            Assert.That(
                errors.Count == 1
                    && Harmony.GetPatchInfo(cycle).Transpilers.Count(p => p.owner == MagicRevampCyclePatch.Group.Owner)
                        == 1,
                "reinstall after a conflict does not add duplicate hooks or enable a partial group"
            );
            MagicRevampBehavior();
        }
        finally
        {
            conflict.UnpatchSelf();
        }
    }

    [Test]
    [ClientOnly]
    public void InitialConflict()
    {
        RequireClient();

        MagicRevampCyclePatch.Group.Reset();
        errors.Clear();
        changeNext = true;
        var conflict = new Harmony(Conflict);

        try
        {
            conflict.Patch(
                cycle,
                transpiler: new HarmonyMethod(AccessTools.Method(typeof(MagicRevampCycleTests), nameof(ChangeCount)))
                {
                    priority = Priority.First,
                }
            );

            MagicRevampCyclePatch.Prepare(magic, backpacks);
            MagicRevampCyclePatch.Verify();
            Assert.That(
                errors.Count == 1
                    && errors[0].Contains("NOT APPLIED")
                    && Harmony.GetPatchInfo(cycle)?.Transpilers.All(p => p.owner != MagicRevampCyclePatch.Group.Owner)
                        != false,
                "an unmatched next call rejects the group"
            );
            MagicRevampBehavior();
        }
        finally
        {
            conflict.UnpatchSelf();
            changeNext = false;
        }
    }

    [Test]
    [ClientOnly]
    public void Rollback()
    {
        RequireClient();

        MagicRevampCyclePatch.Group.Reset();
        errors.Clear();
        MagicRevampCyclePatch.Prepare(magic, backpacks);
        new Harmony(MagicRevampCyclePatch.Group.Owner).Unpatch(
            names,
            HarmonyPatchType.Prefix,
            MagicRevampCyclePatch.Group.Owner
        );
        MagicRevampCyclePatch.Verify();
        Assert.That(
            errors.Count == 1
                && Harmony.GetPatchInfo(cycle)?.Transpilers.All(p => p.owner != MagicRevampCyclePatch.Group.Owner)
                    != false,
            "a missing preview hook removes the cycle hook"
        );
        MagicRevampBehavior();
    }

    [Test]
    [ClientOnly]
    public void RollbackFailure()
    {
        RequireClient();

        MagicRevampCyclePatch.Group.Reset();
        errors.Clear();
        var rollback = new Harmony(RollbackOwner);

        try
        {
            MagicRevampCyclePatch.Prepare(magic, backpacks);
            new Harmony(MagicRevampCyclePatch.Group.Owner).Unpatch(
                names,
                HarmonyPatchType.Prefix,
                MagicRevampCyclePatch.Group.Owner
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
            MagicRevampCyclePatch.Verify();
            rejectRollback = false;
            Assert.That(errors.Count == 1 && errors[0].Contains("rollback failed"), "rollback failure is reported");
            MagicRevampBehavior();
        }
        finally
        {
            rejectRollback = false;
            rollback.UnpatchSelf();
        }
    }

    private void RequireClient()
    {
        if (!clientReady)
            Assert.Ignore("MagicRevamp.dll or Backpacks.dll is not installed in PROFILE_PATH.");
    }

    private void InstallCyclePatch()
    {
        RequireClient();
        MagicRevampCyclePatch.Prepare(magic, backpacks);
        MagicRevampCyclePatch.Verify();
        Assert.That(errors.Count == 0, string.Join("\n", errors));
    }

    private static void MagicRevampBehavior()
    {
        Reset();
        ItemData utility = Scroll("portal", 0, 0);
        ItemData first = Scroll("fire", 0, 1);
        ItemData last = Scroll("ice", 1, 1);
        ItemData arrow = Scroll("arrow", 2, 1);
        arrow.m_shared.m_name = "$item_arrowwood";
        arrow.m_shared.m_ammoType = "arrow";
        inventory.GetAllItems().AddRange([utility, first, last, arrow]);
        Current(last);
        InvokeCycle();
        Assert.That(ReferenceEquals(equipped, utility), "the original wrap selects the hotbar utility scroll");
        Current(last);
        Assert.That(Preview().NextSpell == "$item_arrowwood", "the original preview lists unrelated ammo");
    }

    private static void Reset()
    {
        inventory.GetAllItems().Clear();
        book = null;
        equipped = null;
        message = "";
        equipCalls = showCalls = 0;
        staff = true;

        weapon = new ItemData
        {
            m_shared = new ItemData.SharedData { m_name = "$bmr_staff", m_ammoType = Ammo },
        };

        Current(null);
    }

    private static ItemData Scroll(string name, int x, int y) =>
        new ItemData
        {
            m_gridPos = new Vector2i(x, y),
            m_stack = 1,
            m_shared = new ItemData.SharedData
            {
                m_name = "$bmr_scroll_" + name,
                m_itemType = ItemData.ItemType.Ammo,
                m_ammoType = Ammo,
            },
        };

    private static void Current(ItemData? item) => ammoField.SetValue(player, item);

    private static void InvokeCycle() => cycle.Invoke(null, null);

    private static SpellHud Preview() => ((int, string, int, string, int, string))names.Invoke(null, [player]);

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(MagicRevampCycleTests), name));

    private static bool Book(ref Inventory? __result)
    {
        __result = book;
        return false;
    }

    private static bool Staff(ref bool __result)
    {
        __result = staff;
        return false;
    }

    private static bool Show()
    {
        showCalls++;
        return false;
    }

    private static bool Weapon(ref ItemData __result)
    {
        __result = weapon;
        return false;
    }

    private static bool Equip(ItemData __0, ref bool __result)
    {
        equipped = __0;
        equipCalls++;
        Current(__0);
        __result = true;
        return false;
    }

    private static bool Message(string __1)
    {
        message = __1;
        return false;
    }

    private static void RejectRollback(Harmony __instance)
    {
        if (rejectRollback && __instance.Id == MagicRevampCyclePatch.Group.Owner)
            throw new InvalidOperationException("Injected rollback failure");
    }

    private static IEnumerable<CodeInstruction> ChangeCount(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo replacement = AccessTools.Method(
            typeof(MagicRevampCycleTests),
            changeNext ? nameof(EquipNextSpell) : nameof(CountSpellStacks)
        );

        MethodInfo original = changeNext ? next : count;
        foreach (CodeInstruction instruction in instructions)
        {
            var copy = new CodeInstruction(instruction);
            if (copy.Calls(original))
            {
                copy.opcode = OpCodes.Call;
                copy.operand = replacement;
            }

            yield return copy;
        }
    }

    private static int CountSpellStacks() => (int)count.Invoke(null, null);

    private static ItemData EquipNextSpell() => (ItemData)next.Invoke(null, null);
}
