using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class MagicRevampInventoryTests
{
    private const string Fixture = "CrossModCompat.Tests.MagicRevamp.Inventory";
    private const string Other = Fixture + ".Other";
    private static readonly MethodInfo Contains = AccessTools.Method(typeof(Inventory), "ContainsItem");
    private static readonly MethodInfo Ammo = AccessTools.Method(typeof(Inventory), "GetAmmoItem");

    private static readonly MethodInfo Remove = AccessTools.Method(
        typeof(Inventory),
        "RemoveItem",
        [typeof(ItemDrop.ItemData), typeof(int)]
    );

    private static readonly List<string> Errors = [];
    private static Inventory? book;
    private static ItemDrop.ItemData weapon = null!;
    private static bool throwOnRepatch;
    private static readonly NativeFakes native = new();
    private static int changes;

    private readonly Harmony environment = new Harmony(Fixture);
    private readonly Harmony magicRevamp = new Harmony(Mods.MagicRevamp);
    private Assembly? magic;
    private Assembly? backpacks;
    private MethodInfo magicRevampContains = null!;
    private MethodInfo magicRevampAmmo = null!;
    private MethodInfo magicRevampRemove = null!;
    private Inventory playerInventory = null!;
    private Inventory chest = null!;
    private GameObject prefab = null!;
    private LogScope? logScope;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string? magicPath = Program.FindPlugin("MagicRevamp.dll");
        string? backpacksPath = Program.FindPlugin("Backpacks.dll");

        if (magicPath == null || backpacksPath == null)
            return;

        magic = Assembly.LoadFrom(magicPath);
        backpacks = Assembly.LoadFrom(backpacksPath);

        if (Program.IsServer)
            return;

        logScope = LogScope.Capture(error: Errors.Add);
        Type inventoryPatch = magic.GetType("MagicRevamp.Patches.InventoryPatch", true)!;
        magicRevampContains = AccessTools.Method(inventoryPatch, "ContainsItem_Postfix");
        magicRevampAmmo = AccessTools.Method(inventoryPatch, "GetAmmoItem_Postfix");
        magicRevampRemove = AccessTools.Method(inventoryPatch, "RemoveItem_Postfix");

        MethodInfo spellBook = AccessTools.Method(
            magic.GetType("MagicRevamp.Functions.CycleSpells", true)!,
            "SpellBookContainer"
        );

        environment.Patch(spellBook, prefix: Hook(nameof(Book)));
        environment.Patch(AccessTools.Method(typeof(Humanoid), "GetCurrentWeapon"), prefix: Hook(nameof(Weapon)));
        environment.Patch(AccessTools.PropertyGetter(typeof(UnityEngine.Object), "name"), prefix: Hook(nameof(Name)));
        environment.Patch(AccessTools.Method(typeof(ZLog), "Log", [typeof(object)]), prefix: Hook(nameof(Skip)));
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        logScope?.Dispose();
        MagicRevampInventoryPatch.Group.Reset();
        new Harmony(Other).UnpatchSelf();
        new Harmony(Fixture).UnpatchSelf();
        new Harmony(Mods.MagicRevamp).UnpatchSelf();
        Player.m_localPlayer = null;
        native.Dispose();
    }

    [SetUp]
    public void SetUp()
    {
        MagicRevampInventoryPatch.Group.Reset();
        new Harmony(Other).UnpatchSelf();
        new Harmony(Mods.MagicRevamp).UnpatchSelf();
        Player.m_localPlayer = null;
        book = null;
        throwOnRepatch = false;
        Errors.Clear();
    }

    [Test]
    public void InactiveWhenEitherDependencyAbsent()
    {
        RequireMods();
        MagicRevampInventoryPatch.Prepare(magic, null);
        MagicRevampInventoryPatch.Verify();
        MagicRevampInventoryPatch.Prepare(null, backpacks);
        MagicRevampInventoryPatch.Verify();
        Assert.That(
            !MagicRevampInventoryPatch.Group.Enabled && !Harmony.HasAnyPatches(MagicRevampInventoryPatch.Group.Owner),
            "missing dependency installed hooks"
        );
    }

    [Test]
    [ServerOnly]
    public void StaysInactiveOnDedicatedServer()
    {
        RequireMods();
        MagicRevampInventoryPatch.Prepare(magic, backpacks);
        MagicRevampInventoryPatch.Verify();
        Assert.That(
            !MagicRevampInventoryPatch.Group.Enabled && !Harmony.HasAnyPatches(MagicRevampInventoryPatch.Group.Owner),
            "server installed client inventory hooks"
        );
    }

    [Test]
    [ClientOnly]
    public void RejectsUnsupportedMagicRevampBuilds()
    {
        RequireMods();
        Assert.Throws<NotSupportedException>(() =>
            MagicRevampInventoryPatch.Prepare(typeof(Plugin).Assembly, backpacks)
        );
        Assert.Throws<NotSupportedException>(() => MagicRevampInventoryPatch.Prepare(magic, typeof(Plugin).Assembly));
        Assert.That(
            !MagicRevampInventoryPatch.Group.Enabled && !Harmony.HasAnyPatches(MagicRevampInventoryPatch.Group.Owner),
            "unsupported MagicRevamp was accepted"
        );
    }

    [Test]
    [ClientOnly]
    public void RejectsMissingMagicRevampRegistrations()
    {
        RequireMods();
        MagicRevampInventoryPatch.Prepare(magic, backpacks);
        MagicRevampInventoryPatch.Verify();
        Assert.That(
            !MagicRevampInventoryPatch.Group.Enabled
                && !Harmony.HasAnyPatches(MagicRevampInventoryPatch.Group.Owner)
                && Errors.Exists(e => e.Contains("NOT APPLIED")),
            "missing MagicRevamp hooks were accepted"
        );
    }

    [Test]
    [ClientOnly]
    public void RejectsDuplicateMagicRevampHooks()
    {
        InstallMagicRevampPostfixes();
        var other = new Harmony(Other);
        other.Patch(Contains, postfix: new HarmonyMethod(magicRevampContains));
        MagicRevampInventoryPatch.Prepare(magic, backpacks);
        MagicRevampInventoryPatch.Verify();
        Assert.That(
            !MagicRevampInventoryPatch.Group.Enabled
                && !Harmony.HasAnyPatches(MagicRevampInventoryPatch.Group.Owner)
                && Errors.Exists(e => e.Contains("NOT APPLIED")),
            "duplicate MagicRevamp hook was accepted"
        );
    }

    [Test]
    [ClientOnly]
    public void RollsBackPartiallyInstalledGroup()
    {
        InstallMagicRevampPostfixes();
        environment.Patch(magicRevampAmmo, transpiler: Hook(nameof(RejectOnce)));

        try
        {
            MagicRevampInventoryPatch.Prepare(magic, backpacks);
            throwOnRepatch = true;
            MagicRevampInventoryPatch.Verify();
            Assert.That(
                !throwOnRepatch
                    && !MagicRevampInventoryPatch.Group.Enabled
                    && !Harmony.HasAnyPatches(MagicRevampInventoryPatch.Group.Owner)
                    && Errors.Exists(e => e.Contains("NOT APPLIED")),
                $"rollback: pending throw={throwOnRepatch}, ready={MagicRevampInventoryPatch.Group.Enabled}, "
                    + $"owner patched={Harmony.HasAnyPatches(MagicRevampInventoryPatch.Group.Owner)}, errors={string.Join(" | ", Errors)}"
            );
        }
        finally
        {
            throwOnRepatch = false;
            environment.Unpatch(
                magicRevampAmmo,
                AccessTools.Method(typeof(MagicRevampInventoryTests), nameof(RejectOnce))
            );
        }
    }

    [Test]
    [ClientOnly]
    public void VerifiesExactMagicRevampHooks()
    {
        InstallMagicRevampPostfixes();
        MagicRevampInventoryPatch.Prepare(magic, backpacks);
        Assert.That(!MagicRevampInventoryPatch.Group.Enabled, "group enabled before verification");
        MagicRevampInventoryPatch.Verify();
        Assert.That(
            MagicRevampInventoryPatch.Group.Enabled && Errors.Count == 0,
            "exact MagicRevamp hooks did not verify"
        );
        MagicRevampInventoryPatch.Prepare(magic, backpacks);
        MagicRevampInventoryPatch.Verify();

        foreach (MethodInfo target in new[] { magicRevampContains, magicRevampAmmo, magicRevampRemove })
        {
            Assert.That(
                Harmony.GetPatchInfo(target)!.Prefixes.Count(p => p.owner == MagicRevampInventoryPatch.Group.Owner)
                    == 1,
                "duplicate replacement hook"
            );
        }
    }

    [Test]
    [ClientOnly]
    public void RemovesDirectAndRedirectedBookStacksOnce()
    {
        InstallWithActors();
        ItemDrop.ItemData scroll = Item("scroll", 10, "$ammo_spells");
        book!.GetAllItems().Add(scroll);
        Assert.That(
            book.RemoveItem(scroll, 2) && scroll.m_stack == 8 && changes == 1,
            "direct book removal was not exact"
        );
        scroll.m_stack = 10;
        changes = 0;
        Assert.That(
            playerInventory.RemoveItem(scroll, 2) && scroll.m_stack == 8 && changes == 1,
            "redirected removal or change event failed"
        );
    }

    [Test]
    [ClientOnly]
    public void LeavesOrdinaryAndFailedRemovalsNative()
    {
        InstallWithActors();
        ItemDrop.ItemData stone = Item("stone", 2, "");
        ItemDrop.ItemData other = Item("stone", 2, "");
        ItemDrop.ItemData scroll = Item("scroll", 10, "$ammo_spells");
        playerInventory.GetAllItems().Add(stone);
        chest.GetAllItems().Add(other);
        book!.GetAllItems().Add(scroll);
        Assert.That(
            playerInventory.RemoveItem(stone, 1) && stone.m_stack == 1 && playerInventory.GetAllItems().Contains(stone),
            "player item lost"
        );
        Assert.That(
            chest.RemoveItem(other, 1) && other.m_stack == 1 && chest.GetAllItems().Contains(other),
            "chest item lost"
        );
        Assert.That(
            !chest.RemoveItem(scroll, 2) && scroll.m_stack == 10 && changes == 0,
            "foreign removal touched the book"
        );
    }

    [Test]
    [ClientOnly]
    public void PreservesNativeRemovalBoundaries()
    {
        InstallWithActors();
        ItemDrop.ItemData scroll = Item("scroll", 5, "$ammo_spells");
        book!.GetAllItems().Add(scroll);
        Assert.That(
            !playerInventory.RemoveItem(scroll, 0)
                && !playerInventory.RemoveItem(scroll, -1)
                && scroll.m_stack == 5
                && changes == 0,
            "invalid redirected amount mutated the book"
        );
        Assert.That(
            book.RemoveItem(scroll, 0) && scroll.m_stack == 5 && changes == 1,
            "direct zero changed native semantics"
        );
        Assert.That(
            playerInventory.RemoveItem(scroll, 100) && !book.GetAllItems().Contains(scroll) && changes == 2,
            "overamount failed to remove the full stack"
        );
        Assert.That(!playerInventory.RemoveItem(scroll, 1) && changes == 2, "absent item reported removal");
        scroll = Item("scroll", 1, "$ammo_spells");
        book.GetAllItems().Add(scroll);
        changes = 0;
        Assert.That(
            playerInventory.RemoveItem(scroll, 1) && !book.GetAllItems().Contains(scroll) && changes == 1,
            "exact full-stack removal failed"
        );
    }

    [Test]
    [ClientOnly]
    public void ScopesCompositeQueriesToSpellAmmo()
    {
        InstallWithActors();
        ItemDrop.ItemData scroll = Item("scroll", 10, "$ammo_spells");
        scroll.m_dropPrefab = prefab;
        ItemDrop.ItemData later = Item("later", 10, "$ammo_spells");
        later.m_gridPos = new Vector2i(3, 0);
        later.m_dropPrefab = prefab;
        ItemDrop.ItemData arrow = Item("arrow", 5, "$ammo_arrows");
        book!.GetAllItems().Add(later);
        book.GetAllItems().Add(scroll);
        playerInventory.GetAllItems().Add(arrow);
        Assert.That(
            !chest.ContainsItem(scroll) && chest.GetAmmoItem("$ammo_spells") == null,
            "book leaked into a foreign inventory"
        );
        Assert.That(
            playerInventory.ContainsItem(scroll) && !playerInventory.GetAllItems().Contains(scroll),
            "player composite query lost book ammo"
        );
        Assert.That(
            ReferenceEquals(playerInventory.GetAmmoItem("$ammo_spells", "BMR_TestScroll"), scroll)
                && playerInventory.GetAmmoItem("$ammo_spells", "wrong") == null,
            "spell prefab matching changed"
        );
        Assert.That(
            ReferenceEquals(playerInventory.GetAmmoItem("$ammo_spells"), scroll),
            "spell selection did not preserve book grid order"
        );
        Assert.That(
            ReferenceEquals(playerInventory.GetAmmoItem("$ammo_arrows"), arrow),
            "ordinary ammo query was overwritten"
        );
    }

    [Test]
    [ClientOnly]
    public void LeavesNoBookAndNonSpellWeaponNative()
    {
        InstallWithActors();
        ItemDrop.ItemData scroll = Item("scroll", 2, "$ammo_spells");
        ItemDrop.ItemData arrow = Item("arrow", 2, "$ammo_arrows");
        book!.GetAllItems().Add(scroll);
        playerInventory.GetAllItems().Add(arrow);
        Inventory saved = book!;
        book = null;
        Assert.That(
            !playerInventory.ContainsItem(scroll) && playerInventory.GetAmmoItem("$ammo_spells") == null,
            "no-book query changed"
        );
        book = saved;
        weapon.m_shared.m_ammoType = "$ammo_arrows";
        Assert.That(
            !playerInventory.ContainsItem(scroll)
                && ReferenceEquals(playerInventory.GetAmmoItem("$ammo_arrows"), arrow),
            "non-spell weapon query changed"
        );
        Assert.That(
            !playerInventory.RemoveItem(scroll, 1) && scroll.m_stack == 2,
            "non-spell weapon removed book ammo"
        );
    }

    [Test]
    [ClientOnly]
    public void LeavesQueriesNativeWithoutLocalPlayer()
    {
        InstallWithActors();
        ItemDrop.ItemData scroll = Item("scroll", 2, "$ammo_spells");
        ItemDrop.ItemData arrow = Item("arrow", 2, "$ammo_arrows");
        book!.GetAllItems().Add(scroll);
        playerInventory.GetAllItems().Add(arrow);
        Player.m_localPlayer = null;
        Assert.That(
            !playerInventory.ContainsItem(scroll) && playerInventory.GetAmmoItem("$ammo_spells") == null,
            "book ammo leaked without a local player"
        );
        Assert.That(
            ReferenceEquals(playerInventory.GetAmmoItem("$ammo_arrows"), arrow)
                && !playerInventory.RemoveItem(scroll, 1)
                && scroll.m_stack == 2,
            "no-player behavior changed"
        );
    }

    [Test]
    [ClientOnly]
    public void ResetRestoresMagicRevampBehavior()
    {
        InstallWithActors();
        MagicRevampInventoryPatch.Group.Reset();
        ItemDrop.ItemData stone = Item("stone", 2, "");
        chest.GetAllItems().Add(stone);
        Assert.That(
            !MagicRevampInventoryPatch.Group.Enabled
                && MagicRevampInventoryPatch.EquippedBook(Player.m_localPlayer) == null
                && chest.RemoveItem(stone, 1)
                && !chest.GetAllItems().Contains(stone),
            "MagicRevamp postfix was not restored"
        );
    }

    private void RequireMods()
    {
        if (magic == null)
            Assert.Ignore("MagicRevamp.dll or Backpacks.dll is not installed in PROFILE_PATH.");
    }

    private void InstallMagicRevampPostfixes()
    {
        RequireMods();
        magicRevamp.Patch(Contains, postfix: new HarmonyMethod(magicRevampContains));
        magicRevamp.Patch(Ammo, postfix: new HarmonyMethod(magicRevampAmmo));
        magicRevamp.Patch(Remove, postfix: new HarmonyMethod(magicRevampRemove));
    }

    private void InstallWithActors()
    {
        InstallMagicRevampPostfixes();
        MagicRevampInventoryPatch.Prepare(magic, backpacks);
        MagicRevampInventoryPatch.Verify();
        Assert.That(
            MagicRevampInventoryPatch.Group.Enabled && Errors.Count == 0,
            "exact MagicRevamp hooks did not verify"
        );
        Player player = native.Fake<Player>();
        prefab = native.Fake<GameObject>();
        Player.m_localPlayer = player;
        playerInventory = NewInventory("player", 8);
        chest = NewInventory("chest", 4);
        AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(player, playerInventory);
        weapon = Item("weapon", 1, "$ammo_spells");
        book = NewInventory("book", 6);
        changes = 0;
        book.m_onChanged += () => changes++;
    }

    private static Inventory NewInventory(string name, int width) => new Inventory(name, null, width, 1);

    private static ItemDrop.ItemData Item(string name, int stack, string ammo) =>
        new ItemDrop.ItemData
        {
            m_stack = stack,
            m_shared = new ItemDrop.ItemData.SharedData
            {
                m_name = name,
                m_ammoType = ammo,
                m_maxStackSize = 100,
                m_itemType = ItemDrop.ItemData.ItemType.Ammo,
            },
        };

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(MagicRevampInventoryTests), name));

    private static bool Book(ref Inventory? __result)
    {
        __result = book;
        return false;
    }

    private static bool Weapon(ref ItemDrop.ItemData __result)
    {
        __result = weapon;
        return false;
    }

    private static bool Name(ref string __result)
    {
        __result = "BMR_TestScroll";
        return false;
    }

    private static bool Skip() => false;

    private static IEnumerable<CodeInstruction> RejectOnce(IEnumerable<CodeInstruction> instructions)
    {
        if (throwOnRepatch)
        {
            throwOnRepatch = false;
            throw new InvalidOperationException("fixture rejects the second replacement");
        }

        return instructions;
    }
}
