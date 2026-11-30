using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using AzuCraftyBoxes.IContainers;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
[ClientOnly]
public sealed class PipelineTests
{
    private PipelineLab lab = null!;
    private Assembly impactAssembly = null!;
    private Assembly craftyAssembly = null!;
    private Assembly aaaAssembly = null!;
    private AaaCraftingFixture? aaaConfig;
    private Player? previousPlayer;
    private ZoneSystem? previousZone;
    private object? previousThreading;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        previousPlayer = Player.m_localPlayer;
        previousZone = ZoneSystem.instance;
        previousThreading = AccessTools
            .Field(typeof(BepInEx.ThreadingHelper), "<Instance>k__BackingField")
            .GetValue(null);
        new Harmony("CrossModCompat.Tests.PipelineAnim").Patch(
            AccessTools.Method(typeof(Animator), "StringToHash"),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(PipelineTests), nameof(AnimationHash)))
        );
        impactAssembly = Assembly.LoadFrom(
            System.IO.Path.Combine(
                Program.Profile,
                "BepInEx",
                "plugins",
                "MidnightMods-ImpactfulSkills",
                "ImpactfulSkills.dll"
            )
        );
        craftyAssembly = Assembly.LoadFrom(
            System.IO.Path.Combine(
                Program.Profile,
                "BepInEx",
                "plugins",
                "Azumatt-AzuCraftyBoxes",
                "AzuCraftyBoxes.dll"
            )
        );
        aaaAssembly = Assembly.LoadFrom(
            System.IO.Path.Combine(
                Program.Profile,
                "BepInEx",
                "plugins",
                "Azumatt-AAA_Crafting",
                "AzuAntiArthriticCrafting.dll"
            )
        );
        aaaConfig = new AaaCraftingFixture(aaaAssembly);

        using (LogScope.Capture(info: _ => { }, error: error => throw new Exception(error)))
        {
            Program.ResetGroups();
            QualityPatch.Install(impactAssembly, craftyAssembly, aaaAssembly);
            QualityPatch.Verify();
        }

        lab = new PipelineLab(impactAssembly, craftyAssembly);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        lab.fixture.UnpatchSelf();
        new Harmony("MidnightsFX.ImpactfulSkills").UnpatchSelf();
        new Harmony("Azumatt.AzuCraftyBoxes").UnpatchSelf();
        Program.ResetGroups();
        aaaConfig?.Dispose();
        aaaConfig = null;
        new Harmony("CrossModCompat.Tests.PipelineAnim").UnpatchSelf();
        Player.m_localPlayer = previousPlayer!;
        AccessTools.Field(typeof(ZoneSystem), "s_instance").SetValue(null, previousZone);
        AccessTools
            .Field(typeof(BepInEx.ThreadingHelper), "<Instance>k__BackingField")
            .SetValue(null, previousThreading);
    }

    private static bool AnimationHash(string __0, ref int __result)
    {
        __result = __0.GetHashCode();
        return false;
    }

    private sealed class Chest : IContainer
    {
        internal readonly Inventory Inventory;
        internal readonly string Name;
        internal bool Eligible = true;
        internal int Saves;

        internal Chest(string name, Inventory inventory)
        {
            Name = name;
            Inventory = inventory;
        }

        public Inventory GetInventory() => Inventory;

        public string GetPrefabName() => Name;

        public Vector3 GetPosition() => default;

        public void Save()
        {
            Saves++;
        }

        public int ItemCount(string name) => Inventory.CountItems(name);

        public void RemoveItem(string name, int amount) => Inventory.RemoveItem(name, amount);

        public int ProcessContainerInventory(string name, int total, int required)
        {
            int take = Math.Min(Inventory.CountItems(name), required - total);
            Inventory.RemoveItem(name, take);
            Save();
            return total + take;
        }
    }

    // Fake drawer: Crafty can count items in it, no real Inventory or qualities
    private sealed class Drawer : IContainer
    {
        public Inventory GetInventory() => null!;

        public string GetPrefabName() => "drawer";

        public Vector3 GetPosition() => default;

        public void Save() { }

        public int ItemCount(string name) => 0;

        public void RemoveItem(string name, int amount) { }

        public int ProcessContainerInventory(string name, int total, int required) => total;
    }

    private static readonly Dictionary<UnityEngine.Object, string> Names = [];
    private static readonly Dictionary<Component, GameObject> GameObjects = [];
    private static readonly List<Chest> Chests = [];
    private static ConfigEntry<bool> amountEnabled = null!;
    private static ConfigEntry<bool> equipmentEnabled = null!;
    private static Assembly impact = null!;
    private static MethodInfo craftMethod = null!;
    private static MethodInfo process = null!;
    private static Recipe recipe = null!;
    private static bool pulling = true;
    private static bool failOutput;
    private static bool throwOutput;
    private static int producedQuality;
    private static int producedCount;
    private static int executedCrafts;
    private static ConfigEntryBase leaveOneEntry = null!;
    private static Type toggleType = null!;
    private static int previewTier;
    private static int frame;
    private static int queries;

    private static void RealHooksCase(
        int playerLow,
        int playerHigh,
        int firstLow,
        int firstHigh,
        int secondHigh,
        int expectedTier,
        bool equipment,
        bool amountOption,
        bool equipmentOption
    )
    {
        Player player = Setup(playerLow, playerHigh, firstLow, firstHigh, secondHigh, equipment);
        amountEnabled.Value = amountOption;
        equipmentEnabled.Value = equipmentOption;
        int before = Total();
        int lowBefore = TotalQuality(1);
        int highBefore = TotalQuality(3);
        InventoryGui gui = Gui();
        craftMethod.Invoke(gui, [player]);
        Assert.That(before - Total() == 12, "exact consumption");
        Assert.That(executedCrafts == 1, "single craft");
        Assert.That(
            producedQuality == (equipment && equipmentOption ? Math.Max(1, expectedTier) : 1),
            "output quality"
        );
        Assert.That(producedCount == (!equipment && amountOption ? Math.Max(1, expectedTier) : 1), "output amount");

        if (!((amountOption || equipmentOption) && expectedTier > 0))
            return;

        Assert.That(lowBefore - TotalQuality(1) == (expectedTier == 1 ? 12 : 0), "exact low-quality consumption");
        Assert.That(highBefore - TotalQuality(3) == (expectedTier == 3 ? 12 : 0), "exact high-quality consumption");
    }

    [TestCase(0, 12, 0, 0, 0, 3, true, true, true, TestName = "AllPlayer")]
    [TestCase(0, 0, 0, 12, 0, 3, true, true, true, TestName = "OneContainer")]
    [TestCase(0, 4, 0, 8, 0, 3, true, true, true, TestName = "PlayerPlusContainer")]
    [TestCase(0, 0, 0, 5, 7, 3, true, true, true, TestName = "MultipleContainers")]
    [TestCase(12, 0, 0, 11, 0, 1, true, true, true, TestName = "LowSufficientPlusHighInsufficient")]
    [TestCase(11, 0, 0, 12, 0, 3, true, true, true, TestName = "HighSufficientPlusLowInsufficient")]
    [TestCase(12, 0, 0, 12, 0, 1, true, true, true, TestName = "BothSufficientSelectsLow")]
    [TestCase(6, 0, 0, 6, 0, 0, true, true, true, TestName = "MixedTiersWithoutSufficientTier")]
    [TestCase(0, 0, 0, 12, 0, 3, false, true, true, TestName = "QualityIngredientAmount")]
    [TestCase(0, 0, 0, 12, 0, 3, false, false, true, TestName = "AmountIndependentlyDisabled")]
    [TestCase(0, 0, 0, 12, 0, 3, true, true, false, TestName = "EquipmentIndependentlyDisabled")]
    [TestCase(0, 0, 0, 12, 0, 1, true, false, false, TestName = "BothIndependentlyDisabled")]
    public void RealHooksSelection(
        int playerLow,
        int playerHigh,
        int firstLow,
        int firstHigh,
        int secondHigh,
        int expectedTier,
        bool equipment,
        bool amountOption,
        bool equipmentOption
    ) =>
        RealHooksCase(
            playerLow,
            playerHigh,
            firstLow,
            firstHigh,
            secondHigh,
            expectedTier,
            equipment,
            amountOption,
            equipmentOption
        );

    [Test]
    public void InsufficientCancelsBeforeOutput() => lab.InsufficientCancelsBeforeOutput();

    [Test]
    public void FailedOutputRollsBackPartialOutputAndIngredients() =>
        lab.FailedOutputRollsBackPartialOutputAndIngredients();

    [Test]
    public void ThrownOutputRollsBackAndPreservesException() => lab.ThrownOutputRollsBackAndPreservesException();

    [Test]
    public void AaaStyleSequentialBatchReselects() => lab.AaaStyleSequentialBatchReselects();

    [Test]
    public void NativeMulticraftUsesTotalRequirement() => lab.NativeMulticraftUsesTotalRequirement();

    [Test]
    public void CraftyBoxesExclusionsAreHonored() => lab.CraftyBoxesExclusionsAreHonored();

    [Test]
    public void QueryEligibilityIsRetained() => lab.QueryEligibilityIsRetained();

    [Test]
    public void LeaveOnePreservesAnotherQuality() => lab.LeaveOnePreservesAnotherQuality();

    [Test]
    public void CraftyBoxesDisabledPreservesPlayerOnlyImpactfulSkills() =>
        lab.CraftyBoxesDisabledPreservesPlayerOnlyImpactfulSkills();

    [Test]
    public void ChestStackConsumedWhenMultiUserChestGuardsRemoval() =>
        lab.ChestStackConsumedWhenMultiUserChestGuardsRemoval();

    [Test]
    public void FailedUpgradeOutputReturnsUpgradedItem() => lab.FailedUpgradeOutputReturnsUpgradedItem();

    [Test]
    public void ChestOnlyCraftRollbackRefreshesPlayerInventory() =>
        lab.ChestOnlyCraftRollbackRefreshesPlayerInventory();

    [Test]
    public void TierPreviewReflectsRemainingIngredients() => lab.TierPreviewReflectsRemainingIngredients();

    [Test]
    public void PreviewsShareOneSnapshotPerFrame() => lab.PreviewsShareOneSnapshotPerFrame();

    [Test]
    public void InventoryLessContainerAdapterIsIgnored() => lab.InventoryLessContainerAdapterIsIgnored();

    [Test]
    public void OptionalCraftyBoxesAbsentPreservesPlayerCrafting()
    {
        try
        {
            lab.OptionalCraftyBoxesAbsentPreservesPlayerCrafting();
        }
        finally
        {
            new Harmony("Azumatt.AzuCraftyBoxes").PatchAll(
                craftyAssembly.GetType("AzuCraftyBoxes.Patches.ConsumeResourcesPatch", true)!
            );
            using var _ = LogScope.Capture(info: _ => { }, error: error => throw new Exception(error));
            QualityPatch.Install(impactAssembly, craftyAssembly, aaaAssembly);
            QualityPatch.Verify();
        }
    }

    private static ConfigEntry<bool> Bool(ConfigFile file, Type type, string name, bool value)
    {
        ConfigEntry<bool> entry = file.Bind("fixture", name, value);
        AccessTools.Field(type, name).SetValue(null, entry);
        return entry;
    }

    private static T Fake<T>(string name)
        where T : UnityEngine.Object
    {
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(value, new IntPtr(1));
        Names[value] = name;
        return value;
    }

    private static Inventory Inventory()
    {
        var inventory = (Inventory)FormatterServices.GetUninitializedObject(typeof(Inventory));
        AccessTools.Field(typeof(Inventory), "m_inventory").SetValue(inventory, new List<ItemDrop.ItemData>());
        return inventory;
    }

    private static ItemDrop.ItemData Item(int count, int quality, string name = "fish", int maximumQuality = 5)
    {
        var item = (ItemDrop.ItemData)FormatterServices.GetUninitializedObject(typeof(ItemDrop.ItemData));
        item.m_shared = (ItemDrop.ItemData.SharedData)
            FormatterServices.GetUninitializedObject(typeof(ItemDrop.ItemData.SharedData));
        item.m_shared.m_name = name;
        item.m_shared.m_maxQuality = maximumQuality;
        item.m_shared.m_maxStackSize = 50;
        item.m_shared.m_itemType = ItemDrop.ItemData.ItemType.Fish;
        item.m_quality = quality;
        item.m_stack = count;
        item.m_dropPrefab = Fake<GameObject>(name);
        return item;
    }

    private static void Add(Inventory inventory, int low, int high)
    {
        if (low > 0)
            inventory.GetAllItems().Add(Item(low, 1));

        if (high > 0)
            inventory.GetAllItems().Add(Item(high, 3));
    }

    private static Player Setup(
        int playerLow,
        int playerHigh,
        int firstLow,
        int firstHigh,
        int secondHigh,
        bool equipment
    )
    {
        Names.Clear();
        GameObjects.Clear();
        Chests.Clear();
        Player player = Fake<Player>("player");
        Player.m_localPlayer = player;
        Inventory inventory = Inventory();
        AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(player, inventory);
        Add(inventory, playerLow, playerHigh);
        var first = new Chest("chest1", Inventory());
        Add(first.Inventory, firstLow, firstHigh);
        Chests.Add(first);
        var second = new Chest("chest2", Inventory());
        Add(second.Inventory, 0, secondHigh);
        Chests.Add(second);
        ItemDrop input = Fake<ItemDrop>("fish");
        input.m_itemData = Item(1, 1);
        ItemDrop output = Fake<ItemDrop>("output");
        output.m_itemData = Item(1, 1, "output", equipment ? 4 : 1);
        output.m_itemData.m_shared.m_itemType = ItemDrop.ItemData.ItemType.Helmet;
        GameObjects[output] = Fake<GameObject>("output");
        recipe = Fake<Recipe>("recipe");
        recipe.m_item = output;
        recipe.m_amount = 1;
        recipe.m_qualityResultAmountMultiplier = 1;
        recipe.m_resources = [new Piece.Requirement { m_resItem = input, m_amount = 12 }];
        AccessTools.Field(typeof(ZoneSystem), "s_instance").SetValue(null, Fake<ZoneSystem>("zone"));
        amountEnabled.Value = true;
        equipmentEnabled.Value = true;
        pulling = true;
        failOutput = false;
        throwOutput = false;
        leaveOneEntry.BoxedValue = Enum.ToObject(toggleType, 0);
        producedQuality = 0;
        producedCount = 0;
        executedCrafts = 0;
        return player;
    }

    private static InventoryGui Gui()
    {
        InventoryGui gui = Fake<InventoryGui>("gui");
        AccessTools.Field(typeof(InventoryGui), "m_craftRecipe").SetValue(gui, recipe);
        return gui;
    }

    private static int Total() =>
        Player.m_localPlayer.GetInventory().CountItems("fish") + Chests.Sum(c => c.ItemCount("fish"));

    private static int TotalQuality(int quality) =>
        Player.m_localPlayer.GetInventory().CountItems("fish", quality)
        + Chests.Sum(c => c.Inventory.CountItems("fish", quality));

    private static void Hook(Harmony harmony, Type type, string method, string hook, Type[]? arguments = null) =>
        harmony.Patch(
            AccessTools.Method(type, method, arguments),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(PipelineTests), hook))
        );

    private static bool ObjectName(UnityEngine.Object __instance, ref string __result)
    {
        __result = Names.TryGetValue(__instance, out string name) ? name : "fixture";
        return false;
    }

    private static bool ComponentObject(Component __instance, ref GameObject __result)
    {
        __result = GameObjects[__instance];
        return false;
    }

    private static bool Skip() => false;

    private static bool False(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool Prevent(ref bool __result)
    {
        __result = !pulling;
        return false;
    }

    private static bool Query(ref List<IContainer> __result)
    {
        queries++;
        __result = Chests.Where(c => c.Eligible).Cast<IContainer>().ToList();
        return false;
    }

    private static void AddDrawer(ref List<IContainer> __result) => __result.Add(new Drawer());

    private static bool RemoteChest(Inventory __instance, ref bool __result)
    {
        if (!Chests.Exists(c => c.Inventory == __instance))
            return true;

        __result = false;
        return false;
    }

    private static void RemoveUpgrade(InventoryGui __instance, Player __0) =>
        __0.GetInventory()
            .RemoveItem(
                (ItemDrop.ItemData)AccessTools.Field(typeof(InventoryGui), "m_craftUpgradeItem").GetValue(__instance)
            );

    private static void PreviewAfterCraft(Player __instance) => previewTier = Preview(__instance, 12);

    // Bogus amount (13) so this preview doesn't accidentally match the active craft plan
    private static void PreviewBeforeCraft(Player __0) => Preview(__0, 13);

    private static int Preview(Player player, int amount)
    {
        MethodInfo select = impact
            .GetType("ImpactfulSkills.IngredientQuality", true)!
            .GetMethod(
                "SelectTier",
                BindingFlags.NonPublic | BindingFlags.Static,
                null,
                [typeof(Inventory), typeof(ItemDrop.ItemData), typeof(int)],
                null
            )!;

        return (int)select.Invoke(null, [player.GetInventory(), recipe.m_resources[0].m_resItem.m_itemData, amount]);
    }

    private static bool Frame(ref int __result)
    {
        __result = frame;
        return false;
    }

    private static IEnumerable<CodeInstruction> CraftBody(IEnumerable<CodeInstruction> _) =>
        new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldarg_1),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(PipelineTests), nameof(Craft))),
            new CodeInstruction(OpCodes.Ret),
        };

    private static IEnumerable<CodeInstruction> AddBody(IEnumerable<CodeInstruction> _)
    {
        var code = Enumerable.Range(0, 4).Select(i => new CodeInstruction(OpCodes.Ldarg, i)).ToList();
        code.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(PipelineTests), nameof(Output))));
        code.Add(new CodeInstruction(OpCodes.Ret));
        return code;
    }

    private static void Craft(InventoryGui gui, Player player)
    {
        executedCrafts++;

        int multiplier = (bool)AccessTools.Field(typeof(InventoryGui), "m_multiCrafting").GetValue(gui)
            ? gui.m_multiCraftAmount
            : 1;

        int amount = recipe.GetAmount(1, out _, out _, multiplier);
        ItemDrop.ItemData item = player.GetInventory().AddItem("output", amount, 1, 0, 0, "test", default, false);
        if (item != null)
        {
            player.ConsumeResources(recipe.m_resources, 1, -1, multiplier);

            // Fire twice on purpose to hit the double-consumption guard
            if (pulling && (amountEnabled.Value || equipmentEnabled.Value))
            {
                process.Invoke(
                    null,
                    [
                        recipe.m_resources,
                        1,
                        player.GetInventory(),
                        Chests.Cast<IContainer>().ToList(),
                        -1,
                        multiplier,
                        null,
                    ]
                );
            }
        }
    }

    private static ItemDrop.ItemData? Output(Inventory inventory, string name, int count, int quality)
    {
        ItemDrop.ItemData item = Item(count, quality, name);
        inventory.GetAllItems().Add(item);

        if (failOutput)
            return null;

        if (throwOutput)
            throw new InvalidOperationException("test output failure");

        producedQuality = quality;
        producedCount = count;
        return item;
    }

    private sealed class PipelineLab
    {
        internal readonly Harmony fixture;
        internal readonly Type craftyPlugin;
        internal readonly MethodInfo query;

        internal PipelineLab(Assembly impactAssembly, Assembly crafty)
        {
            impact = impactAssembly;
            fixture = new Harmony("CrossModCompat.Tests.Pipeline");
            Hook(fixture, typeof(UnityEngine.Object), "get_name", nameof(ObjectName));
            Hook(fixture, typeof(Component), "get_gameObject", nameof(ComponentObject));
            Hook(fixture, typeof(Inventory), "Changed", nameof(Skip));
            Hook(fixture, typeof(Player), "NoCostCheat", nameof(False));
            Hook(fixture, typeof(ZoneSystem), "GetGlobalKey", nameof(False), [typeof(GlobalKeys)]);
            Hook(fixture, typeof(BepInEx.ThreadingHelper), "StartSyncInvoke", nameof(Skip));
            AccessTools
                .Field(typeof(BepInEx.ThreadingHelper), "<Instance>k__BackingField")
                .SetValue(null, Fake<BepInEx.ThreadingHelper>("thread-helper"));
            Type functions = crafty.GetType("AzuCraftyBoxes.Util.Functions.MiscFunctions", true)!;
            Hook(fixture, functions, "ShouldPrevent", nameof(Prevent));
            Type frame = crafty.GetType("AzuCraftyBoxes.Util.Functions.Boxes+QueryFrame", true)!;
            query = AccessTools.Method(frame, "Get").MakeGenericMethod(typeof(Player));
            fixture.Patch(query, prefix: new HarmonyMethod(AccessTools.Method(typeof(PipelineTests), nameof(Query))));
            Hook(fixture, crafty.GetType("AzuCraftyBoxes.Util.Functions.UiItemBank", true)!, "Begin", nameof(Skip));

            var config = new ConfigFile(
                System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "unsaved-pipeline.cfg"),
                false
            )
            {
                SaveOnConfigSet = false,
            };

            Type valConfig = impact.GetType("ImpactfulSkills.ValConfig", true)!;
            amountEnabled = Bool(config, valConfig, "EnableQualityIngredientScaling", true);
            equipmentEnabled = Bool(config, valConfig, "ScaleCraftedEquipmentQuality", true);
            Bool(config, valConfig, "EnableDebugMode", false);
            Bool(config, valConfig, "RestrictQualityScalingToFish", true);
            Bool(config, valConfig, "ScaleNonStackingCraftOutputs", false);
            AccessTools
                .Field(valConfig, "QualityIngredientOutputMultiplier")
                .SetValue(null, config.Bind("fixture", "output", 1f));
            craftyPlugin = crafty.GetType("AzuCraftyBoxes.AzuCraftyBoxesPlugin", true)!;
            AccessTools.Field(craftyPlugin, "mRange").SetValue(null, config.Bind("fixture", "range", 20f));
            Type toggle = craftyPlugin.GetNestedType("Toggle", BindingFlags.Public | BindingFlags.NonPublic)!;

            MethodInfo bind = typeof(ConfigFile)
                .GetMethods()
                .Single(m =>
                    m.Name == "Bind"
                    && m.IsGenericMethodDefinition
                    && m.GetParameters().Length == 3
                    && m.GetParameters()[0].ParameterType == typeof(ConfigDefinition)
                );

            object leave = bind.MakeGenericMethod(toggle)
                .Invoke(
                    config,
                    [new ConfigDefinition("fixture", "leave"), Enum.ToObject(toggle, 0), new ConfigDescription("test")]
                );

            AccessTools.Field(craftyPlugin, "leaveOne").SetValue(null, leave);
            leaveOneEntry = (ConfigEntryBase)leave;
            toggleType = toggle;
            AccessTools
                .Field(craftyPlugin, "yamlData")
                .SetValue(null, new Dictionary<string, Dictionary<string, List<string>>>());

            foreach (
                string type in new[]
                {
                    "ImpactfulSkills.IngredientQuality+ConsumeQualityIngredientTierPatch",
                    "ImpactfulSkills.patches.Fishing+RecipeQualityIngredientAmountPatch",
                    "ImpactfulSkills.patches.Crafting+CraftedItemQualityPatch",
                    "ImpactfulSkills.patches.Crafting+CraftedItemQualityAddPatch",
                }
            )
            {
                new Harmony("MidnightsFX.ImpactfulSkills").PatchAll(impact.GetType(type, true)!);
            }

            new Harmony("Azumatt.AzuCraftyBoxes").PatchAll(
                crafty.GetType("AzuCraftyBoxes.Patches.ConsumeResourcesPatch", true)!
            );
            craftMethod = AccessTools.Method(typeof(InventoryGui), "DoCrafting");
            process = AccessTools.Method(functions, "ProcessRequirements");
            fixture.Patch(
                craftMethod,
                transpiler: new HarmonyMethod(AccessTools.Method(typeof(PipelineTests), nameof(CraftBody)))
            );
            fixture.Patch(
                AccessTools.Method(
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
                ),
                transpiler: new HarmonyMethod(AccessTools.Method(typeof(PipelineTests), nameof(AddBody)))
            );
        }

        internal void InsufficientCancelsBeforeOutput()
        {
            Player player = Setup(0, 0, 0, 11, 0, true);
            int before = Total();
            craftMethod.Invoke(Gui(), [player]);
            Assert.That(executedCrafts == 0 && producedCount == 0 && Total() == before, "cancel");
        }

        internal void FailedOutputRollsBackPartialOutputAndIngredients()
        {
            Player player = Setup(0, 4, 0, 8, 0, true);
            failOutput = true;
            int before = Total();
            craftMethod.Invoke(Gui(), [player]);
            Assert.That(
                Total() == before && !player.GetInventory().GetAllItems().Exists(i => i.m_shared.m_name == "output"),
                "rollback"
            );
        }

        internal void ThrownOutputRollsBackAndPreservesException()
        {
            Player player = Setup(0, 4, 0, 8, 0, true);
            throwOutput = true;
            int before = Total();

            TargetInvocationException exception = Assert.Catch<TargetInvocationException>(
                () => craftMethod.Invoke(Gui(), [player]),
                "missing throw"
            )!;

            Assert.That(exception.InnerException is InvalidOperationException, "original exception");
            Assert.That(
                Total() == before && !player.GetInventory().GetAllItems().Exists(i => i.m_shared.m_name == "output"),
                "exception rollback"
            );
        }

        internal void AaaStyleSequentialBatchReselects()
        {
            Player player = Setup(12, 0, 0, 24, 0, true);
            InventoryGui gui = Gui();
            craftMethod.Invoke(gui, [player]);
            Assert.That(producedQuality == 1, "first tier");
            craftMethod.Invoke(gui, [player]);
            Assert.That(producedQuality == 3, "second tier");
            craftMethod.Invoke(gui, [player]);
            Assert.That(producedQuality == 3, "third tier");
            Assert.That(Total() == 0 && executedCrafts == 3, "batch totals");
        }

        internal void NativeMulticraftUsesTotalRequirement()
        {
            Player player = Setup(11, 0, 0, 24, 0, true);
            InventoryGui gui = Gui();
            gui.m_multiCraftAmount = 2;
            AccessTools.Field(typeof(InventoryGui), "m_multiCrafting").SetValue(gui, true);
            craftMethod.Invoke(gui, [player]);
            Assert.That(
                producedCount == 2 && producedQuality == 3 && TotalQuality(1) == 11 && TotalQuality(3) == 0,
                "native batch"
            );
        }

        internal void CraftyBoxesExclusionsAreHonored()
        {
            Player player = Setup(0, 0, 0, 12, 12, true);

            AccessTools
                .Field(craftyPlugin, "yamlData")
                .SetValue(
                    null,
                    new Dictionary<string, Dictionary<string, List<string>>>
                    {
                        ["chest1"] = new Dictionary<string, List<string>> { ["exclude"] = ["fish"] },
                    }
                );

            craftMethod.Invoke(Gui(), [player]);
            Assert.That(Chests[0].ItemCount("fish") == 12 && Chests[1].ItemCount("fish") == 0, "excluded container");
            AccessTools
                .Field(craftyPlugin, "yamlData")
                .SetValue(null, new Dictionary<string, Dictionary<string, List<string>>>());
        }

        internal void QueryEligibilityIsRetained()
        {
            Player player = Setup(0, 0, 0, 12, 12, true);
            Chests[0].Eligible = false;
            craftMethod.Invoke(Gui(), [player]);
            Assert.That(Chests[0].ItemCount("fish") == 12 && Chests[1].ItemCount("fish") == 0, "query eligibility");
        }

        internal void LeaveOnePreservesAnotherQuality()
        {
            Player player = Setup(0, 0, 1, 12, 0, true);
            leaveOneEntry.BoxedValue = Enum.ToObject(toggleType, 1);
            craftMethod.Invoke(Gui(), [player]);
            Assert.That(
                producedQuality == 3 && TotalQuality(3) == 0 && TotalQuality(1) == 1 && Chests[0].Saves == 1,
                "leave-one"
            );
        }

        internal void CraftyBoxesDisabledPreservesPlayerOnlyImpactfulSkills()
        {
            Player player = Setup(0, 12, 0, 24, 0, true);
            pulling = false;
            craftMethod.Invoke(Gui(), [player]);
            Assert.That(
                producedQuality == 3
                    && player.GetInventory().CountItems("fish") == 0
                    && Chests.Sum(c => c.ItemCount("fish")) == 24,
                "disabled fallback"
            );
        }

        internal void ChestStackConsumedWhenMultiUserChestGuardsRemoval()
        {
            Player player = Setup(0, 0, 0, 12, 0, true);
            // MUC blocks RemoveItem(ItemData) on chests owned by someone else
            var owner = new Harmony("CrossModCompat.Tests.ChestOwner");

            owner.Patch(
                AccessTools.Method(typeof(Inventory), "RemoveItem", [typeof(ItemDrop.ItemData)]),
                prefix: new HarmonyMethod(AccessTools.Method(typeof(PipelineTests), nameof(RemoteChest)))
                {
                    priority = 100,
                }
            );

            try
            {
                craftMethod.Invoke(Gui(), [player]);
            }
            finally
            {
                owner.UnpatchSelf();
            }

            Assert.That(producedQuality == 3 && Chests[0].ItemCount("fish") == 0 && Total() == 0, "remote chest stack");
        }

        internal void FailedUpgradeOutputReturnsUpgradedItem()
        {
            Player player = Setup(0, 4, 0, 8, 0, true);
            recipe.m_resources[0].m_amountPerLevel = 12;
            ItemDrop.ItemData upgrade = Item(1, 1, "output", 4);
            player.GetInventory().GetAllItems().Add(upgrade);
            InventoryGui gui = Gui();
            AccessTools.Field(typeof(InventoryGui), "m_craftUpgradeItem").SetValue(gui, upgrade);
            failOutput = true;
            // Vanilla removes the old item before adding the upgraded one
            var vanilla = new Harmony("CrossModCompat.Tests.Upgrade");

            vanilla.Patch(
                craftMethod,
                prefix: new HarmonyMethod(AccessTools.Method(typeof(PipelineTests), nameof(RemoveUpgrade)))
                {
                    priority = Priority.Last,
                }
            );

            int before = Total();

            try
            {
                craftMethod.Invoke(gui, [player]);
            }
            finally
            {
                vanilla.UnpatchSelf();
            }

            var outputs = player.GetInventory().GetAllItems().Where(i => i.m_shared.m_name == "output").ToList();
            Assert.That(Total() == before && outputs.Count == 1 && outputs[0] == upgrade, "upgrade rollback");
        }

        internal void ChestOnlyCraftRollbackRefreshesPlayerInventory()
        {
            Player player = Setup(0, 0, 0, 12, 0, true);
            failOutput = true;
            int refreshed = 0;
            player.GetInventory().m_onChanged = () => refreshed++;
            MethodInfo changed = AccessTools.Method(typeof(Inventory), "Changed");
            fixture.Unpatch(changed, HarmonyPatchType.Prefix, fixture.Id);

            try
            {
                craftMethod.Invoke(Gui(), [player]);
            }
            finally
            {
                Hook(fixture, typeof(Inventory), "Changed", nameof(Skip));
            }

            Assert.That(
                refreshed > 0 && !player.GetInventory().GetAllItems().Exists(i => i.m_shared.m_name == "output"),
                "player refresh"
            );
        }

        internal void TierPreviewReflectsRemainingIngredients()
        {
            Player player = Setup(12, 0, 0, 12, 0, true);
            previewTier = -1;
            // Vanilla refreshes the crafting panel inside DoCrafting right after consuming mats
            var panel = new Harmony("CrossModCompat.Tests.Panel");
            panel.Patch(
                AccessTools.Method(typeof(Player), "ConsumeResources"),
                postfix: new HarmonyMethod(AccessTools.Method(typeof(PipelineTests), nameof(PreviewAfterCraft)))
            );
            panel.Patch(
                craftMethod,
                prefix: new HarmonyMethod(AccessTools.Method(typeof(PipelineTests), nameof(PreviewBeforeCraft)))
            );

            try
            {
                craftMethod.Invoke(Gui(), [player]);
            }
            finally
            {
                panel.UnpatchSelf();
            }

            Assert.That(producedQuality == 1 && previewTier == 3, "post-craft preview");
        }

        internal void PreviewsShareOneSnapshotPerFrame()
        {
            Player player = Setup(0, 0, 0, 12, 0, true);
            var clock = new Harmony("CrossModCompat.Tests.Frame");
            clock.Patch(
                AccessTools.PropertyGetter(typeof(Time), nameof(Time.frameCount)),
                prefix: new HarmonyMethod(AccessTools.Method(typeof(PipelineTests), nameof(Frame)))
            );

            try
            {
                frame = 1;
                queries = 0;
                int first = Preview(player, 12);
                int second = Preview(player, 6);
                Assert.That(
                    first == 3 && second == 3 && queries == 1,
                    $"previews in one frame share a snapshot: tiers {first}, {second}; {queries} queries"
                );
                Chests[0].Inventory.GetAllItems().Clear();
                Chests[0].Inventory.GetAllItems().Add(Item(12, 1));
                frame = 2;
                int next = Preview(player, 12);
                Assert.That(
                    next == 1 && queries == 2,
                    $"the next frame reads current inventories: tier {next}; {queries} queries"
                );
            }
            finally
            {
                clock.UnpatchSelf();
            }
        }

        internal void InventoryLessContainerAdapterIsIgnored()
        {
            Player player = Setup(0, 0, 0, 12, 0, true);
            var drawer = new Harmony("CrossModCompat.Tests.Drawer");
            drawer.Patch(
                query,
                postfix: new HarmonyMethod(AccessTools.Method(typeof(PipelineTests), nameof(AddDrawer)))
            );

            try
            {
                craftMethod.Invoke(Gui(), [player]);
            }
            finally
            {
                drawer.UnpatchSelf();
            }

            Assert.That(producedQuality == 3 && Total() == 0, "drawer ignored");
        }

        internal void OptionalCraftyBoxesAbsentPreservesPlayerCrafting()
        {
            CrossModCompat.QualityPatch.Group.Reset();
            new Harmony("Azumatt.AzuCraftyBoxes").UnpatchSelf();
            Player player = Setup(0, 12, 0, 24, 0, true);
            craftMethod.Invoke(Gui(), [player]);
            Assert.That(producedQuality == 3 && player.GetInventory().CountItems("fish") == 0, "optional absence");
        }
    }
}
