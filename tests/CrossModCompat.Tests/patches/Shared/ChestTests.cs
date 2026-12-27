using System;
using System.Collections;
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
using MultiUserChest;
using MultiUserChest.Patches;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class ChestTests
{
    private sealed class PlayerOwner : InventoryOwner
    {
        private readonly Inventory inventory;
        private readonly ZNetView view;

        internal PlayerOwner(Inventory inventory, ZNetView view)
        {
            this.inventory = inventory;
            this.view = view;
        }

        public override Inventory Inventory => inventory;
        public override ZNetView ZNetView => view;

        public override bool IsValid() => true;
    }

    private const string RequestRpc = "CrossModCompat.ChestHandoffRequest.v2";
    private static readonly Dictionary<UnityEngine.Object, string> names = [];
    private static readonly Dictionary<int, ItemDrop.ItemData> prototypes = [];
    private static readonly Dictionary<Inventory, InventoryOwner> owners = [];
    private static readonly List<(long Target, string Method, object[] Arguments)> messages = [];
    private static readonly List<RequestChestAdd> additions = [];
    private static readonly List<IContainer> nearby = [];
    private static readonly List<ZDO> zdos = [];
    private static MethodInfo load = null!;
    private static MethodInfo stack = null!;
    private static MethodInfo craft = null!;
    private static ZDOMan man = null!;
    private static Player player = null!;
    private static float now;
    private static uint id = 50000;
    private static int outputs;
    private static bool failOutput;
    private static bool genericCraft;
    private static IContainer? arriving;
    private static Recipe? panelRecipe;
    private static bool? panelCraftable;
    private Harmony? fixture;
    private Harmony? muc;
    private Assembly crafty = null!;
    private Assembly quick = null!;
    private ZDOMan previousMan = null!;
    private ZNet previousNet = null!;
    private ZoneSystem previousZone = null!;
    private Player previousPlayer = null!;
    private object previousRouted = null!;
    private object? previousThreading;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        fixture = new Harmony("CrossModCompat.Tests.Chests");
        Hook(fixture, typeof(UnityEngine.Object), "get_name", nameof(Name));
        Hook(fixture, typeof(Component), "get_transform", nameof(Transform));
        Hook(fixture, typeof(Component), "get_gameObject", nameof(GameObject));
        Hook(fixture, typeof(Transform), "get_position", nameof(Position));
        Hook(fixture, typeof(Transform), "get_rotation", nameof(Rotation));
        Hook(fixture, typeof(ZNet), "IsServer", nameof(False));
        Hook(fixture, typeof(ZDOMan), "ClientChanged", nameof(Skip));
        Hook(fixture, typeof(ZDOMan), "SetDirtySector", nameof(Skip));
        Hook(fixture, typeof(ZDOMan), "ForceSendZDO", nameof(Skip), [typeof(long), typeof(ZDOID)]);
        Hook(fixture, typeof(Container), "UpdateUseVisual", nameof(Skip));
        Hook(fixture, typeof(PrivateArea), "IsInside", nameof(True), [typeof(Vector3), typeof(float)]);
        Hook(fixture, typeof(Player), "GetCurrentCraftingStation", nameof(NoStation));
        Hook(fixture, typeof(Player), "GetPlayer", nameof(FindPlayer), [typeof(long)]);
        Hook(fixture, typeof(Player), "NoCostCheat", nameof(False));
        Hook(fixture, typeof(ZoneSystem), "GetGlobalKey", nameof(False), [typeof(GlobalKeys)]);
        Hook(
            fixture,
            typeof(Player),
            "Message",
            nameof(Skip),
            [typeof(MessageHud.MessageType), typeof(string), typeof(int), typeof(Sprite), typeof(bool)]
        );
        Hook(fixture, typeof(Time), "get_unscaledTime", nameof(TimeNow));
        Hook(fixture, typeof(SystemInfo), "get_operatingSystem", nameof(OperatingSystem));
        Hook(fixture, typeof(InventoryOwner), "GetOwner", nameof(FindOwner), [typeof(Inventory)]);
        Hook(fixture, typeof(GamePatches), "InvokeRPC", nameof(QueueMuc));
        Hook(fixture, typeof(ZNetView), "InvokeRPC", nameof(Queue), [typeof(long), typeof(string), typeof(object[])]);
        Hook(
            fixture,
            typeof(Inventory),
            "AddItem",
            nameof(Hydrate),
            [typeof(int), typeof(ItemDrop.ItemData), typeof(bool)]
        );
        Hook(fixture, typeof(ZLog), "Log", nameof(Skip), [typeof(object)]);
        Hook(fixture, typeof(ZLog), "LogWarning", nameof(Skip), [typeof(object)]);
        Hook(fixture, typeof(BepInEx.ThreadingHelper), "StartSyncInvoke", nameof(Skip));
        FieldInfo threadingField = AccessTools.Field(typeof(BepInEx.ThreadingHelper), "<Instance>k__BackingField");
        previousThreading = threadingField.GetValue(null);
        threadingField.SetValue(null, Fake<BepInEx.ThreadingHelper>("thread-helper"));
        crafty = typeof(VanillaContainer).Assembly;
        Hook(
            fixture,
            crafty.GetType("AzuCraftyBoxes.Util.Functions.MiscFunctions", true)!,
            "ShouldPrevent",
            nameof(False)
        );
        Type frame = crafty.GetType("AzuCraftyBoxes.Util.Functions.Boxes+QueryFrame", true)!;
        fixture.Patch(
            AccessTools.Method(frame, "Get").MakeGenericMethod(typeof(Player)),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(ChestTests), nameof(Query)))
        );
        ChestSyncPatch.Group.Reset();
        ChestCraftPatch.Group.Reset();
        ChestRegistry.Group.Reset();
        QualityPatch.Group.Reset();
        ChestRegistry.Install(crafty);
        ChestCraftPatch.Install(crafty);
        ChestRegistry.Verify();
        ChestCraftPatch.Verify();

        quick = Assembly.LoadFrom(
            Path.Combine(
                Program.Profile,
                "BepInEx/plugins/Goldenrevolver-Quick_Stack_Store_Sort_Trash_Restock/QuickStackStore.dll"
            )
        );

        ChestSyncPatch.Install(typeof(InventoryPatch).Assembly, quick);
        muc = new Harmony("CrossModCompat.Tests.ChestMUC");
        muc.PatchAll(typeof(InventoryPatch));
        load = AccessTools.Method(typeof(Container), "Load");
        stack = AccessTools.Method(
            quick.GetType("QuickStackStore.QuickStackModule", true)!,
            "QuickStackIntoThisContainer"
        );
        craft = AccessTools.Method(typeof(InventoryGui), "DoCrafting");
        fixture.Patch(craft, transpiler: new HarmonyMethod(AccessTools.Method(typeof(ChestTests), nameof(CraftBody))));
        fixture.Patch(
            AccessTools.Method(typeof(InventoryGui), "UpdateCraftingPanel"),
            transpiler: new HarmonyMethod(AccessTools.Method(typeof(ChestTests), nameof(PanelBody)))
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
            transpiler: new HarmonyMethod(AccessTools.Method(typeof(ChestTests), nameof(AddBody)))
        );

        var impact = Assembly.LoadFrom(
            Path.Combine(Program.Profile, "BepInEx/plugins/MidnightMods-ImpactfulSkills/ImpactfulSkills.dll")
        );

        QualityPatch.Install(impact, crafty, null);

        var config = new ConfigFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "unsaved-chests.cfg"), false)
        {
            SaveOnConfigSet = false,
        };

        Type impactConfig = impact.GetType("ImpactfulSkills.ValConfig", true)!;
        AccessTools
            .Field(impactConfig, "EnableQualityIngredientScaling")
            .SetValue(null, config.Bind("chests", "amount", true));
        AccessTools
            .Field(impactConfig, "ScaleCraftedEquipmentQuality")
            .SetValue(null, config.Bind("chests", "equipment", true));
        Type plugin = crafty.GetType("AzuCraftyBoxes.AzuCraftyBoxesPlugin", true)!;
        AccessTools.Field(plugin, "mRange").SetValue(null, config.Bind("chests", "range", 60f));
        Type toggle = plugin.GetNestedType("Toggle", BindingFlags.Public | BindingFlags.NonPublic)!;

        MethodInfo bind = typeof(ConfigFile)
            .GetMethods()
            .Single(method =>
                method.Name == "Bind"
                && method.IsGenericMethodDefinition
                && method.GetParameters().Length == 3
                && method.GetParameters()[0].ParameterType == typeof(ConfigDefinition)
            );

        object leave = bind.MakeGenericMethod(toggle)
            .Invoke(
                config,
                [new ConfigDefinition("chests", "leave"), Enum.ToObject(toggle, 0), new ConfigDescription("fixture")]
            );

        AccessTools.Field(plugin, "leaveOne").SetValue(null, leave);
        AccessTools
            .Field(plugin, "debugLogsEnabled")
            .SetValue(
                null,
                bind.MakeGenericMethod(toggle)
                    .Invoke(
                        config,
                        [
                            new ConfigDefinition("chests", "debug"),
                            Enum.ToObject(toggle, 0),
                            new ConfigDescription("fixture"),
                        ]
                    )
            );
        AccessTools
            .Field(plugin, "yamlData")
            .SetValue(null, new Dictionary<string, Dictionary<string, List<string>>>());
        Type quickConfig = quick.GetType("QuickStackStore.QSSConfig+QuickStackConfig", true)!;
        AccessTools
            .Field(quickConfig, "QuickStackTrophiesIntoSameContainer")
            .SetValue(null, config.Bind("chests", "trophies", false));
        // Confirm ChestSync + Quality (client-only) like a real startup
        ChestSyncPatch.Verify();
        QualityPatch.Verify();
        Assert.That(
            ChestSyncPatch.Group.Enabled && QualityPatch.Group.Enabled == !Guard.KnownServerBuild(),
            "chest groups confirmed for this role"
        );
        previousMan = ZDOMan.instance;
        previousNet = ZNet.instance;
        previousZone = ZoneSystem.instance;
        previousPlayer = Player.m_localPlayer;
        previousRouted = AccessTools.Field(typeof(ZRoutedRpc), "s_instance").GetValue(null);
        man = (ZDOMan)FormatterServices.GetUninitializedObject(typeof(ZDOMan));
        AccessTools.Field(typeof(ZDOMan), "s_instance").SetValue(null, man);
        Peer(100);
        AccessTools.Field(typeof(ZNet), "m_instance").SetValue(null, Fake<ZNet>("net"));
        AccessTools.Field(typeof(ZoneSystem), "s_instance").SetValue(null, Fake<ZoneSystem>("zone"));
        AccessTools
            .Field(typeof(ZRoutedRpc), "s_instance")
            .SetValue(null, FormatterServices.GetUninitializedObject(typeof(ZRoutedRpc)));
        player = Fake<Player>("player");
        SetView(typeof(Player), player, View(100));
        SetView(typeof(Character), player, View(100));
        AccessTools.Field(typeof(Player), "m_localPlayer").SetValue(null, player);
        AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(player, PlayerInventory());
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        ChestRegistry.Reset();
        fixture?.UnpatchSelf();
        muc?.UnpatchSelf();
        ChestRegistry.Group.Reset();
        ChestSyncPatch.Group.Reset();
        ChestCraftPatch.Group.Reset();
        QualityPatch.Group.Reset();
        AccessTools.Field(typeof(ZDOMan), "s_instance").SetValue(null, previousMan);
        AccessTools.Field(typeof(ZNet), "m_instance").SetValue(null, previousNet);
        AccessTools.Field(typeof(ZoneSystem), "s_instance").SetValue(null, previousZone);
        AccessTools.Field(typeof(Player), "m_localPlayer").SetValue(null, previousPlayer);
        AccessTools.Field(typeof(ZRoutedRpc), "s_instance").SetValue(null, previousRouted);
        AccessTools
            .Field(typeof(BepInEx.ThreadingHelper), "<Instance>k__BackingField")
            .SetValue(null, previousThreading);
    }

    [SetUp]
    public void SetUp()
    {
        ChestRegistry.Reset();
        Peer(100);
        now = 0;
        outputs = 0;
        failOutput = false;
        genericCraft = false;
        arriving = null;
        panelRecipe = null;
        panelCraftable = null;
        messages.Clear();
        additions.Clear();
        nearby.Clear();
        player.GetInventory().GetAllItems().Clear();
    }

    [Test]
    public void RemoteOwnerReceivesQuickStackWithoutOwnershipTransferTest() =>
        RemoteOwnerReceivesQuickStackWithoutOwnershipTransfer();

    [Test]
    public void OwnerLossReleasesUseAndRestoresLoadingAndQuickStackTest() =>
        OwnerLossReleasesUseAndRestoresLoadingAndQuickStack();

    [Test]
    public void ClosingAsNonOwnerClearsOnlyLocalUseTest() => ClosingAsNonOwnerClearsOnlyLocalUse();

    [Test]
    public void OwnerActiveEditsStillBlockLoadingTest() => OwnerActiveEditsStillBlockLoading();

    // The game only looks for new items once a second
    [Test]
    public void ChestOpenedRightAfterSomebodyElseShowsTheirItems()
    {
        Container chest = Chest(100);
        Payload(chest, "wood", 7);
        load.Invoke(chest, null);
        Payload(chest, "wood", 10);
        chest.SetInUse(true);
        Assert.That(
            chest.GetInventory().CountItems("wood") == 10 && chest.IsInUse(),
            $"opened with {chest.GetInventory().CountItems("wood")} wood instead of 10"
        );
    }

    // The game only saves a chest by itself when it's yours
    [Test]
    [ClientOnly]
    public void PlansArePaidForFromSomebodyElsesChest()
    {
        var plans = Assembly.LoadFrom(
            Path.Combine(Program.Profile, "BepInEx/plugins/PlanBuild/PlanBuild/PlanBuild.dll")
        );

        Type piece = plans.GetType("PlanBuild.Plans.PlanPiece", true)!;
        Type inventory = plans.GetType("PlanBuild.ModCompat.PatcherAzuCraftyBoxes+AzuCraftyBoxesInventory", true)!;
        ((IDictionary)AccessTools.Field(inventory, "resource_prefab_mapping").GetValue(null))["wood"] = "Wood";
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        load.Invoke(chest, null);

        ItemDrop wood = Fake<ItemDrop>("wood");
        wood.m_itemData = Item("wood", 1);
        Piece original = Fake<Piece>("target");
        original.m_resources = [new Piece.Requirement { m_amount = 2, m_resItem = wood }];

        object plan = AccessTools
            .Method(typeof(ChestTests), nameof(Fake))
            .MakeGenericMethod(piece)
            .Invoke(null, ["plan"]);

        AccessTools.Field(piece, "originalPiece").SetValue(plan, original);
        AccessTools.Field(piece, "m_nView").SetValue(plan, View(100));

        var delivery = new Harmony("CrossModCompat.Tests.Plans");
        PlanChestPatch.Group.Reset();

        try
        {
            Hook(delivery, typeof(ZNetView), "InvokeRPC", nameof(Skip), [typeof(string), typeof(object[])]);
            Hook(delivery, typeof(Piece), "FreeBuildKey", nameof(Skip));
            PlanChestPatch.Prepare(plans, crafty);
            PlanChestPatch.Verify();
            object source = Activator.CreateInstance(inventory, Adapter(chest));
            Assert.That(AccessTools.Method(piece, "AddAllMaterials").Invoke(plan, [source]), Is.True);
        }
        finally
        {
            PlanChestPatch.Group.Reset();
            delivery.UnpatchSelf();
        }

        var saved = new Inventory("saved", null, 5, 3);
        saved.Load(new ZPackage(ChestZdo(chest).GetByteArray(ZDOVars.s_items)));
        Assert.That(saved.CountItems("wood"), Is.EqualTo(8));
    }

    [Test]
    [ClientOnly]
    public void CraftWaitsForOwnerGrantAndCurrentChestDataTest() => CraftWaitsForOwnerGrantAndCurrentChestData();

    [Test]
    [ClientOnly]
    public void FailedOutputRollsBackHandedOffChestAndPlayerInventoryTest() =>
        FailedOutputRollsBackHandedOffChestAndPlayerInventory();

    [Test]
    [ClientOnly]
    public void OrdinaryIngredientsUseOwnerSideConsumptionAndSaveTest() =>
        OrdinaryIngredientsUseOwnerSideConsumptionAndSave();

    [Test]
    [ClientOnly]
    public void RefreshInvalidatesSameFrameInventoryBankTest() => RefreshInvalidatesSameFrameInventoryBank(crafty);

    [Test]
    [ClientOnly]
    public void GrantAndOwnershipWaitForPromisedDataRevisionTest() => GrantAndOwnershipWaitForPromisedDataRevision();

    [Test]
    [ClientOnly]
    public void EverySelectedChestMustGrantBeforeSplitConsumptionTest() =>
        EverySelectedChestMustGrantBeforeSplitConsumption();

    [Test]
    [ClientOnly]
    public void IngredientTierDecidesWhichChestGrantsTest() => IngredientTierDecidesWhichChestGrants();

    [Test]
    [ClientOnly]
    public void WaitingForAChestNeverSwitchesToAnotherQuality()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        // Whoever crafts first uses up the plain wood
        Payload(chest, "wood", 10, quality: 2);
        Grant(chest, messages[0]);
        ChestCraftPatch.ReceiveReply(chest, 200L, Fresh((ZPackage)messages.Last().Arguments[0]));
        craft.Invoke(gui, [player]);
        Assert.That(
            ChestCraftPatch.pending == null && outputs == 0 && chest.GetInventory().CountItems("wood") == 10,
            "the better wood stays in the chest"
        );
        craft.Invoke(gui, [player]);
        Assert.That(
            outputs == 1 && chest.GetInventory().CountItems("wood") == 5,
            "the next press uses it, because the panel shows it by then"
        );
    }

    [Test]
    [ClientOnly]
    public void DeferredUpdateRecipeKeepsCraftingTimerActiveTest() => DeferredUpdateRecipeKeepsCraftingTimerActive();

    [Test]
    [ClientOnly]
    public void ConsumptionExcludesNewRemoteSourcesWithoutChangingPreviewTest() =>
        ConsumptionExcludesNewRemoteSourcesWithoutChangingPreview();

    [Test]
    [ClientOnly]
    public void RefreshedCraftingPanelStillCountsRemoteChestsTest() => RefreshedCraftingPanelStillCountsRemoteChests();

    [Test]
    [ClientOnly]
    public void ForgedReplyCannotAuthorizeOutputTest() => ForgedReplyCannotAuthorizeOutput();

    [Test]
    [ClientOnly]
    public void CancellingDuringHandoffCannotCraftAfterLateReplyTest() =>
        CancellingDuringHandoffCannotCraftAfterLateReply();

    [Test]
    public void OwnerExplainsDenialsAndRedirectsUnanswerableRequestsTest() =>
        OwnerExplainsDenialsAndRedirectsUnanswerableRequests();

    [Test]
    public void OwnerMovesItsCopyAboveEqualOrNewerRevisionTest() => OwnerMovesItsCopyAboveEqualOrNewerRevision();

    [Test]
    public void EveryLoadedChestAnswersHandoffsTest() => EveryLoadedChestAnswersHandoffs();

    [Test]
    public void ResetAndDestroyedViewsUnloadChestsWithoutErrorsTest() =>
        ResetAndDestroyedViewsUnloadChestsWithoutErrors();

    [Test]
    public void WardPermissionsAuthorizeRequesterWithoutLocalPlayerTest() =>
        WardPermissionsAuthorizeRequesterWithoutLocalPlayer();

    [Test]
    [ClientOnly]
    public void RequestToFormerOwnerResentToCurrentOwnerTest() => RequestToFormerOwnerResentToCurrentOwner();

    [Test]
    [ClientOnly]
    public void DivergentGrantedPayloadCancelsBeforeConsumptionTest() =>
        DivergentGrantedPayloadCancelsBeforeConsumption();

    [Test]
    [ClientOnly]
    public void DenialCancelsWithOwnerReasonTest() => DenialCancelsWithOwnerReason();

    [Test]
    [ClientOnly]
    public void CraftingPeerDeniesItsPlannedAndGrantedChestsTest() => CraftingPeerDeniesItsPlannedAndGrantedChests();

    [Test]
    [ClientOnly]
    public void SingleIngredientRecipesHandOffOnlyCraftySourceTest() =>
        SingleIngredientRecipesHandOffOnlyCraftySource();

    [Test]
    [ClientOnly]
    public void UnloadedChestCancelsWaitingCraftTest() => UnloadedChestCancelsWaitingCraft();

    [Test]
    [ClientOnly]
    public void HandoffTimeoutCancelsBeforeConsumptionTest() => HandoffTimeoutCancelsBeforeConsumption();

    [Test]
    [ClientOnly]
    public void CompatEventsReceivesCraftAndOperationCallbacksTest() =>
        CompatEventsReceivesCraftAndOperationCallbacks();

    [Test]
    public void OwnerReadsCraftySettingsTest() => OwnerReadsCraftySettings(crafty);

    [Test]
    public void SyncStopsWithoutRegistryTest() => SyncStopsWithoutRegistry(crafty, quick);

    private static object? Invoke(Type type, string method, params object?[] arguments) =>
        AccessTools.Method(type, method).Invoke(null, arguments);

    // Copy bytes with pos reset to 0
    private static ZPackage Fresh(ZPackage packet) => new ZPackage(packet.GetArray());

    private static void OwnerReadsCraftySettings(Assembly crafty)
    {
        Type plugin = crafty.GetType("AzuCraftyBoxes.AzuCraftyBoxesPlugin", true)!;
        var range = (ConfigEntry<float>)AccessTools.Field(plugin, "mRange").GetValue(null);
        var leave = (ConfigEntryBase)AccessTools.Field(plugin, "leaveOne").GetValue(null);
        float previousRange = range.Value;
        object previousLeave = leave.BoxedValue;
        try
        {
            range.Value = 25f;
            leave.BoxedValue = Enum.ToObject(leave.SettingType, 1);
            // Servers call this via ChestRegistry even without crafting hooks
            ChestHandoff.Prepare(crafty);
            Assert.That(
                CraftyAccess.Range == 25f && CraftyAccess.LeavingOne,
                "The chest owner did not read Crafty's settings."
            );
            // Wrong types/staticness on mRange & leaveOne should fall back to defaults instead of throwing
            Assembly unusable = UnusableCrafty();
            CraftyAccess.ResolveSettings(unusable);
            Assert.That(
                CraftyAccess.Range == 60f && !CraftyAccess.LeavingOne,
                "Unusable Crafty settings did not read as Crafty's defaults."
            );

            try
            {
                CraftyAccess.Resolve(unusable);
                throw new Exception("The crafting hooks accepted unusable Crafty settings.");
            }
            catch (MissingFieldException) { }
        }
        finally
        {
            range.Value = previousRange;
            leave.BoxedValue = previousLeave;
            ChestHandoff.Prepare(crafty);
        }
    }

    private static Assembly UnusableCrafty()
    {
        AssemblyBuilder assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(
            new AssemblyName("UnusableCrafty"),
            AssemblyBuilderAccess.Run
        );

        TypeBuilder plugin = assembly
            .DefineDynamicModule("UnusableCrafty")
            .DefineType("AzuCraftyBoxes.AzuCraftyBoxesPlugin", TypeAttributes.Public);

        plugin.DefineField("mRange", typeof(ConfigEntry<int>), FieldAttributes.Public | FieldAttributes.Static);
        plugin.DefineField("leaveOne", typeof(ConfigEntry<DayOfWeek>), FieldAttributes.Public);
        plugin.CreateType();
        return assembly;
    }

    private static void SyncStopsWithoutRegistry(Assembly crafty, Assembly quick)
    {
        var errors = new List<string>();
        using var logs = LogScope.Capture(error: errors.Add);

        try
        {
            ChestCraftPatch.Group.Reset();
            ChestSyncPatch.Group.Reset();
            ChestSyncPatch.Install(typeof(InventoryPatch).Assembly, quick);
            ChestRegistry.Group.Reset();
            ChestSyncPatch.Verify();
            Assert.That(
                errors.Count == 1
                    && errors[0].StartsWith("Chests: NOT APPLIED")
                    && errors[0].Contains("Chests.Registry is not applied"),
                "Chest sync confirmed without the chest registry: " + string.Join(Environment.NewLine, errors)
            );
            Assert.That(
                !Harmony.HasAnyPatches(ChestSyncPatch.Group.Owner),
                "Chest sync kept hooks without the registry."
            );
            _ = Assert.Catch<InvalidOperationException>(
                () => ChestSyncPatch.Install(typeof(InventoryPatch).Assembly, quick),
                "Chest sync prepared without the chest registry."
            );
        }
        finally
        {
            ChestRegistry.Group.Reset();
            ChestSyncPatch.Group.Reset();
            ChestCraftPatch.Group.Reset();
            ChestRegistry.Install(crafty);
            ChestCraftPatch.Install(crafty);
            ChestRegistry.Verify();
            ChestCraftPatch.Verify();
            ChestSyncPatch.Install(typeof(InventoryPatch).Assembly, quick);
            ChestSyncPatch.Verify();
        }
    }

    private static void Peer(long peer)
    {
        AccessTools.Field(typeof(ZDOMan), "m_sessionID").SetValue(man, peer);

        foreach (ZDO zdo in zdos)
            zdo.SetOwnerInternal(zdo.GetOwner());
    }

    private static Container[] Requested() =>
        ChestCraftPatch.pending!.Requests.Select(request => request.Chest).ToArray();

    private static long Nonce((long Target, string Method, object[] Arguments) request) =>
        new ZPackage(((ZPackage)request.Arguments[0]).GetArray()).ReadLong();

    private static (long Nonce, byte Status, string Reason, uint Revision, string Hash, long Owner) LastReply()
    {
        var packet = new ZPackage(((ZPackage)messages.Last().Arguments[0]).GetArray());
        return (
            packet.ReadLong(),
            packet.ReadByte(),
            packet.ReadString(),
            packet.ReadUInt(),
            packet.ReadString(),
            packet.ReadLong()
        );
    }

    private static ZPackage Reply(long nonce, byte status, string reason, uint revision, string hash, long owner)
    {
        var packet = new ZPackage();
        packet.Write(nonce);
        packet.Write(status);
        packet.Write(reason);
        packet.Write(revision);
        packet.Write(hash);
        packet.Write(owner);
        return packet;
    }

    private static void Ask(Container chest, long sender, long nonce, long playerId, uint revision = 0)
    {
        var packet = new ZPackage();
        packet.Write(nonce);
        packet.Write(playerId);
        packet.Write(revision);
        ChestHandoff.ReceiveRequest(chest, sender, Fresh(packet));
    }

    // Remote owner is another process, shouldn't see our local pending craft
    private static void Grant(
        Container chest,
        (long Target, string Method, object[] Arguments) request,
        long owner = 200
    )
    {
        using var noCraft = ScopedOverride.NoPendingCraft();

        try
        {
            Peer(owner);
            ChestHandoff.ReceiveRequest(chest, 100L, Fresh((ZPackage)request.Arguments[0]));
        }
        finally
        {
            Peer(100);
        }
    }

    private static void ChestSync(Container chest) => load.Invoke(chest, null);

    private static VanillaContainer Adapter(Container chest)
    {
        var adapter = new VanillaContainer(chest);
        AccessTools.Field(typeof(VanillaContainer), "_prefabName").SetValue(adapter, "chest");
        return adapter;
    }

    private static T Fake<T>(string name)
        where T : UnityEngine.Object
    {
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(value, new IntPtr(++id));
        names[value] = name;
        return value;
    }

    private static void SetView(Type type, object target, ZNetView view) =>
        AccessTools.Field(type, "m_nview").SetValue(target, view);

    private static ZNetView View(long owner)
    {
        ZNetView view = Fake<ZNetView>("view");
        var zdo = (ZDO)FormatterServices.GetUninitializedObject(typeof(ZDO));
        zdo.m_uid = new ZDOID(100, ++id);
        zdo.SetOwner(owner);
        zdos.Add(zdo);
        zdo.Set(ZDOVars.s_playerID, 700L);
        SetViewZdo(view, zdo);
        FieldInfo functions = AccessTools.Field(typeof(ZNetView), "m_functions");
        functions.SetValue(view, Activator.CreateInstance(functions.FieldType));
        return view;
    }

    private static void SetViewZdo(ZNetView view, ZDO zdo) =>
        AccessTools.Field(typeof(ZNetView), "m_zdo").SetValue(view, zdo);

    private static ZNetView ViewOf(Container chest)
    {
        ZNetView? view = ChestRegistry.View(chest);
        return view != null ? view : throw new Exception("chest has no view");
    }

    private static ZDO ChestZdo(Container chest) =>
        ((ZNetView)AccessTools.Field(typeof(Container), "m_nview").GetValue(chest)).GetZDO();

    private static Container Chest(long owner)
    {
        Container chest = Fake<Container>("chest");
        SetView(typeof(Container), chest, View(owner));
        AccessTools.Field(typeof(Container), "m_inventory").SetValue(chest, new Inventory("chest", null, 5, 3));
        AccessTools.Field(typeof(Container), "m_width").SetValue(chest, 5);
        AccessTools.Field(typeof(Container), "m_height").SetValue(chest, 3);
        AccessTools.Field(typeof(Container), "m_lastRevision").SetValue(chest, uint.MaxValue);
        AccessTools.Field(typeof(Container), "m_privacy").SetValue(chest, Container.PrivacySetting.Public);
        chest.m_openEffects = new EffectList();
        chest.m_closeEffects = new EffectList();
        owners[chest.GetInventory()] = new ContainerInventoryOwner(chest);
        ChestRegistry.Track(chest);
        return chest;
    }

    private static Inventory PlayerInventory()
    {
        var inventory = new Inventory("player", null, 8, 4);
        owners[inventory] = new PlayerOwner(inventory, View(100));
        return inventory;
    }

    private static ItemDrop.ItemData Item(string name, int amount)
    {
        var item = new ItemDrop.ItemData
        {
            m_shared = new ItemDrop.ItemData.SharedData
            {
                m_name = name,
                m_maxStackSize = 50,
                m_maxQuality = 3,
            },
            m_stack = amount,
            m_quality = 1,
            m_gridPos = new Vector2i(0, 0),
            m_dropPrefab = Fake<GameObject>(name),
        };

        prototypes[name.GetStableHashCode()] = item;
        return item;
    }

    private static void Payload(Container chest, string name, int count, int quality = 1)
    {
        var inventory = new Inventory("payload", null, 5, 3);
        ItemDrop.ItemData item = Item(name, count);
        item.m_quality = quality;
        inventory.GetAllItems().Add(item);
        var packet = new ZPackage();
        inventory.Save(packet);
        ChestZdo(chest).Set(ZDOVars.s_items, packet.GetArray());
    }

    private static int Stack(Container chest) =>
        (int)
            stack.Invoke(
                null,
                [
                    null!,
                    player.GetInventory().GetAllItems().ToList(),
                    player.GetInventory(),
                    chest.GetInventory(),
                    false,
                ]
            );

    private static InventoryGui Gui()
    {
        InventoryGui gui = Fake<InventoryGui>("gui");
        Recipe recipe = Fake<Recipe>("recipe");
        ItemDrop input = Fake<ItemDrop>("wood");
        input.m_itemData = Item("wood", 1);
        recipe.m_resources = [new Piece.Requirement { m_resItem = input, m_amount = 5 }];
        recipe.m_item = Fake<ItemDrop>("output");
        recipe.m_item.m_itemData = Item("output", 1);
        AccessTools.Field(typeof(InventoryGui), "m_craftRecipe").SetValue(gui, recipe);
        AccessTools.Field(typeof(InventoryGui), "m_craftTimer").SetValue(gui, 2f);
        return gui;
    }

    private static IEnumerable<CodeInstruction> CraftBody(IEnumerable<CodeInstruction> _) =>
        new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldarg_1),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ChestTests), nameof(CraftOutput))),
            new CodeInstruction(OpCodes.Ret),
        };

    private static void CraftOutput(InventoryGui gui, Player value)
    {
        if (
            value.GetInventory().AddItem("output", 1, 1, 0, 0L, "", new Vector2i(-1, -1), false, false, false) == null
            || !genericCraft
        )
            return;

        var recipe = (Recipe)AccessTools.Field(typeof(InventoryGui), "m_craftRecipe").GetValue(gui);

        // New chest enters range after planning, closer than the planned one
        if (arriving != null)
            nearby.Insert(0, arriving);

        Assembly crafty = typeof(VanillaContainer).Assembly;
        Type frame = crafty.GetType("AzuCraftyBoxes.Util.Functions.Boxes+QueryFrame", true)!;

        object containers = AccessTools
            .Method(frame, "Get")
            .MakeGenericMethod(typeof(Player))
            .Invoke(null, [value, 60f]);

        Invoke(
            crafty.GetType("AzuCraftyBoxes.Util.Functions.MiscFunctions", true)!,
            "ProcessRequirements",
            recipe.m_resources,
            1,
            value.GetInventory(),
            containers,
            -1,
            1,
            null
        );

        // Vanilla refreshes the crafting panel right after consuming mats
        if (panelRecipe != null)
            AccessTools.Method(typeof(InventoryGui), "UpdateCraftingPanel").Invoke(gui, [false]);
    }

    private static IEnumerable<CodeInstruction> PanelBody(IEnumerable<CodeInstruction> _) =>
        new[]
        {
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ChestTests), nameof(PanelRecipes))),
            new CodeInstruction(OpCodes.Ret),
        };

    private static void PanelRecipes()
    {
        if (panelRecipe == null)
            return;

        Type check = typeof(VanillaContainer).Assembly.GetType(
            "AzuCraftyBoxes.Patches.PlayerHaveRequirementsPatchRBoolInt",
            true
        )!;

        panelCraftable = (bool)Invoke(check, "HaveRequirementItems", Player.m_localPlayer, panelRecipe, false, 1, 1)!;
    }

    private static IEnumerable<CodeInstruction> AddBody(IEnumerable<CodeInstruction> _) =>
        new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ChestTests), nameof(AddOutput))),
            new CodeInstruction(OpCodes.Ret),
        };

    private static ItemDrop.ItemData? AddOutput(Inventory inventory)
    {
        if (failOutput)
            return null;

        ItemDrop.ItemData item = Item("output", 1);
        inventory.GetAllItems().Add(item);
        outputs++;
        return item;
    }

    private static void Hook(Harmony harmony, Type type, string method, string prefix, Type[]? arguments = null) =>
        harmony.Patch(
            AccessTools.Method(type, method, arguments),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(ChestTests), prefix))
        );

    private static bool Skip() => false;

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

    private static bool Name(UnityEngine.Object __instance, ref string __result)
    {
        __result = names.TryGetValue(__instance, out string? name) ? name : "fixture";
        return false;
    }

    private static bool Transform(ref Transform __result)
    {
        __result = Fake<Transform>("transform");
        return false;
    }

    private static bool GameObject(Component __instance, ref GameObject __result)
    {
        __result = Fake<GameObject>(names[__instance]);
        return false;
    }

    private static bool Position(ref Vector3 __result)
    {
        __result = Vector3.zero;
        return false;
    }

    private static bool Rotation(ref Quaternion __result)
    {
        __result = Quaternion.identity;
        return false;
    }

    private static bool NoStation(ref CraftingStation __result)
    {
        __result = null!;
        return false;
    }

    private static bool FindPlayer(long __0, ref Player __result)
    {
        __result = __0 == 700 ? player : null!;
        return false;
    }

    private static bool TimeNow(ref float __result)
    {
        __result = now;
        return false;
    }

    private static bool OperatingSystem(ref string __result)
    {
        __result = "offline";
        return false;
    }

    private static bool FindOwner(Inventory __0, ref InventoryOwner __result)
    {
        __result = owners.TryGetValue(__0, out InventoryOwner? owner) ? owner : null!;
        return false;
    }

    private static bool Queue(long __0, string __1, object[] __2)
    {
        messages.Add((__0, __1, __2));
        return false;
    }

    private static bool QueueMuc(IPackage __2)
    {
        additions.Add((RequestChestAdd)__2);
        return false;
    }

    private static bool Query(ref List<IContainer> __result)
    {
        __result = nearby;
        return false;
    }

    private static bool Hydrate(Inventory __instance, int __0, ItemDrop.ItemData __1, ref bool __result)
    {
        ItemDrop.ItemData prototype = prototypes[__0];
        __1.m_shared = prototype.m_shared;
        __1.m_dropPrefab = prototype.m_dropPrefab;
        __instance.GetAllItems().Add(__1);
        __result = true;
        return false;
    }

    private static void RemoteOwnerReceivesQuickStackWithoutOwnershipTransfer()
    {
        Container chest = Chest(200);
        chest.GetInventory().GetAllItems().Add(Item("wood", 10));
        player.GetInventory().GetAllItems().Add(Item("wood", 5));
        InventoryPatch.AddItemPostfix(player.GetInventory());
        Assert.That(Stack(chest) == 1 && additions.Count == 1 && !chest.IsOwner(), "remote request");
        var authoritative = new Inventory("owner", null, 5, 3);
        authoritative.GetAllItems().Add(Item("wood", 10));
        Assert.That(
            ContainerRPCHandler.RequestItemAdd(authoritative, additions[0]).Success
                && authoritative.CountItems("wood") == 15,
            "owner deposit"
        );
    }

    private static void OwnerLossReleasesUseAndRestoresLoadingAndQuickStack()
    {
        Container chest = Chest(100);
        chest.SetInUse(true);
        ChestZdo(chest).SetOwner(200);
        Payload(chest, "wood", 10);
        player.GetInventory().GetAllItems().Add(Item("wood", 5));
        InventoryPatch.AddItemPostfix(player.GetInventory());
        Assert.That((bool)load.Invoke(chest, null) && !chest.IsInUse(), "non-owner MUC refresh released flag");
        Assert.That(Adapter(chest).ItemCount("wood") == 10 && Stack(chest) == 1, "both consumers restored");
    }

    private static void ClosingAsNonOwnerClearsOnlyLocalUse()
    {
        Container chest = Chest(100);
        chest.SetInUse(true);
        ChestZdo(chest).Set(ZDOVars.s_inUse, 1);
        ChestZdo(chest).SetOwner(200);
        uint before = ChestZdo(chest).DataRevision;
        chest.SetInUse(false);
        Assert.That(
            !chest.IsInUse() && ChestZdo(chest).DataRevision == before && ChestZdo(chest).GetInt(ZDOVars.s_inUse) == 1,
            "network state retained"
        );
    }

    private static void OwnerActiveEditsStillBlockLoading()
    {
        Container chest = Chest(100);
        chest.GetInventory().GetAllItems().Add(Item("wood", 7));
        chest.SetInUse(true);
        Payload(chest, "wood", 10);
        Assert.That(
            !(bool)load.Invoke(chest, null) && chest.GetInventory().CountItems("wood") == 7 && chest.IsInUse(),
            "active edits protected"
        );
    }

    private static void CraftWaitsForOwnerGrantAndCurrentChestData()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        Assert.That(
            outputs == 0 && chest.GetInventory().CountItems("wood") == 10 && messages.Count == 1,
            "no output or consumption before grant"
        );
        Grant(chest, messages[0]);
        craft.Invoke(gui, [player]);
        Assert.That(outputs == 0, "waits for owner reply");
        (long Target, string Method, object[] Arguments) reply = messages.Last();
        ChestCraftPatch.ReceiveReply(chest, 200L, Fresh((ZPackage)reply.Arguments[0]));
        craft.Invoke(gui, [player]);
        Assert.That(
            outputs == 1 && chest.GetInventory().CountItems("wood") == 5 && chest.IsOwner(),
            "authoritative craft consumed once"
        );
        var saved = new Inventory("saved", null, 5, 3);
        saved.Load(new ZPackage(ChestZdo(chest).GetByteArray(ZDOVars.s_items)));
        Assert.That(saved.CountItems("wood") == 5, "owner payload saved");
    }

    private static void FailedOutputRollsBackHandedOffChestAndPlayerInventory()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        Grant(chest, messages[0]);
        ChestCraftPatch.ReceiveReply(chest, 200L, Fresh((ZPackage)messages.Last().Arguments[0]));
        failOutput = true;
        craft.Invoke(gui, [player]);
        Assert.That(
            outputs == 0
                && chest.GetInventory().CountItems("wood") == 10
                && player.GetInventory().CountItems("output") == 0,
            "rollback"
        );
    }

    private static void OrdinaryIngredientsUseOwnerSideConsumptionAndSave()
    {
        genericCraft = true;
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        InventoryGui gui = Gui();
        var recipe = (Recipe)AccessTools.Field(typeof(InventoryGui), "m_craftRecipe").GetValue(gui);
        recipe.m_resources[0].m_resItem.m_itemData.m_shared.m_maxQuality = 1;
        player.GetInventory().GetAllItems().Add(Item("wood", 2));
        craft.Invoke(gui, [player]);
        Assert.That(outputs == 0, "ordinary craft waits");
        Grant(chest, messages[0]);
        ChestCraftPatch.ReceiveReply(chest, 200L, Fresh((ZPackage)messages.Last().Arguments[0]));
        craft.Invoke(gui, [player]);
        Assert.That(
            outputs == 1
                && chest.IsOwner()
                && chest.GetInventory().CountItems("wood") == 7
                && player.GetInventory().CountItems("wood") == 0,
            "actual Crafty removed split ingredients"
        );
        var saved = new Inventory("saved", null, 5, 3);
        saved.Load(new ZPackage(ChestZdo(chest).GetByteArray(ZDOVars.s_items)));
        Assert.That(saved.CountItems("wood") == 7, "actual owner payload saved");
    }

    private static void RefreshInvalidatesSameFrameInventoryBank(Assembly crafty)
    {
        Type bank = crafty.GetType("AzuCraftyBoxes.Util.Functions.UiItemBank", true)!;
        Container chest = Chest(100);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        ChestCraftPatch.InvalidateQuery();
        Invoke(bank, "Begin", nearby);
        Assert.That((int)Invoke(bank, "GetTotalAnyQuality", "wood")! == 10, "cached preview");
        Payload(chest, "wood", 4);
        ChestSync(chest);
        ChestCraftPatch.InvalidateQuery();
        Invoke(bank, "Begin", nearby);
        Assert.That((int)Invoke(bank, "GetTotalAnyQuality", "wood")! == 4, "refreshed same-frame count");
    }

    private static void GrantAndOwnershipWaitForPromisedDataRevision()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        uint revision = ChestZdo(chest).DataRevision;
        ChestCraftPatch.ReceiveReply(chest, 200L, Fresh(Reply(Nonce(messages[0]), 0, "", revision + 1, "", 100L)));
        ChestZdo(chest).SetOwner(100);
        craft.Invoke(gui, [player]);
        Assert.That(outputs == 0 && ChestCraftPatch.pending != null, "waits for payload");
        Payload(chest, "wood", 12);
        craft.Invoke(gui, [player]);
        Assert.That(outputs == 1 && chest.GetInventory().CountItems("wood") == 7, "latest payload consumed");
    }

    private static void EverySelectedChestMustGrantBeforeSplitConsumption()
    {
        Container first = Chest(200);
        Container second = Chest(200);
        Payload(first, "wood", 2);
        Payload(second, "wood", 4);
        ChestSync(first);
        ChestSync(second);
        nearby.Add(Adapter(first));
        nearby.Add(Adapter(second));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        Assert.That(messages.Count == 2 && outputs == 0, "two requests");
        (long Target, string Method, object[] Arguments)[] requests = messages.ToArray();
        Grant(first, requests[0]);
        ChestCraftPatch.ReceiveReply(first, 200L, Fresh((ZPackage)messages.Last().Arguments[0]));
        craft.Invoke(gui, [player]);
        Assert.That(outputs == 0 && first.GetInventory().CountItems("wood") == 2, "partial grant cannot consume");
        Grant(second, requests[1]);
        ChestCraftPatch.ReceiveReply(second, 200L, Fresh((ZPackage)messages.Last().Arguments[0]));
        craft.Invoke(gui, [player]);
        Assert.That(
            outputs == 1 && first.GetInventory().CountItems("wood") + second.GetInventory().CountItems("wood") == 1,
            "consumed five once"
        );
    }

    // ImpactfulSkills picks lowest tier that covers the full need; Crafty alone would just grab from chest 1
    private static void IngredientTierDecidesWhichChestGrants()
    {
        Container higher = Chest(200);
        Container lower = Chest(200);
        Payload(higher, "wood", 10, quality: 2);
        Payload(lower, "wood", 10);
        ChestSync(higher);
        ChestSync(lower);
        nearby.Add(Adapter(higher));
        nearby.Add(Adapter(lower));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        Assert.That(
            messages.Count == 1 && Requested().Single() == lower,
            "only the chest with the covering tier requested"
        );
        Grant(lower, messages[0]);
        ChestCraftPatch.ReceiveReply(lower, 200L, Fresh((ZPackage)messages.Last().Arguments[0]));
        craft.Invoke(gui, [player]);
        Assert.That(
            outputs == 1
                && lower.GetInventory().CountItems("wood") == 5
                && higher.GetInventory().CountItems("wood") == 10,
            "consumed only the lower tier"
        );
    }

    private static void DeferredUpdateRecipeKeepsCraftingTimerActive()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        FieldInfo timer = AccessTools.Field(typeof(InventoryGui), "m_craftTimer");
        timer.SetValue(gui, -1f);
        ChestCraftPatch.KeepTimer(gui);
        Assert.That(
            (float)timer.GetValue(gui) == 2f && !ChestCraftPatch.Update(gui),
            "timer remains active while waiting"
        );
        ChestCraftPatch.Cancel();
        Assert.That((float)timer.GetValue(gui) == -1f, "cancel ends timer");
    }

    private static void ConsumptionExcludesNewRemoteSourcesWithoutChangingPreview()
    {
        genericCraft = true;
        Container owned = Chest(100);
        Container remote = Chest(200);
        Payload(owned, "wood", 10);
        Payload(remote, "wood", 10);
        ChestSync(owned);
        ChestSync(remote);
        nearby.Add(Adapter(owned));
        InventoryGui gui = Gui();
        ((Recipe)AccessTools.Field(typeof(InventoryGui), "m_craftRecipe").GetValue(gui))
            .m_resources[0]
            .m_resItem
            .m_itemData
            .m_shared
            .m_maxQuality = 1;
        arriving = Adapter(remote);
        craft.Invoke(gui, [player]);
        Assert.That(
            outputs == 1
                && messages.Count == 0
                && owned.GetInventory().CountItems("wood") == 5
                && remote.GetInventory().CountItems("wood") == 10,
            "consumed a remote chest that joined after planning"
        );
        Assert.That(nearby.Count == 2, "consumption filter changed the preview cache");
    }

    private static void RefreshedCraftingPanelStillCountsRemoteChests()
    {
        genericCraft = true;
        Container owned = Chest(100);
        Container remote = Chest(200);
        Payload(owned, "wood", 10);
        Payload(remote, "stone", 5);
        ChestSync(owned);
        ChestSync(remote);
        nearby.Add(Adapter(owned));
        nearby.Add(Adapter(remote));
        InventoryGui gui = Gui();
        ((Recipe)AccessTools.Field(typeof(InventoryGui), "m_craftRecipe").GetValue(gui))
            .m_resources[0]
            .m_resItem
            .m_itemData
            .m_shared
            .m_maxQuality = 1;
        ItemDrop stone = Fake<ItemDrop>("stone");
        stone.m_itemData = Item("stone", 1);
        stone.m_itemData.m_shared.m_maxQuality = 1;
        panelRecipe = Fake<Recipe>("stone-recipe");
        panelRecipe.m_resources = [new Piece.Requirement { m_resItem = stone, m_amount = 3 }];
        craft.Invoke(gui, [player]);
        Assert.That(
            outputs == 1
                && owned.GetInventory().CountItems("wood") == 5
                && remote.GetInventory().CountItems("stone") == 5,
            "crafted from the owned chest only"
        );
        Assert.That(
            panelCraftable == true,
            "recipe backed by another player's chest stays craftable in the refreshed list"
        );
    }

    private static void ForgedReplyCannotAuthorizeOutput()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        ChestCraftPatch.ReceiveReply(
            chest,
            999L,
            Fresh(Reply(Nonce(messages[0]), 0, "", ChestZdo(chest).DataRevision, "", 100L))
        );
        craft.Invoke(gui, [player]);
        Assert.That(outputs == 0 && chest.GetInventory().CountItems("wood") == 10, "wrong sender ignored");
    }

    private static void CancellingDuringHandoffCannotCraftAfterLateReply()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        Grant(chest, messages[0]);
        ChestCraftPatch.Cancel();
        ChestCraftPatch.ReceiveReply(chest, 200L, Fresh((ZPackage)messages.Last().Arguments[0]));
        Assert.That(
            outputs == 0 && chest.GetInventory().CountItems("wood") == 10 && ChestCraftPatch.pending == null,
            "late reply inert"
        );
    }

    private static void OwnerExplainsDenialsAndRedirectsUnanswerableRequests()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        Peer(200);
        Ask(chest, 999L, 1, 700L);
        Assert.That(
            LastReply().Status == 1 && LastReply().Reason == "identity-mismatch" && ChestZdo(chest).GetOwner() == 200,
            "identity checked"
        );
        AccessTools.Field(typeof(Container), "m_inUse").SetValue(chest, true);
        Ask(chest, 100L, 2, 700L);
        Assert.That(LastReply().Reason == "in-use" && ChestZdo(chest).GetOwner() == 200, "busy chest checked");
        AccessTools.Field(typeof(Container), "m_inUse").SetValue(chest, false);
        Ask(chest, 100L, 3, 701L);
        Assert.That(LastReply().Reason == "requester-not-loaded", "unloaded requester named");
        ChestZdo(chest).SetOwner(300);
        Ask(chest, 100L, 4, 700L);
        Assert.That(
            LastReply().Status == 2 && LastReply().Owner == 300 && ChestZdo(chest).GetOwner() == 300,
            "non-owner redirects"
        );
    }

    private static void OwnerMovesItsCopyAboveEqualOrNewerRevision()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        Peer(200);
        uint revision = ChestZdo(chest).DataRevision;
        Ask(chest, 100L, 1, 700L, 0);
        Assert.That(
            LastReply().Status == 0 && LastReply().Revision == revision && LastReply().Owner == 100,
            "older requester keeps the owner's revision"
        );
        Assert.That(LastReply().Hash == ChestRegistry.PayloadHash(ChestZdo(chest)), "payload hash sent");
        ChestZdo(chest).SetOwner(200);
        Ask(chest, 100L, 2, 700L, revision);
        Assert.That(
            LastReply().Revision == revision + 1 && ChestZdo(chest).DataRevision == revision + 1,
            "equal revision advanced"
        );
        ChestZdo(chest).SetOwner(200);
        Ask(chest, 100L, 3, 700L, revision + 5);
        Assert.That(
            LastReply().Revision == revision + 6 && ChestRegistry.LoadedRevision(chest) == revision + 6,
            "newer requester revision overtaken"
        );
    }

    private static void EveryLoadedChestAnswersHandoffs()
    {
        Container chest = Chest(200);
        ZNetView view = ViewOf(chest);
        var functions = (IDictionary)AccessTools.Field(typeof(ZNetView), "m_functions").GetValue(view);
        Assert.That(functions.Contains(RequestRpc.GetStableHashCode()), "request handler registered at load");
        ChestRegistry.Track(chest);
        Assert.That(ChestRegistry.Count == 1, "tracking is idempotent");
    }

    private static void ResetAndDestroyedViewsUnloadChestsWithoutErrors()
    {
        Container chest = Chest(100);
        ZNetView view = ViewOf(chest);
        ZDOID chestId = ChestZdo(chest).m_uid;
        SetViewZdo(view, null!);
        Assert.That(ChestRegistry.Find(chestId) == null && ChestRegistry.Containers.Length == 0, "reset view unloaded");
        ChestRegistry.Forget(view);
        Assert.That(ChestRegistry.IdOf(chest) == null && ChestRegistry.Count == 0, "destroyed view forgotten");
    }

    private static void WardPermissionsAuthorizeRequesterWithoutLocalPlayer()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        Peer(200);
        var areas = (List<PrivateArea>)AccessTools.Field(typeof(PrivateArea), "m_allAreas").GetValue(null);
        PrivateArea ward = Fake<PrivateArea>("ward");
        ZNetView wardView = View(200);
        SetView(typeof(PrivateArea), ward, wardView);
        wardView.GetZDO().Set(ZDOVars.s_enabled, true);
        ward.m_radius = 32;
        Piece piece = Fake<Piece>("ward-piece");
        AccessTools.Field(typeof(Piece), "m_creator").SetValue(piece, 999L);
        AccessTools.Field(typeof(PrivateArea), "m_piece").SetValue(ward, piece);
        areas.Add(ward);
        AccessTools.Field(typeof(Player), "m_localPlayer").SetValue(null, null);

        try
        {
            Ask(chest, 100L, 1, 700L);
            Assert.That(
                LastReply().Reason == "ward" && ChestZdo(chest).GetOwner() == 200,
                "unpermitted requester denied"
            );
            wardView.GetZDO().Set(ZDOVars.s_permitted, 1);
            wardView.GetZDO().Set("pu_id0", 700L);
            wardView.GetZDO().Set("pu_name0", "requester");
            Ask(chest, 100L, 2, 700L);
            Assert.That(
                LastReply().Status == 0 && ChestZdo(chest).GetOwner() == 100,
                "explicit requester permission granted"
            );
        }
        finally
        {
            areas.Remove(ward);
            AccessTools.Field(typeof(Player), "m_localPlayer").SetValue(null, player);
        }
    }

    private static void RequestToFormerOwnerResentToCurrentOwner()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        (long Target, string Method, object[] Arguments) first = messages[0];
        ChestZdo(chest).SetOwner(300);
        Grant(chest, first, 200);
        ChestCraftPatch.ReceiveReply(chest, 200L, Fresh((ZPackage)messages.Last().Arguments[0]));
        ChestCraftPatch.Ready();
        Assert.That(
            messages.Last().Target == 300 && messages.Last().Method == RequestRpc && outputs == 0,
            "resent to the new owner"
        );
        Grant(chest, messages.Last(), 300);
        ChestCraftPatch.ReceiveReply(chest, 300L, Fresh((ZPackage)messages.Last().Arguments[0]));
        craft.Invoke(gui, [player]);
        Assert.That(outputs == 1 && chest.GetInventory().CountItems("wood") == 5, "new owner's grant crafted once");
    }

    private static void DivergentGrantedPayloadCancelsBeforeConsumption()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        Grant(chest, messages[0]);
        (long Nonce, byte Status, string Reason, uint Revision, string Hash, long Owner) granted = LastReply();
        ChestCraftPatch.ReceiveReply(
            chest,
            200L,
            Fresh(Reply(granted.Nonce, 0, "", granted.Revision, new string('0', 64), 100L))
        );
        craft.Invoke(gui, [player]);
        Assert.That(
            ChestCraftPatch.pending == null && outputs == 0 && chest.GetInventory().CountItems("wood") == 10,
            "diverged payload refused"
        );
    }

    private static void DenialCancelsWithOwnerReason()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        ChestCraftPatch.ReceiveReply(chest, 200L, Fresh(Reply(Nonce(messages[0]), 1, "in-use", 0, "", 200L)));
        Assert.That(ChestCraftPatch.pending == null && outputs == 0, "denied craft cancelled");
    }

    private static void CraftingPeerDeniesItsPlannedAndGrantedChests()
    {
        Container owned = Chest(100);
        Container remote = Chest(200);
        Payload(owned, "wood", 2);
        Payload(remote, "wood", 4);
        ChestSync(owned);
        ChestSync(remote);
        nearby.Add(Adapter(owned));
        nearby.Add(Adapter(remote));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        Assert.That(messages.Count == 1, "one remote request");
        Ask(owned, 300L, 9, 700L);
        Assert.That(LastReply().Reason == "owner-crafting", "planned chest held");
        Grant(remote, messages[0]);
        ChestCraftPatch.ReceiveReply(remote, 200L, Fresh((ZPackage)messages.Last().Arguments[0]));
        Assert.That(ChestCraftPatch.Ready(), "handoff complete");
        Ask(remote, 300L, 10, 700L);
        Assert.That(LastReply().Reason == "owner-crafting", "granted chest reserved until the craft runs");
        craft.Invoke(gui, [player]);
        Assert.That(outputs == 1, "crafted");
        Ask(remote, 300L, 11, 700L);
        Assert.That(LastReply().Reason == "identity-mismatch", "reservation released after the craft");
    }

    private static void SingleIngredientRecipesHandOffOnlyCraftySource()
    {
        InventoryGui gui = Gui();
        var recipe = (Recipe)AccessTools.Field(typeof(InventoryGui), "m_craftRecipe").GetValue(gui);
        ItemDrop stone = Fake<ItemDrop>("stone");
        stone.m_itemData = Item("stone", 1);
        recipe.m_requireOnlyOneIngredient = true;
        recipe.m_resources = [recipe.m_resources[0], new Piece.Requirement { m_resItem = stone, m_amount = 5 }];
        Container partial = Chest(200);
        Container full = Chest(200);
        Payload(partial, "wood", 3);
        Payload(full, "stone", 10);
        ChestSync(partial);
        ChestSync(full);
        nearby.Add(Adapter(partial));
        nearby.Add(Adapter(full));
        craft.Invoke(gui, [player]);
        Assert.That(messages.Count == 1 && Requested().Single() == full, "only the full source requested");
        ChestCraftPatch.Cancel();
        messages.Clear();
        player.GetInventory().GetAllItems().Add(Item("wood", 5));
        craft.Invoke(gui, [player]);
        Assert.That(messages.Count == 0 && outputs == 1, "the player's own ingredient needs no handoff");
    }

    private static void UnloadedChestCancelsWaitingCraft()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        SetViewZdo(ViewOf(chest), null!);
        Assert.That(!ChestCraftPatch.Ready() && ChestCraftPatch.pending == null && outputs == 0, "cancelled");
    }

    private static void HandoffTimeoutCancelsBeforeConsumption()
    {
        Container chest = Chest(200);
        Payload(chest, "wood", 10);
        ChestSync(chest);
        nearby.Add(Adapter(chest));
        InventoryGui gui = Gui();
        craft.Invoke(gui, [player]);
        now = 9;
        ChestCraftPatch.Ready();
        Assert.That(
            ChestCraftPatch.pending == null && outputs == 0 && chest.GetInventory().CountItems("wood") == 10,
            "timeout conserved items"
        );
    }

    private static void CompatEventsReceivesCraftAndOperationCallbacks()
    {
        var timeline = new List<string>();
        int scopeDepth = 0;
        int craftCallbacks = 0;
        int craftCompleted = 0;
        int operationTracked = 0;
        int operationCompleted = 0;

        using (
            ScopedOverride.CompatEventHooks(
                onEvent: (kind, _, _, severity, _) => timeline.Add($"event:{kind}:{severity}"),
                onOperationScope: name =>
                {
                    timeline.Add($"scope-enter:{name}");
                    scopeDepth++;

                    return () =>
                    {
                        scopeDepth--;
                        timeline.Add($"scope-exit:{name}");
                    };
                },
                onCraft: (_, description, inventories, _) =>
                {
                    craftCallbacks++;
                    Assert.That(description.Contains("recipe=output") && inventories.Count == 2, "craft context");
                    return _ => craftCompleted++;
                },
                onOperation: (operation, _, _) =>
                {
                    timeline.Add($"op-start:{operation}");

                    return (
                        (refreshed, _) =>
                        {
                            operationTracked++;
                            timeline.Add($"op-track:{refreshed.Count}");
                        },
                        _ =>
                        {
                            operationCompleted++;
                            timeline.Add($"op-end:{operation}");
                        }
                    );
                }
            )
        )
        {
            Assert.That(
                CompatEvents.Register((_, _, _, _, _) => { }, _ => null, (_, _, _, _) => null, (_, _, _) => null)
                    == null,
                "occupied slot rejected"
            );

            Container chest = Chest(100);
            Payload(chest, "wood", 10);
            ChestSync(chest);
            nearby.Add(Adapter(chest));
            InventoryGui gui = Gui();
            craft.Invoke(gui, [player]);
            Assert.That(
                craftCallbacks == 1
                    && craftCompleted == 1
                    && scopeDepth == 0
                    && timeline.Contains("scope-enter:craft")
                    && timeline.Contains("event:craft-plan:0"),
                "craft callbacks fired"
            );

            // op-start has to land before the local-use-release from Refresh
            timeline.Clear();
            chest.SetInUse(true);
            ChestZdo(chest).SetOwner(200);
            Payload(chest, "wood", 12);
            ChestSyncPatch.BeginQuickStack(player, out ChestSyncPatch.Operation operation);
            ChestSyncPatch.EndOperation(null, operation);

            int startIndex = timeline.IndexOf("op-start:DoQuickStack");
            int releaseIndex = timeline.IndexOf("event:local-use-release:1");
            int trackIndex = timeline.FindIndex(entry => entry.StartsWith("op-track:", StringComparison.Ordinal));
            int endIndex = timeline.IndexOf("op-end:DoQuickStack");
            Assert.That(
                startIndex >= 0
                    && releaseIndex > startIndex
                    && trackIndex > releaseIndex
                    && endIndex > trackIndex
                    && operationTracked == 1
                    && operationCompleted == 1,
                "operation timeline order preserved: " + string.Join(", ", timeline)
            );
        }

        // Observers that throw shouldn't break crafting, handoff, use release or quick stack
        nearby.Clear();
        var errors = new List<string>();
        using var logs = LogScope.Capture(error: errors.Add);

        using (
            ScopedOverride.CompatEventHooks(
                onEvent: (_, _, _, _, _) => throw new InvalidOperationException("event boom"),
                onOperationScope: _ => throw new InvalidOperationException("scope boom"),
                onCraft: (_, _, _, _) => throw new InvalidOperationException("craft boom"),
                onOperation: (_, _, _) => throw new InvalidOperationException("op boom")
            )
        )
        {
            Container chest = Chest(100);
            Payload(chest, "wood", 10);
            ChestSync(chest);
            nearby.Add(Adapter(chest));
            InventoryGui gui = Gui();
            int before = outputs;
            craft.Invoke(gui, [player]);
            Assert.That(outputs == before + 1, "craft succeeded despite throwing observers");

            Container handedOff = Chest(200);
            Payload(handedOff, "wood", 10);
            Peer(200);
            messages.Clear();
            Ask(handedOff, 100L, 77, 700L);
            Assert.That(
                messages.Count == 1 && LastReply().Status == 0 && ChestZdo(handedOff).GetOwner() == 100,
                "handoff replied despite throwing observer"
            );
            Peer(100);

            chest.SetInUse(true);
            ChestZdo(chest).SetOwner(200);
            Payload(chest, "wood", 14);
            Assert.That((bool)load.Invoke(chest, null) && !chest.IsInUse(), "use release succeeded despite fault");

            ChestSyncPatch.BeginQuickStack(player, out ChestSyncPatch.Operation operation);
            ChestSyncPatch.EndOperation(null, operation);
        }
    }
}
