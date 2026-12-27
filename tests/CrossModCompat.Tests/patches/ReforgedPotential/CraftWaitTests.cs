using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using TMPro;
using Object = UnityEngine.Object;

[TestFixture]
public sealed class CraftWaitTests
{
    private const string Impact = "MidnightsFX.ImpactfulSkills";
    private const string Owner = "CrossModCompat.Crafting.ReforgedPotential";
    private const string Fixture = "CrossModCompat.Tests.Reforged";
    private const string Other = "CrossModCompat.Tests.Reforged.Other";
    private static readonly MethodInfo Craft = AccessTools.Method(typeof(InventoryGui), "DoCrafting");
    private static readonly Dictionary<Object, string> Names = new Dictionary<Object, string>(new Identity());
    private static readonly Dictionary<FieldInfo, object?> Saved = [];
    private static readonly List<string> Errors = [];
    private static Type plugin = null!;
    private static Type val = null!;
    private static MethodInfo? reforgedCraft;
    private static MethodInfo? odds;
    private static MethodInfo? restore;
    private static ConfigFile config = null!;
    private static Player player = null!;
    private static InventoryGui gui = null!;
    private static CraftingStation station = null!;
    private static ItemDrop idol = null!;
    private static Recipe recipe = null!;
    private static ItemDrop.ItemData upgrade = null!;
    private static Inventory inventory = null!;
    private static bool deferred;
    private static int vanillaCalls;
    private static int reforgedCalls;
    private static int checkpoints;
    private static float seenUpgrade;
    private static float seenBreak;
    private static string description = "";

    private Assembly? reforged;
    private Assembly? impact;
    private Harmony? fixture;
    private LogScope? logScope;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        logScope = LogScope.Capture(error: Errors.Add);
        string path = Path.Combine(Program.Profile, "BepInEx/plugins/Akuichi-ReforgedPotential/ReforgedPotential.dll");

        if (!File.Exists(path))
            return;

        reforged = Assembly.LoadFrom(path);

        string skillsPath = Path.Combine(
            Program.Profile,
            "BepInEx/plugins/MidnightMods-ImpactfulSkills/ImpactfulSkills.dll"
        );

        if (!File.Exists(skillsPath))
            return;

        impact = Assembly.LoadFrom(skillsPath);

        if (Program.IsServer)
            return;

        AccessTools
            .Method(typeof(BepInEx.Paths), "SetExecutablePath")
            .Invoke(
                null,
                [
                    typeof(CraftWaitTests).Assembly.Location,
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/BepInEx"),
                    Program.Managed,
                    new[] { Path.Combine(Program.Profile, "BepInEx/core") },
                ]
            );

        config = new ConfigFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/reforged.cfg"), false)
        {
            SaveOnConfigSet = false,
        };

        plugin = reforged.GetType("ReforgedPotential.ReforgedPotential", true)!;
        val = impact.GetType("ImpactfulSkills.ValConfig", true)!;
        Type refinement = impact.GetType("ImpactfulSkills.patches.ForgingRefinement", true)!;
        reforgedCraft = AccessTools.Method(
            reforged.GetType(plugin.FullName + "+InventoryGuiPatch", true),
            "DoCraftingPrefix"
        );
        odds = AccessTools.Method(impact.GetType(refinement.FullName + "+RefinementChancePatch", true), "Prefix");
        restore = AccessTools.Method(odds.DeclaringType, "Finalizer");
        Configure(impact);
        fixture = new Harmony(Fixture);
        InstallFixtureHooks(fixture, impact);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        CraftWaitPatch.Group.Reset();
        new Harmony(Fixture).UnpatchSelf();
        new Harmony(Other).UnpatchSelf();

        if (reforgedCraft != null)
            new Harmony(Mods.ReforgedPotential).Unpatch(Craft, reforgedCraft);

        if (odds != null)
        {
            new Harmony(Impact).Unpatch(Craft, odds);
            new Harmony(Impact).Unpatch(Craft, restore);
        }

        foreach (KeyValuePair<FieldInfo, object?> saved in Saved)
            saved.Key.SetValue(null, saved.Value);

        Saved.Clear();
        Names.Clear();
        Player.m_localPlayer = null;
        logScope?.Dispose();
        logScope = null;
    }

    [SetUp]
    public void SetUp()
    {
        Errors.Clear();
        CraftWaitPatch.Group.Reset();

        if (Program.IsServer || reforged == null || reforgedCraft == null)
            return;

        new Harmony(Other).UnpatchSelf();
        new Harmony(Mods.ReforgedPotential).Unpatch(Craft, reforgedCraft);
        new Harmony(Mods.ReforgedPotential).Patch(Craft, prefix: new HarmonyMethod(reforgedCraft));
        deferred = false;
        vanillaCalls = 0;
        reforgedCalls = 0;
        checkpoints = 0;
        seenUpgrade = 0f;
        seenBreak = 0f;
        Setup();
    }

    [Test]
    [ServerOnly]
    public void DedicatedRoleInstallsNoCraftingHook()
    {
        Assembly assembly = RequireReforged();
        CraftWaitPatch.Prepare(assembly);
        CraftWaitPatch.Verify();
        ForgeOddsPatch.Prepare(assembly, impact);
        ForgeOddsPatch.Verify();
        Assert.That(
            !Installed() && !ForgeOddsPatch.Group.Installed && Errors.Count == 0,
            "dedicated role stays inactive"
        );
    }

    [Test, ClientOnly]
    public void ForgeOddsNeedsBothMods()
    {
        ForgeOddsPatch.Prepare(null, typeof(Plugin).Assembly);
        ForgeOddsPatch.Prepare(typeof(Plugin).Assembly, null);
        ForgeOddsPatch.Verify();
        Assert.That(ForgeOddsPatch.Group.Installed, Is.False);
    }

    [Test]
    [ClientOnly]
    public void ReplacementRunsUpgradeOnceAndSuppressesNativeBody()
    {
        (Assembly assembly, Harmony harmony, MethodInfo craftPrefix) = RequireClient();
        CraftWaitPatch.Prepare(assembly);
        CraftWaitPatch.Verify();
        Assert.That(Errors.Count == 0, string.Join("\n", Errors));
        harmony.Patch(craftPrefix, prefix: Hook(nameof(CountReforged)));

        try
        {
            Craft.Invoke(gui, [player]);
            Assert.That(
                reforgedCalls == 1 && vanillaCalls == 0,
                "ReforgedPotential runs once and suppresses the native body"
            );
        }
        finally
        {
            harmony.Unpatch(craftPrefix, AccessTools.Method(typeof(CraftWaitTests), nameof(CountReforged)));
        }
    }

    [Test]
    [ClientOnly]
    public void DeferredCraftPreservesUpgradeItem()
    {
        InstallCraftWait();
        deferred = true;

        try
        {
            Craft.Invoke(gui, [player]);
            Assert.That(
                inventory.ContainsItem(upgrade) && checkpoints == 0 && vanillaCalls == 0,
                "deferral blocks both native and real ReforgedPotential mutation"
            );
        }
        finally
        {
            deferred = false;
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    [ClientOnly]
    public void OnlyPaidUpgradesReachReforgedPotential(bool paid)
    {
        (_, _, MethodInfo craftPrefix) = RequireClient();
        InstallCraftWait();
        var paying = new Harmony(Other);
        paying.Patch(AccessTools.Method(typeof(Player), "NoCostCheat"), postfix: Hook(nameof(NotFree)));
        paying.Patch(
            AccessTools.Method(typeof(ZoneSystem), "GetGlobalKey", [typeof(GlobalKeys)]),
            prefix: Hook(nameof(No))
        );
        paying.Patch(craftPrefix, prefix: Hook(nameof(CountReforged)));
        Set(typeof(ZoneSystem), "s_instance", FormatterServices.GetUninitializedObject(typeof(ZoneSystem)));
        AccessTools.Field(typeof(Player), "m_currentStation").SetValue(player, station);

        if (paid)
            inventory.GetAllItems().Add(new ItemDrop.ItemData { m_stack = 99, m_shared = idol.m_itemData.m_shared });

        Craft.Invoke(gui, [player]);
        Assert.That(
            (reforgedCalls, vanillaCalls),
            Is.EqualTo(paid ? (1, 0) : (0, 1)),
            "without the idols the game has to turn the upgrade down"
        );
    }

    [Test]
    [ClientOnly]
    public void KeepsImpactfulSkillsOddsOverrideAheadOfUpgrade()
    {
        (_, Harmony harmony, MethodInfo craftPrefix) = RequireClient();

        if (odds == null || restore == null)
            Assert.Ignore("ImpactfulSkills.dll is not installed in PROFILE_PATH.");

        InstallCraftWait();

        // Registered after our wrapper since ImpactfulSkills
        // only orders against ReforgedPotential's Harmony ID
        new Harmony(Impact).Patch(
            Craft,
            prefix: new HarmonyMethod(odds!) { before = [Mods.ReforgedPotential] },
            finalizer: new HarmonyMethod(restore!)
        );
        harmony.Patch(craftPrefix, prefix: Hook(nameof(Observe)));

        try
        {
            Craft.Invoke(gui, [player]);
            // ImpactfulSkills EffectiveChances math: success 0.65 + 0.5*0.2, break min(0.25, 0.25)*(1-0.5)
            Near(seenUpgrade, 0.75f);
            Near(seenBreak, 0.125f / 0.25f);
            Near(Entry("UpgradeChance").Value, 0.23f);
            Near(Entry("BreakChance").Value, 0.17f);
        }
        finally
        {
            harmony.Unpatch(craftPrefix, AccessTools.Method(typeof(CraftWaitTests), nameof(Observe)));
            new Harmony(Impact).Unpatch(Craft, odds);
            new Harmony(Impact).Unpatch(Craft, restore);
        }
    }

    [Test]
    [ClientOnly]
    public void RejectsAmbiguousReforgedPotentialRegistrationAndRetainsIt()
    {
        (Assembly assembly, _, MethodInfo craftPrefix) = RequireClient();
        CraftWaitPatch.Group.Reset();
        new Harmony(Mods.ReforgedPotential).Unpatch(Craft, craftPrefix);
        new Harmony(Mods.ReforgedPotential).Patch(Craft, prefix: new HarmonyMethod(craftPrefix));
        var other = new Harmony(Other);

        try
        {
            other.Patch(Craft, prefix: new HarmonyMethod(craftPrefix));
            Errors.Clear();
            CraftWaitPatch.Prepare(assembly);
            CraftWaitPatch.Verify();
            Assert.That(
                Errors.Exists(e => e.Contains("NOT APPLIED")),
                "a second registration of ReforgedPotential's prefix rejects installation"
            );

            Patch[] prefixes = Harmony.GetPatchInfo(Craft).Prefixes.Where(p => p.PatchMethod == craftPrefix).ToArray();

            Assert.That(
                prefixes.Length == 2 && Array.Exists(prefixes, p => p.owner == Mods.ReforgedPotential) && !Installed(),
                "both ReforgedPotential registrations remain and no replacement is added"
            );
        }
        finally
        {
            other.UnpatchSelf();
        }
    }

    [TestCase(false), TestCase(true), ClientOnly]
    public void ForgeShowsOneSetOfOddsAndKeepsRefunds(bool impactFirst)
    {
        (Assembly assembly, _, _) = RequireClient();
        MethodInfo update = AccessTools.Method(typeof(InventoryGui), "UpdateRecipe");

        Type refinement = val.Assembly.GetType(
            "ImpactfulSkills.patches.ForgingRefinement+RefinementChanceDisplayPatch",
            true
        )!;

        MethodInfo skillPreview = AccessTools.Method(refinement, "Postfix");
        MethodInfo forgePreview = AccessTools.Method(reforgedCraft!.DeclaringType, "UpdateRecipePostfix");
        var skill = new Harmony(Impact);
        var forge = new Harmony(Mods.ReforgedPotential);
        var stubs = new Harmony(Other);
        Bind(plugin, "UseCustomChances", false);
        Bind(plugin, "ConsumeIdolsOnlyOnFailure", false);
        Bind(plugin, "RefundIdolsOnSuccess", true);
        Bind(plugin, "RefundIdolsOnBreak", false);
        var forging = (ConfigEntry<bool>)AccessTools.Field(val, "EnableForging").GetValue(null);
        var bonus = (ConfigEntry<bool>)AccessTools.Field(val, "EnableRefinementBonus").GetValue(null);
        var custom = (ConfigEntry<bool>)AccessTools.Field(plugin, "UseCustomChances").GetValue(null);
        var protect = (ConfigEntry<bool>)AccessTools.Field(plugin, "ConsumeIdolsOnlyOnFailure").GetValue(null);
        var refund = (ConfigEntry<bool>)AccessTools.Field(plugin, "RefundIdolsOnSuccess").GetValue(null);
        Type helper = assembly.GetType(plugin.FullName + "+UpgradeHelper", true)!;
        FieldInfo selection = AccessTools.Field(typeof(InventoryGui), "m_selectedRecipe");
        selection.SetValue(gui, Activator.CreateInstance(selection.FieldType, [recipe, upgrade, null, true]));
        mono_add_internal_call(
            "Unity.Profiling.LowLevel.Unsafe.ProfilerUnsafeUtility::CreateMarker_Injected",
            Marshal.GetFunctionPointerForDelegate(marker)
        );
        gui.m_recipeDecription = Fake<TextMeshProUGUI>("description");

        try
        {
            stubs.Patch(update, prefix: Hook(nameof(Skip)));
            stubs.Patch(AccessTools.PropertyGetter(typeof(TMP_Text), "text"), prefix: Hook(nameof(ReadDescription)));
            stubs.Patch(AccessTools.PropertySetter(typeof(TMP_Text), "text"), prefix: Hook(nameof(WriteDescription)));
            stubs.Patch(skillPreview, transpiler: Hook(nameof(OfflineTranslations)));

            if (impactFirst)
                skill.Patch(update, postfix: new HarmonyMethod(skillPreview));

            forge.Patch(update, postfix: new HarmonyMethod(forgePreview));

            if (!impactFirst)
                skill.Patch(update, postfix: new HarmonyMethod(skillPreview));

            void Refresh()
            {
                description = "gear";
                update.Invoke(gui, [player, 0f]);
                Assert.That(description, Does.EndWith("gear"));
                Assert.That(description.Contains("Idols will be refunded on success"), Is.EqualTo(refund.Value));
            }

            Refresh();
            Assert.That(description, Does.Contain("Success 75%").And.Contain("Upgrade Chance: <color=orange>23%"));

            ForgeOddsPatch.Prepare(assembly, val.Assembly);
            ForgeOddsPatch.Verify();
            ForgeOddsPatch.Verify();
            Assert.That(ForgeOddsPatch.Group.Enabled, Is.True, string.Join("\n", Errors));
            Refresh();
            Assert.That(
                description,
                Does.Contain("Success 75%").And.Contain("Break 12.5%").And.Not.Contain("Upgrade Chance")
            );
            Assert.That(description, Does.Contain("Materials returned"));
            Near(Entry("UpgradeChance").Value, 0.23f);
            Near(Entry("BreakChance").Value, 0.17f);

            refund.Value = false;
            Refresh();
            Assert.That(
                description,
                Does.StartWith("<color=orange>Success 75%").And.EndWith("Materials returned: 52.5%\n\ngear")
            );
            refund.Value = true;

            bonus.Value = false;
            Refresh();
            Assert.That(
                description,
                Does.Contain("Success 23%").And.Contain("Break 13.1%").And.Not.Contain("Upgrade Chance")
            );
            bonus.Value = true;

            upgrade.m_quality = 1;
            Refresh();
            Assert.That(description, Does.Contain("75%").And.Contain("12.5%").And.Not.Contain("Downgrade"));
            upgrade.m_quality = 4;

            protect.Value = true;
            Refresh();
            Assert.That(
                description,
                Does.Contain("75%").And.Contain("No levels will be lost").And.Not.Contain("Downgrade")
            );
            protect.Value = false;

            AccessTools.Method(helper, "LoadChanceConfiguration").Invoke(null, ["lvl: 4,upgrade: 0.8,break: 0.1"]);
            custom.Value = true;
            Refresh();
            Assert.That(description, Does.Contain("Upgrade Chance: <color=orange>80%").And.Not.Contain("Success"));
            Assert.That(description, Does.Contain("Materials returned"));
            custom.Value = false;
            forging.Value = false;
            Refresh();
            Assert.That(description, Does.Contain("Upgrade Chance: <color=orange>23%").And.Not.Contain("Success"));

            forging.Value = true;
            recipe.m_resources[0].m_upgraderResource = false;
            Refresh();
            Assert.That(description, Does.Contain("Upgrade Chance: <color=orange>23%").And.Not.Contain("Success"));
            recipe.m_resources[0].m_upgraderResource = true;

            stubs.Patch(
                skillPreview,
                transpiler: new HarmonyMethod(AccessTools.Method(typeof(CraftWaitTests), nameof(ChangeOddsLayout)))
                {
                    priority = Priority.First,
                }
            );

            Refresh();
            Assert.That(ForgeOddsPatch.Group.Lost, Is.True);
            Assert.That(description, Does.Contain("Success 75%").And.Contain("Upgrade Chance: <color=orange>23%"));
        }
        finally
        {
            ForgeOddsPatch.Group.Reset();
            forging.Value = bonus.Value = refund.Value = true;
            protect.Value = custom.Value = false;
            AccessTools.Method(helper, "LoadChanceConfiguration").Invoke(null, ["lvl: 1,upgrade: 0.23,break: 0.17"]);
            forge.Unpatch(update, forgePreview);
            skill.Unpatch(update, skillPreview);
            stubs.UnpatchSelf();
        }
    }

    private static IEnumerable<CodeInstruction> ChangeOddsLayout(IEnumerable<CodeInstruction> instructions)
    {
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.Is(OpCodes.Ldstr, "<color=orange>"))
                instruction.operand = "<color=yellow>";

            yield return instruction;
        }
    }

    private static readonly MarkerStub marker = (_, _, _, _) => IntPtr.Zero;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr MarkerStub(IntPtr name, ushort category, int flags, int metadata);

    [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_add_internal_call(string name, IntPtr method);

    private static bool ReadDescription(ref string __result)
    {
        __result = description;
        return false;
    }

    private static bool WriteDescription(string __0)
    {
        description = __0;
        return false;
    }

    private static IEnumerable<CodeInstruction> OfflineTranslations(IEnumerable<CodeInstruction> instructions)
    {
        foreach (CodeInstruction instruction in instructions)
        {
            if (
                instruction.operand is MethodInfo method
                && method.DeclaringType?.FullName == "Jotunn.Managers.LocalizationManager"
            )
            {
                if (method.Name == "get_Instance")
                    yield return new CodeInstruction(OpCodes.Nop).MoveLabelsFrom(instruction);
                else
                    yield return new CodeInstruction(
                        OpCodes.Call,
                        AccessTools.Method(typeof(CraftWaitTests), nameof(Translate))
                    );
            }
            else
                yield return instruction;
        }
    }

    private static string Translate(string key) =>
        key == "$forging_refine_chances" ? "Success {0}%  Downgrade {1}%  Break {2}%" : "Materials returned: {0}%";

    [Test]
    [ClientOnly]
    public void RejectsUnauditedReforgedPotentialBuildBeforeAddingHooks()
    {
        _ = RequireReforged();

        try
        {
            CraftWaitPatch.Prepare(typeof(Plugin).Assembly);
            throw new Exception("wrong ReforgedPotential build was accepted");
        }
        catch (NotSupportedException) { }

        Assert.That(!Installed(), "rejection leaves no integration hook");
    }

    private Assembly RequireReforged()
    {
        if (reforged == null)
            Assert.Ignore("ReforgedPotential.dll is not installed in PROFILE_PATH.");

        return reforged!;
    }

    private (Assembly Assembly, Harmony Harmony, MethodInfo CraftPrefix) RequireClient()
    {
        if (reforged == null || fixture == null || reforgedCraft == null)
            Assert.Ignore("ReforgedPotential.dll or ImpactfulSkills.dll is not installed in PROFILE_PATH.");

        return (reforged!, fixture!, reforgedCraft!);
    }

    private void InstallCraftWait()
    {
        Assembly assembly = RequireReforged();
        CraftWaitPatch.Prepare(assembly);
        CraftWaitPatch.Verify();
        Assert.That(Errors.Count == 0, string.Join("\n", Errors));
    }

    private static void InstallFixtureHooks(Harmony fixture, Assembly impact)
    {
        foreach (
            Type logger in new[]
            {
                Assembly.Load("Jotunn").GetType("Jotunn.Logger", true)!,
                impact.GetType("ImpactfulSkills.Logger", true)!,
            }
        )
        {
            foreach (
                MethodInfo log in logger
                    .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(m => m.Name.StartsWith("Log"))
            )
            {
                fixture.Patch(log, prefix: Hook(nameof(Skip)));
            }
        }

        fixture.Patch(AccessTools.Method(typeof(Player), "GetCurrentCraftingStation"), prefix: Hook(nameof(Station)));
        fixture.Patch(AccessTools.Method(typeof(Character), "GetSkillLevel"), prefix: Hook(nameof(Level)));
        fixture.Patch(AccessTools.Method(typeof(Player), "GetSkillFactor"), prefix: Hook(nameof(Factor)));
        fixture.Patch(AccessTools.Method(typeof(Recipe), "GetAmount"), prefix: Hook(nameof(Amount)));
        fixture.Patch(AccessTools.Method(typeof(Humanoid), "UnequipItem"), prefix: Hook(nameof(Skip)));
        fixture.Patch(AccessTools.Method(typeof(Player), "NoCostCheat"), prefix: Hook(nameof(NoCost)));
        fixture.Patch(AccessTools.Method(typeof(Player), "GetPlayerID"), prefix: Hook(nameof(Checkpoint)));
        fixture.Patch(AccessTools.PropertyGetter(typeof(Object), "name"), prefix: Hook(nameof(Name)));
        fixture.Patch(
            Craft,
            prefix: new HarmonyMethod(AccessTools.Method(typeof(CraftWaitTests), nameof(Defer)))
            {
                priority = Priority.First + 100,
            },
            transpiler: Hook(nameof(CraftBody))
        );
    }

    private static void Configure(Assembly impact)
    {
        Bind(plugin, "EnableDebugLogging", false);

        foreach ((string name, float value) in new[] { ("UpgradeChance", 0.23f), ("BreakChance", 0.17f) })
            Bind(plugin, name, value);

        foreach (
            (string name, bool value) in new[]
            {
                ("EnableForging", true),
                ("EnableRefinementBonus", true),
                ("EnableRefinementDecay", false),
                ("ForgingBonusesPastLevel100", false),
            }
        )
        {
            Bind(val, name, value);
        }

        Bind(val, "RefinementBonusLevel", 0);
        Bind(val, "RefineSuccessChanceBonus", 0.2f);
        Bind(val, "RefineBreakRefundBonus", 0.35f);
        Bind(val, "RefineBreakChanceReduction", 1f);
        Set(impact.GetType("ImpactfulSkills.compatibility.Modcheck", true)!, "IsReforgedPotentialEnabled", true);
    }

    private static void Setup()
    {
        Names.Clear();
        player = Fake<Player>("player");
        Player.m_localPlayer = player;
        station = Fake<CraftingStation>("station");
        station.m_upgrader = true;
        gui = Fake<InventoryGui>("gui");
        inventory = (Inventory)FormatterServices.GetUninitializedObject(typeof(Inventory));
        AccessTools.Field(typeof(Inventory), "m_inventory").SetValue(inventory, new List<ItemDrop.ItemData>());
        AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(player, inventory);

        upgrade = new ItemDrop.ItemData
        {
            m_quality = 4,
            m_stack = 1,
            m_shared = new ItemDrop.ItemData.SharedData { m_name = "gear", m_maxStackSize = 1 },
        };

        inventory.GetAllItems().Add(upgrade);
        ItemDrop output = Fake<ItemDrop>("gear");
        output.m_itemData = upgrade;
        idol = Fake<ItemDrop>("Upgrader0Weapon");

        idol.m_itemData = new ItemDrop.ItemData
        {
            m_shared = new ItemDrop.ItemData.SharedData
            {
                m_name = "idol",
                m_upgradeChance = 0.65f,
                m_breakChance = 0.25f,
                m_breakReturnIngreientsAmount = 0.35f,
            },
        };

        recipe = Fake<Recipe>("recipe");
        recipe.m_item = output;
        recipe.m_resources =
        [
            new Piece.Requirement
            {
                m_resItem = idol,
                m_upgraderResource = true,
                m_amount = 7,
                m_amountPerLevel = 2,
            },
        ];
        AccessTools.Field(typeof(InventoryGui), "m_craftUpgradeItem").SetValue(gui, upgrade);
        AccessTools.Field(typeof(InventoryGui), "m_craftRecipe").SetValue(gui, recipe);
    }

    private static void Set(Type type, string name, object value)
    {
        FieldInfo field = AccessTools.Field(type, name);
        if (!Saved.ContainsKey(field))
            Saved[field] = field.GetValue(null);

        field.SetValue(null, value);
    }

    private static void Bind<T>(Type type, string name, T value) =>
        Set(type, name, config.Bind(type.FullName!, name, value));

    private static ConfigEntry<float> Entry(string name) =>
        (ConfigEntry<float>)AccessTools.Field(plugin, name).GetValue(null);

    private static bool Installed() => Harmony.GetPatchInfo(Craft)?.Owners.Contains(Owner) == true;

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(CraftWaitTests), name));

    private static T Fake<T>(string name)
        where T : Object
    {
        var instance = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(instance, new IntPtr(1));
        Names[instance] = name;
        return instance;
    }

    private sealed class Identity : IEqualityComparer<Object>
    {
        public bool Equals(Object? first, Object? second) => ReferenceEquals(first, second);

        public int GetHashCode(Object value) => RuntimeHelpers.GetHashCode(value);
    }

    private static void Near(float actual, float expected) =>
        Assert.That(Math.Abs(actual - expected) < 0.0001f, $"expected {expected}, got {actual}");

    private static bool Skip() => false;

    private static bool No(ref bool __result) => __result = false;

    private static void NotFree(ref bool __result) => __result = false;

    private static bool Defer() => !deferred;

    private static bool CountReforged(ref bool __result)
    {
        reforgedCalls++;
        __result = false;
        return false;
    }

    private static bool Observe(ref bool __result)
    {
        seenUpgrade = Entry("UpgradeChance").Value;
        seenBreak = Entry("BreakChance").Value;
        __result = false;
        return false;
    }

    private static void NativeCraft()
    {
        vanillaCalls++;
    }

    private static IEnumerable<CodeInstruction> CraftBody(IEnumerable<CodeInstruction> _) =>
        new[]
        {
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(CraftWaitTests), nameof(NativeCraft))),
            new CodeInstruction(OpCodes.Ret),
        };

    private static bool Station(ref CraftingStation __result)
    {
        __result = station;
        return false;
    }

    private static bool Level(ref float __result)
    {
        __result = 50f;
        return false;
    }

    private static bool Factor(ref float __result)
    {
        __result = 0.5f;
        return false;
    }

    private static bool Amount(ref int __result)
    {
        __result = 1;
        return false;
    }

    private static bool NoCost(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool Checkpoint()
    {
        checkpoints++;
        throw new Exception("Unexpected ReforgedPotential mutation after deferral.");
    }

    private static bool Name(Object __instance, ref string __result)
    {
        __result = Names[__instance];
        return false;
    }
}
