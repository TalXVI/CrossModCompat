using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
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
    private static IntPtr nativeId;
    private static IntPtr prefabId;
    private static int changes;

    private InventoryLab? lab;
    private InventoryCases? cases;
    private LogScope? logScope;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string plugins = Path.Combine(Program.Profile, "BepInEx/plugins");
        string[] magicFiles = Directory.GetFiles(plugins, "MagicRevamp.dll", SearchOption.AllDirectories);
        string[] backpackFiles = Directory.GetFiles(plugins, "Backpacks.dll", SearchOption.AllDirectories);

        if (magicFiles.Length == 0 || backpackFiles.Length == 0)
            return;

        lab = new InventoryLab(magicFiles.Single(), backpackFiles.Single());

        if (Program.IsServer)
            return;

        logScope = LogScope.Capture(error: Errors.Add);
        cases = new InventoryCases(lab);
        nativeId = Marshal.AllocHGlobal(sizeof(long));
        prefabId = Marshal.AllocHGlobal(sizeof(long));
        Marshal.WriteInt32(nativeId, 1);
        Marshal.WriteInt32(prefabId, 2);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        logScope?.Dispose();
        logScope = null;
        MagicRevampInventoryPatch.Group.Reset();
        new Harmony(Other).UnpatchSelf();
        new Harmony(Fixture).UnpatchSelf();
        new Harmony(Mods.MagicRevamp).UnpatchSelf();
        Player.m_localPlayer = null;
        book = null;
        Errors.Clear();

        if (nativeId != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(nativeId);
            nativeId = IntPtr.Zero;
        }

        if (prefabId != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(prefabId);
            prefabId = IntPtr.Zero;
        }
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
    public void InactiveWhenOptionalModsAbsent()
    {
        MagicRevampInventoryPatch.Group.Reset();
        MagicRevampInventoryPatch.Prepare(null, null);
        MagicRevampInventoryPatch.Verify();
        Assert.That(
            !MagicRevampInventoryPatch.Group.Enabled && !Harmony.HasAnyPatches(MagicRevampInventoryPatch.Group.Owner),
            "absent mods installed hooks"
        );
    }

    [Test]
    public void InactiveWhenEitherDependencyAbsent()
    {
        InventoryLab active = RequireLab();
        MagicRevampInventoryPatch.Prepare(active.magic, null);
        MagicRevampInventoryPatch.Verify();
        MagicRevampInventoryPatch.Prepare(null, active.backpacks);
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
        InventoryLab active = RequireLab();
        MagicRevampInventoryPatch.Prepare(active.magic, active.backpacks);
        MagicRevampInventoryPatch.Verify();
        Assert.That(
            !MagicRevampInventoryPatch.Group.Enabled && !Harmony.HasAnyPatches(MagicRevampInventoryPatch.Group.Owner),
            "server installed client inventory hooks"
        );
    }

    [Test]
    [ClientOnly]
    public void RejectsUnsupportedMagicRevampBuilds() => RequireCases().RejectsUnsupportedMagicRevampBuilds();

    [Test]
    [ClientOnly]
    public void RejectsMissingMagicRevampRegistrations() => RequireCases().RejectsMissingMagicRevampRegistrations();

    [Test]
    [ClientOnly]
    public void RejectsDuplicateMagicRevampHooks()
    {
        InventoryCases active = RequireCases();
        active.InstallMagicRevampPostfixes();
        active.RejectsDuplicateMagicRevampHooks();
    }

    [Test]
    [ClientOnly]
    public void RollsBackPartiallyInstalledGroup()
    {
        InventoryCases active = RequireCases();
        active.InstallMagicRevampPostfixes();
        active.RollsBackPartiallyInstalledGroup();
    }

    [Test]
    [ClientOnly]
    public void VerifiesExactMagicRevampHooks()
    {
        InventoryCases active = RequireCases();
        active.InstallMagicRevampPostfixes();
        active.VerifiesExactMagicRevampHooks();
    }

    [Test]
    [ClientOnly]
    public void RemovesDirectAndRedirectedBookStacksOnce() =>
        RunWithInstalledActors(
            (playerInventory, _, _, _) => cases!.RemovesDirectAndRedirectedBookStacksOnce(playerInventory)
        );

    [Test]
    [ClientOnly]
    public void LeavesOrdinaryAndFailedRemovalsNative() =>
        RunWithInstalledActors(
            (playerInventory, chest, _, _) => cases!.LeavesOrdinaryAndFailedRemovalsNative(playerInventory, chest)
        );

    [Test]
    [ClientOnly]
    public void PreservesNativeRemovalBoundaries() =>
        RunWithInstalledActors((playerInventory, _, _, _) => cases!.PreservesNativeRemovalBoundaries(playerInventory));

    [Test]
    [ClientOnly]
    public void ScopesCompositeQueriesToSpellAmmo() =>
        RunWithInstalledActors(
            (playerInventory, chest, _, prefab) =>
                cases!.ScopesCompositeQueriesToSpellAmmo(playerInventory, chest, prefab)
        );

    [Test]
    [ClientOnly]
    public void LeavesNoBookAndNonSpellWeaponNative() =>
        RunWithInstalledActors(
            (playerInventory, _, _, _) => cases!.LeavesNoBookAndNonSpellWeaponNative(playerInventory)
        );

    [Test]
    [ClientOnly]
    public void LeavesQueriesNativeWithoutLocalPlayer() =>
        RunWithInstalledActors(
            (playerInventory, _, player, _) => cases!.LeavesQueriesNativeWithoutLocalPlayer(playerInventory, player)
        );

    [Test]
    [ClientOnly]
    public void SurvivesLaterTargetRepatch() =>
        RunWithInstalledActors((playerInventory, _, _, _) => cases!.SurvivesLaterTargetRepatch(playerInventory));

    [Test]
    [ClientOnly]
    public void ResetRestoresMagicRevampBehavior() =>
        RunWithInstalledActors((_, chest, player, _) => cases!.ResetRestoresMagicRevampBehavior(chest, player));

    private InventoryLab RequireLab()
    {
        if (lab == null)
            Assert.Ignore("MagicRevamp.dll or Backpacks.dll is not installed in PROFILE_PATH.");

        return lab!;
    }

    private InventoryCases RequireCases()
    {
        if (cases == null)
            Assert.Ignore("MagicRevamp.dll or Backpacks.dll is not installed in PROFILE_PATH.");

        return cases!;
    }

    private void RunWithInstalledActors(Action<Inventory, Inventory, Player, GameObject> body)
    {
        InventoryLab activeLab = RequireLab();
        InventoryCases activeCases = RequireCases();
        activeCases.InstallMagicRevampPostfixes();
        MagicRevampInventoryPatch.Prepare(activeLab.magic, activeLab.backpacks);
        MagicRevampInventoryPatch.Verify();
        Assert.That(
            MagicRevampInventoryPatch.Group.Enabled && Errors.Count == 0,
            "exact MagicRevamp hooks did not verify"
        );
        Player player = Fake<Player>(nativeId);
        GameObject prefab = Fake<GameObject>(prefabId);
        Player.m_localPlayer = player;
        Inventory playerInventory = NewInventory("player", 8);
        Inventory chest = NewInventory("chest", 4);
        AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(player, playerInventory);
        weapon = Item("weapon", 1, "$ammo_spells");
        book = NewInventory("book", 6);
        changes = 0;
        book.m_onChanged += () => changes++;
        body(playerInventory, chest, player, prefab);
    }

    private sealed class InventoryLab
    {
        internal readonly Assembly magic;
        internal readonly Assembly backpacks;

        internal InventoryLab(string magicPath, string backpacksPath)
        {
            magic = Assembly.LoadFrom(magicPath);
            backpacks = Assembly.LoadFrom(backpacksPath);
        }
    }

    private sealed class InventoryCases
    {
        internal readonly InventoryLab outer;
        internal readonly MethodInfo magicRevampContains;
        internal readonly MethodInfo magicRevampAmmo;
        internal readonly MethodInfo magicRevampRemove;
        internal readonly Harmony environment;
        internal readonly Harmony magicRevamp;

        internal InventoryCases(InventoryLab outer)
        {
            this.outer = outer;
            Type inventoryPatch = outer.magic.GetType("MagicRevamp.Patches.InventoryPatch", true)!;
            magicRevampContains = AccessTools.Method(inventoryPatch, "ContainsItem_Postfix");
            magicRevampAmmo = AccessTools.Method(inventoryPatch, "GetAmmoItem_Postfix");
            magicRevampRemove = AccessTools.Method(inventoryPatch, "RemoveItem_Postfix");

            MethodInfo spellBook = AccessTools.Method(
                outer.magic.GetType("MagicRevamp.Functions.CycleSpells", true)!,
                "SpellBookContainer"
            );

            environment = new Harmony(Fixture);
            magicRevamp = new Harmony(Mods.MagicRevamp);
            environment.Patch(spellBook, prefix: Hook(nameof(Book)));
            environment.Patch(AccessTools.Method(typeof(Humanoid), "GetCurrentWeapon"), prefix: Hook(nameof(Weapon)));
            environment.Patch(
                AccessTools.PropertyGetter(typeof(UnityEngine.Object), "name"),
                prefix: Hook(nameof(Name))
            );
            environment.Patch(AccessTools.Method(typeof(ZLog), "Log", [typeof(object)]), prefix: Hook(nameof(Skip)));
        }

        internal void InstallMagicRevampPostfixes()
        {
            magicRevamp.Patch(Contains, postfix: new HarmonyMethod(magicRevampContains));
            magicRevamp.Patch(Ammo, postfix: new HarmonyMethod(magicRevampAmmo));
            magicRevamp.Patch(Remove, postfix: new HarmonyMethod(magicRevampRemove));
        }

        internal void RejectsUnsupportedMagicRevampBuilds()
        {
            foreach (bool badMagic in new[] { true, false })
            {
                bool rejected = false;
                try
                {
                    MagicRevampInventoryPatch.Prepare(
                        badMagic ? typeof(Plugin).Assembly : outer.magic,
                        badMagic ? outer.backpacks : typeof(Plugin).Assembly
                    );
                }
                catch (NotSupportedException)
                {
                    rejected = true;
                }

                Assert.That(
                    rejected
                        && !MagicRevampInventoryPatch.Group.Enabled
                        && !Harmony.HasAnyPatches(MagicRevampInventoryPatch.Group.Owner),
                    "unsupported MagicRevamp was accepted"
                );
            }
        }

        internal void RejectsMissingMagicRevampRegistrations()
        {
            Errors.Clear();
            MagicRevampInventoryPatch.Prepare(outer.magic, outer.backpacks);
            MagicRevampInventoryPatch.Verify();
            Assert.That(
                !MagicRevampInventoryPatch.Group.Enabled
                    && !Harmony.HasAnyPatches(MagicRevampInventoryPatch.Group.Owner)
                    && Errors.Exists(e => e.Contains("NOT APPLIED")),
                "missing MagicRevamp hooks were accepted"
            );
        }

        internal void RejectsDuplicateMagicRevampHooks()
        {
            var other = new Harmony(Other);

            Patch original = Harmony
                .GetPatchInfo(Contains)!
                .Postfixes.Single(p => p.owner == Mods.MagicRevamp && p.PatchMethod == magicRevampContains);

            try
            {
                other.Patch(Contains, postfix: new HarmonyMethod(magicRevampContains));
                Errors.Clear();
                MagicRevampInventoryPatch.Prepare(outer.magic, outer.backpacks);
                MagicRevampInventoryPatch.Verify();
                Assert.That(
                    !MagicRevampInventoryPatch.Group.Enabled
                        && !Harmony.HasAnyPatches(MagicRevampInventoryPatch.Group.Owner)
                        && Errors.Exists(e => e.Contains("NOT APPLIED")),
                    "duplicate MagicRevamp hook was accepted"
                );
            }
            finally
            {
                other.UnpatchSelf();
                Guard.Restore(Contains, original, HarmonyPatchType.Postfix);
            }
        }

        internal void RollsBackPartiallyInstalledGroup()
        {
            environment.Patch(magicRevampAmmo, transpiler: Hook(nameof(RejectOnce)));

            try
            {
                Errors.Clear();
                MagicRevampInventoryPatch.Prepare(outer.magic, outer.backpacks);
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

        internal void VerifiesExactMagicRevampHooks()
        {
            Errors.Clear();
            MagicRevampInventoryPatch.Prepare(outer.magic, outer.backpacks);
            Assert.That(!MagicRevampInventoryPatch.Group.Enabled, "group enabled before verification");
            MagicRevampInventoryPatch.Verify();
            Assert.That(
                MagicRevampInventoryPatch.Group.Enabled && Errors.Count == 0,
                "exact MagicRevamp hooks did not verify"
            );
            MagicRevampInventoryPatch.Prepare(outer.magic, outer.backpacks);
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

        internal void RemovesDirectAndRedirectedBookStacksOnce(Inventory playerInventory)
        {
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
            book.GetAllItems().Clear();
            changes = 0;
        }

        internal void LeavesOrdinaryAndFailedRemovalsNative(Inventory playerInventory, Inventory chest)
        {
            ItemDrop.ItemData stone = Item("stone", 2, "");
            ItemDrop.ItemData other = Item("stone", 2, "");
            ItemDrop.ItemData scroll = Item("scroll", 10, "$ammo_spells");
            playerInventory.GetAllItems().Add(stone);
            chest.GetAllItems().Add(other);
            book!.GetAllItems().Add(scroll);
            Assert.That(
                playerInventory.RemoveItem(stone, 1)
                    && stone.m_stack == 1
                    && playerInventory.GetAllItems().Contains(stone),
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
            playerInventory.GetAllItems().Clear();
            chest.GetAllItems().Clear();
            book.GetAllItems().Clear();
        }

        internal void PreservesNativeRemovalBoundaries(Inventory playerInventory)
        {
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
            changes = 0;
        }

        internal void ScopesCompositeQueriesToSpellAmmo(Inventory playerInventory, Inventory chest, GameObject prefab)
        {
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
            book.GetAllItems().Clear();
            playerInventory.GetAllItems().Clear();
        }

        internal void LeavesNoBookAndNonSpellWeaponNative(Inventory playerInventory)
        {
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
            weapon.m_shared.m_ammoType = "$ammo_spells";
            book.GetAllItems().Clear();
            playerInventory.GetAllItems().Clear();
        }

        internal void LeavesQueriesNativeWithoutLocalPlayer(Inventory playerInventory, Player player)
        {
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
            Player.m_localPlayer = player;
            book.GetAllItems().Clear();
            playerInventory.GetAllItems().Clear();
        }

        internal void SurvivesLaterTargetRepatch(Inventory playerInventory)
        {
            var other = new Harmony(Other);

            try
            {
                other.Patch(Remove, postfix: Hook(nameof(Noop)));
                ItemDrop.ItemData scroll = Item("scroll", 2, "$ammo_spells");
                book!.GetAllItems().Add(scroll);
                Assert.That(
                    MagicRevampInventoryPatch.Group.Enabled
                        && playerInventory.RemoveItem(scroll, 1)
                        && scroll.m_stack == 1,
                    "re-patch lost removal"
                );
                other.UnpatchSelf();
                Assert.That(
                    MagicRevampInventoryPatch.Group.Enabled
                        && playerInventory.RemoveItem(scroll, 1)
                        && !book.GetAllItems().Contains(scroll),
                    "unpatch lost removal"
                );
            }
            finally
            {
                other.UnpatchSelf();
            }
        }

        internal void ResetRestoresMagicRevampBehavior(Inventory chest, Player player)
        {
            MagicRevampInventoryPatch.Group.Reset();
            ItemDrop.ItemData stone = Item("stone", 2, "");
            chest.GetAllItems().Add(stone);
            Assert.That(
                !MagicRevampInventoryPatch.Group.Enabled
                    && MagicRevampInventoryPatch.EquippedBook(player) == null
                    && chest.RemoveItem(stone, 1)
                    && !chest.GetAllItems().Contains(stone),
                "MagicRevamp postfix was not restored"
            );
        }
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

    private static T Fake<T>(IntPtr id)
        where T : UnityEngine.Object
    {
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(value, id);
        return value;
    }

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

    private static void Noop() { }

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
