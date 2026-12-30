using System;
using System.Collections.Generic;
using System.IO;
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
public sealed class MagicRevampCraftingIntegrationTests
{
    private const string Fixture = "CrossModCompat.Tests.MagicRevamp.CraftingIntegration";
    private static readonly List<IContainer> containers = [];
    private static ItemDrop.ItemData? observed;
    private static Action? beforeOutput;

    private IDisposable? environment;
    private Player? player;
    private Assembly? impact;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        environment = MagicRevampCraftingTests.EnterClientEnvironment(out Player activePlayer);
        if (environment == null)
            return;

        player = activePlayer;
        MagicRevampCraftingTests.RestoreSingleMagicRevampPostfix();
        MagicRevampCraftingTests.InstallCraftingPatch();
        impact = Program.Load("ImpactfulSkills.dll");
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        environment?.Dispose();
        environment = null;
        player = null;
    }

    [Test]
    public void PreservesImpactfulSkillsQualityAndForgedMetadata()
    {
        if (player == null || impact == null)
            Assert.Ignore("MagicRevamp.dll, Backpacks.dll, or ImpactfulSkills.dll is not installed in PROFILE_PATH.");

        var fixture = new Harmony(Fixture);
        var owner = new Harmony("MidnightMods.ImpactfulSkills");

        MethodInfo add = MagicRevampCraftingPatch.Group.State.Add;

        Type crafting = impact.GetType("ImpactfulSkills.patches.Crafting", true)!;

        Type quality = crafting.GetNestedType(
            "CraftedItemQualityAddPatch",
            BindingFlags.Public | BindingFlags.NonPublic
        )!;

        Type forged = impact.GetType("ImpactfulSkills.patches.ForgedItems", true)!;

        Type forgedHook = forged.GetNestedType(
            "ForgedCraftAddItemPatch",
            BindingFlags.Public | BindingFlags.NonPublic
        )!;

        Type context = forged.GetNestedType("CraftContext", BindingFlags.Public | BindingFlags.NonPublic)!;
        FieldInfo pendingField = AccessTools.Field(forged, "PendingCraft");
        FieldInfo qualityField = AccessTools.Field(crafting, "PendingCraftQuality");
        FieldInfo prefabField = AccessTools.Field(crafting, "PendingCraftPrefab");
        object? oldPending = pendingField.GetValue(null);
        object? oldQuality = qualityField.GetValue(null);
        object? oldPrefab = prefabField.GetValue(null);

        try
        {
            owner.Patch(add, prefix: new HarmonyMethod(AccessTools.Method(quality, "Prefix")));
            owner.Patch(
                add,
                prefix: new HarmonyMethod(AccessTools.Method(forgedHook, "Prefix")),
                postfix: new HarmonyMethod(AccessTools.Method(forgedHook, "Postfix"))
            );
            fixture.Patch(
                AccessTools.Method(impact.GetType("ImpactfulSkills.Logger", true), "LogDebug"),
                prefix: Hook(nameof(Skip))
            );
            Inventory source = MagicRevampCraftingTests.PlayerInventory(player);
            MagicRevampCraftingTests.book = new Inventory("book", null, 3, 1);
            object pending = FormatterServices.GetUninitializedObject(context);
            AccessTools.Field(context, "PrefabName").SetValue(pending, "BMR_TestScroll");
            AccessTools.Field(context, "AwaitingItem").SetValue(pending, true);
            AccessTools.Field(context, "Forgeable").SetValue(pending, true);
            AccessTools.Field(context, "HadMasterwork").SetValue(pending, true);
            AccessTools.Field(context, "HadLightweight").SetValue(pending, true);
            pendingField.SetValue(null, pending);
            qualityField.SetValue(null, 2);
            prefabField.SetValue(null, "BMR_TestScroll");

            ItemDrop.ItemData result = source.AddItem(
                "BMR_TestScroll",
                5,
                1,
                0,
                100,
                "test",
                new Vector2i(-1, -1),
                false,
                false,
                false
            );

            ItemDrop.ItemData moved = MagicRevampCraftingTests.book.GetAllItems().Single();
            Assert.That(
                result != null
                    && result.m_quality == 2
                    && moved.m_quality == 2
                    && moved.m_customData["MidnightsFX.ImpactfulSkills.Masterwork"] == "1"
                    && moved.m_customData["MidnightsFX.ImpactfulSkills.Lightweight"] == "1",
                "crafted quality or forged metadata changed"
            );
        }
        finally
        {
            pendingField.SetValue(null, oldPending);
            qualityField.SetValue(null, oldQuality);
            prefabField.SetValue(null, oldPrefab);
            owner.UnpatchSelf();
            fixture.UnpatchSelf();
        }
    }

    [Test]
    public void FollowsQualityReservationForSameNameInput() =>
        RunQualityCase(
            (inventory, gui, craft, _, _) =>
            {
                ItemDrop.ItemData ingredient = MagicRevampCraftingTests.Item(10);
                inventory.GetAllItems().Add(ingredient);
                observed = null;
                craft.Invoke(gui, [player]);
                Assert.That(
                    observed != null
                        && ingredient.m_stack == 5
                        && MagicRevampCraftingTests.book!.GetAllItems().Sum(item => item.m_stack) == 5,
                    "quality reservation or output was not conserved"
                );
            }
        );

    [Test]
    public void RollsBackNullOrInvalidQualityReservation() =>
        RunQualityCase(
            (inventory, gui, craft, _, _) =>
            {
                ItemDrop.ItemData ingredient = MagicRevampCraftingTests.Item(10);
                inventory.GetAllItems().Add(ingredient);
                MagicRevampCraftingTests.missing = true;
                observed = null;

                craft.Invoke(gui, [player]);
                MagicRevampCraftingTests.missing = false;

                Assert.That(
                    observed == null
                        && ingredient.m_stack == 10
                        && MagicRevampCraftingTests.book!.GetAllItems().Count == 0,
                    "null output did not roll back"
                );
                inventory.GetAllItems().Clear();
                inventory.GetAllItems().Add(ingredient);
                beforeOutput = () => ingredient.m_stack = 1;
                observed = null;
                craft.Invoke(gui, [player]);

                Assert.That(
                    observed == null
                        && ingredient.m_stack == 10
                        && MagicRevampCraftingTests.book!.GetAllItems().Count == 0,
                    "changed ingredient did not roll back"
                );
            }
        );

    [Test]
    public void ReservesBookIngredientsThroughCraftyAdapter() =>
        RunQualityCase(
            (inventory, gui, craft, crafty, fixture) =>
            {
                ItemDrop.ItemData ingredient = MagicRevampCraftingTests.Item(10);
                MagicRevampCraftingTests.book!.GetAllItems().Add(ingredient);
                Type adapterType = crafty.GetType("AzuCraftyBoxes.IContainers.BackpackContainer", true)!;
                Type containerType = adapterType.GetConstructors().Single().GetParameters().Single().ParameterType;
                object synthetic = FormatterServices.GetUninitializedObject(containerType);
                AccessTools.Field(containerType, "Inventory").SetValue(synthetic, MagicRevampCraftingTests.book);
                object adapter = Activator.CreateInstance(adapterType, synthetic);
                fixture.Patch(AccessTools.Method(adapterType, "GetPrefabName"), prefix: Hook(nameof(ContainerName)));
                fixture.Patch(AccessTools.Method(adapterType, "Save"), prefix: Hook(nameof(Skip)));
                Type boxes = crafty.GetType("AzuCraftyBoxes.Util.Functions.Boxes", true)!;
                fixture.Patch(AccessTools.Method(boxes, "CanItemBePulled"), prefix: Hook(nameof(True)));
                containers.Add((IContainer)adapter);
                observed = null;
                craft.Invoke(gui, [player]);

                Assert.That(
                    observed != null
                        && ingredient.m_stack == 5
                        && MagicRevampCraftingTests.book.GetAllItems().Sum(item => item.m_stack) == 10
                        && inventory.GetAllItems().Count == 0,
                    "synthetic Crafty adapter did not conserve book input and output"
                );
            }
        );

    private void RunQualityCase(Action<Inventory, InventoryGui, MethodInfo, Assembly, Harmony> body)
    {
        if (player == null || impact == null)
            Assert.Ignore("MagicRevamp.dll, Backpacks.dll, or ImpactfulSkills.dll is not installed in PROFILE_PATH.");

        Assembly crafty = typeof(IContainer).Assembly;
        var fixture = new Harmony(Fixture);
        int previousMaxQuality = MagicRevampCraftingTests.prototype.m_itemData.m_shared.m_maxQuality;
        Type impactConfig = impact.GetType("ImpactfulSkills.ValConfig", true)!;
        Type plugin = crafty.GetType("AzuCraftyBoxes.AzuCraftyBoxesPlugin", true)!;

        FieldInfo[] fields =
        [
            AccessTools.Field(impactConfig, "EnableQualityIngredientScaling"),
            AccessTools.Field(impactConfig, "ScaleCraftedEquipmentQuality"),
            AccessTools.Field(plugin, "mRange"),
            AccessTools.Field(plugin, "leaveOne"),
        ];

        object?[]? previous = null;

        var zoneField = (FieldInfo)
            PatchProcessor
                .GetOriginalInstructions(AccessTools.PropertyGetter(typeof(ZoneSystem), "instance"))
                .First(instruction => instruction.opcode == OpCodes.Ldsfld)
                .operand;

        object? previousZone = zoneField.GetValue(null);

        try
        {
            previous = fields.Select(field => field.GetValue(null)).ToArray();
            Hook(fixture, typeof(Player), "GetCurrentCraftingStation", nameof(NoStation));
            Hook(fixture, typeof(Player), "NoCostCheat", nameof(False));
            fixture.Patch(
                AccessTools.Method(typeof(ZoneSystem), "GetGlobalKey", [typeof(GlobalKeys)]),
                prefix: Hook(nameof(False))
            );
            Hook(fixture, typeof(Component), "get_gameObject", nameof(GameObject));
            Hook(
                fixture,
                crafty.GetType("AzuCraftyBoxes.Util.Functions.MiscFunctions", true)!,
                "ShouldPrevent",
                nameof(False)
            );
            Type frame = crafty.GetType("AzuCraftyBoxes.Util.Functions.Boxes+QueryFrame", true)!;
            fixture.Patch(
                AccessTools.Method(frame, "Get").MakeGenericMethod(typeof(Player)),
                prefix: Hook(nameof(Query))
            );
            MethodInfo craft = AccessTools.Method(typeof(InventoryGui), "DoCrafting");

            fixture.Patch(
                craft,
                transpiler: new HarmonyMethod(
                    AccessTools.Method(typeof(MagicRevampCraftingIntegrationTests), nameof(CraftBody))
                )
                {
                    priority = Priority.First,
                }
            );

            QualityPatch.Group.Reset();
            QualityPatch.Install(impact, crafty, null);

            var config = new ConfigFile(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/quality-crafting-unsaved.cfg"),
                false
            )
            {
                SaveOnConfigSet = false,
            };

            fields[0].SetValue(null, config.Bind("fixture", "amount", true));
            fields[1].SetValue(null, config.Bind("fixture", "equipment", true));
            fields[2].SetValue(null, config.Bind("fixture", "range", 60f));
            Type toggle = plugin.GetNestedType("Toggle", BindingFlags.Public | BindingFlags.NonPublic)!;
            fields[3].SetValue(null, ToggleSetting.Bind(config, toggle, "fixture", "leave", 0));
            zoneField.SetValue(null, MagicRevampCraftingTests.Fake<ZoneSystem>());
            Inventory inventory = MagicRevampCraftingTests.PlayerInventory(player);
            MagicRevampCraftingTests.book = new Inventory("book", null, 3, 1);
            InventoryGui gui = MagicRevampCraftingTests.Fake<InventoryGui>();
            Recipe recipe = MagicRevampCraftingTests.Fake<Recipe>();
            ItemDrop resource = MagicRevampCraftingTests.Fake<ItemDrop>();
            resource.m_itemData = MagicRevampCraftingTests.Item(1);
            resource.m_itemData.m_shared.m_maxQuality = 2;
            recipe.m_resources = [new Piece.Requirement { m_resItem = resource, m_amount = 5 }];
            recipe.m_item = MagicRevampCraftingTests.prototype;
            AccessTools.Field(typeof(InventoryGui), "m_craftRecipe").SetValue(gui, recipe);
            body(inventory, gui, craft, crafty, fixture);
        }
        finally
        {
            MagicRevampCraftingTests.missing = false;
            beforeOutput = null;
            containers.Clear();
            MagicRevampCraftingTests.prototype.m_itemData.m_shared.m_maxQuality = previousMaxQuality;
            zoneField.SetValue(null, previousZone);

            if (previous != null)
            {
                for (int i = 0; i < fields.Length; i++)
                    fields[i].SetValue(null, previous[i]);
            }

            QualityPatch.Group.Reset();
            fixture.UnpatchSelf();
        }
    }

    private static void Hook(Harmony harmony, Type type, string name, string patch) =>
        harmony.Patch(AccessTools.Method(type, name), prefix: Hook(patch));

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(MagicRevampCraftingIntegrationTests), name));

    private static bool NoStation(ref CraftingStation? __result)
    {
        __result = null;
        return false;
    }

    private static bool False(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool True(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool ContainerName(ref string __result)
    {
        __result = "BMR_SpellBook";
        return false;
    }

    private static bool GameObject(ref GameObject __result)
    {
        __result = MagicRevampCraftingTests.prefab;
        return false;
    }

    private static bool Query(ref List<IContainer> __result)
    {
        __result = containers;
        return false;
    }

    private static bool Skip() => false;

    private static IEnumerable<CodeInstruction> CraftBody(IEnumerable<CodeInstruction> _) =>
        new[]
        {
            new CodeInstruction(OpCodes.Ldarg_1),
            new CodeInstruction(
                OpCodes.Call,
                AccessTools.Method(typeof(MagicRevampCraftingIntegrationTests), nameof(CraftOutput))
            ),
            new CodeInstruction(OpCodes.Ret),
        };

    private static void CraftOutput(Player player)
    {
        beforeOutput?.Invoke();
        observed = player
            .GetInventory()
            .AddItem("BMR_TestScroll", 5, 1, 0, 100, "test", new Vector2i(-1, -1), false, false, false);
    }
}
