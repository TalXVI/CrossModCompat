using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

[TestFixture]
public sealed class OdinShipTests
{
    private const string Fixture = "CrossModCompat.Tests.OdinShip";
    private static readonly Dictionary<Object, string> names = [];
    private static readonly List<ZDO> zdos = [];
    private static readonly List<Vector3> forces = [];
    private static readonly List<(long Target, string Method, object[] Args)> messages = [];
    private static readonly List<string> notifications = [];
    private const string QueryRpc = "CrossModCompat.OdinShip.FishCapability.v2";
    private const string CapabilityRpc = "CrossModCompat.OdinShip.FishCapabilityResult.v2";
    private const string FeedRpc = "CrossModCompat.OdinShip.PaidFish.v2";
    private const string ReplyRpc = "CrossModCompat.OdinShip.FishResult.v2";
    private static bool dead;
    private static bool playerLoaded;
    private static Ship parentShip = null!;
    private static ZNetView parentView = null!;
    private static WearNTear parentWear = null!;
    private static WearNTear? childWear;
    private static readonly List<string> paintedNames = [];
    private static readonly HashSet<KeyCode> downKeys = [];
    private static readonly List<IntPtr> pointers = [];
    private static Assembly? odin;
    private static ZDOMan man = null!;
    private static Player player = null!;
    private static Transform transform = null!;
    private static int identifier;
    private static Ship.Speed speed;
    private static Vector3 position;
    private static long wardCreator;
    private static long permittedPlayer;
    private static bool allowInput;
    private static bool text;
    private static bool map;
    private static bool radial;
    private static string? downButton;
    private static bool failSend;
    private static Action<long, string, object[]>? onSend;
    private static bool failAfterFeed;
    private static Func<Inventory, Vector2i>? selectSlot;

    private Harmony? fixture;
    private OdinLab? lab;
    private object? previousMan;
    private object? previousNet;
    private object? previousRouted;
    private object? previousPlayer;
    private object? previousWards;
    private string? teleportPath;
    private Type? vcpStationRefund;
    private Type? vcpReads;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        // Use env override or local profile copy
        string? path =
            Environment.GetEnvironmentVariable("CROSSMODCOMPAT_ODINSHIP_PATH")
            ?? Directory
                .GetFiles(Path.Combine(Program.Profile, "BepInEx/plugins"), "OdinShip.dll", SearchOption.AllDirectories)
                .SingleOrDefault();

        if (path == null)
            return;

        odin = Assembly.LoadFrom(path);
        previousMan = AccessTools.Field(typeof(ZDOMan), "s_instance").GetValue(null);
        previousNet = AccessTools.Field(typeof(ZNet), "m_instance").GetValue(null);
        previousRouted = AccessTools.Field(typeof(ZRoutedRpc), "s_instance").GetValue(null);
        previousPlayer = AccessTools.Field(typeof(Player), "m_localPlayer").GetValue(null);
        previousWards = AccessTools.Field(typeof(PrivateArea), "m_allAreas").GetValue(null);
        fixture = new Harmony(Fixture);
        man = (ZDOMan)FormatterServices.GetUninitializedObject(typeof(ZDOMan));
        AccessTools.Field(typeof(ZDOMan), "s_instance").SetValue(null, man);
        Peer(200);
        InstallSceneHooks(fixture);
        // Unity's generic GetComponent<T> is an extern fast path that immediately shits the bed offline.
        // Redirect the lookups in TurretAwake.
        fixture.Patch(
            SymbolExtensions.GetMethodInfo(() => OdinShipCorePatch.TurretAwake(null!)),
            transpiler: new HarmonyMethod(typeof(OdinShipTests), nameof(SceneLookups))
        );
        transform = Fake<Transform>("transform");
        AccessTools.Field(typeof(ZNet), "m_instance").SetValue(null, Fake<ZNet>("net"));
        AccessTools
            .Field(typeof(ZRoutedRpc), "s_instance")
            .SetValue(null, FormatterServices.GetUninitializedObject(typeof(ZRoutedRpc)));
        player = Fake<Player>("player");
        SetView(typeof(Player), player, View(100));
        SetView(typeof(Character), player, View(100));
        AccessTools.Field(typeof(Player), "m_localPlayer").SetValue(null, player);
        lab = new OdinLab();

        if (!Program.IsServer)
        {
            teleportPath = Directory
                .GetFiles(
                    Path.Combine(Program.Profile, "BepInEx/plugins"),
                    "TeleportEverything.dll",
                    SearchOption.AllDirectories
                )
                .SingleOrDefault();
        }

        string vcpPath = Path.Combine(
            Program.Profile,
            "BepInEx/plugins/MidnightMods-ValheimCommunityPatch/ValheimCommunityPatch.dll"
        );

        if (File.Exists(vcpPath) && AssemblyName.GetAssemblyName(vcpPath).Version >= new System.Version(0, 35, 0, 0))
        {
            var vcp = Assembly.LoadFrom(vcpPath);
            vcpStationRefund = vcp.GetType("ValheimCommunityPatch.Patches.Correctness.StationRefundPatch", true)!;
            vcpReads = vcp.GetType("ValheimCommunityPatch.Patches.Performance.ZdoReadLookupPatch", true)!;
        }
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        Cleanup();
        fixture?.UnpatchSelf();
        fixture = null;
        new Harmony(Fixture + ".Mod").UnpatchSelf();

        if (odin != null)
        {
            AccessTools.Field(typeof(ZDOMan), "s_instance").SetValue(null, previousMan);
            AccessTools.Field(typeof(ZNet), "m_instance").SetValue(null, previousNet);
            AccessTools.Field(typeof(ZRoutedRpc), "s_instance").SetValue(null, previousRouted);
            AccessTools.Field(typeof(Player), "m_localPlayer").SetValue(null, previousPlayer);
            AccessTools.Field(typeof(PrivateArea), "m_allAreas").SetValue(null, previousWards);
        }

        names.Clear();
        zdos.Clear();

        foreach (IntPtr pointer in pointers)
            Marshal.FreeHGlobal(pointer);

        pointers.Clear();
    }

    [SetUp]
    public void SetUp()
    {
        Cleanup();

        if (odin == null)
            return;

        forces.Clear();
        messages.Clear();
        notifications.Clear();
        position = Vector3.zero;
        allowInput = playerLoaded = true;
        text = map = radial = failSend = dead = false;
        downButton = null;
        Peer(200);
        SetView(typeof(Player), player, View(100));
        SetView(typeof(Character), player, View(100));
        Player.m_localPlayer = player;
        AccessTools.Field(typeof(Player), "m_isLoading").SetValue(player, false);
        paintedNames.Clear();
        downKeys.Clear();
        childWear = null;
        onSend = null;
        failAfterFeed = false;
        selectSlot = null;
        AccessTools.Field(typeof(PrivateArea), "m_allAreas").SetValue(null, new List<PrivateArea>());
    }

    [TearDown]
    public void TearDown() => Cleanup();

    [Test]
    public void AbsentKeepsAllOptionalGroupsInactive()
    {
        OdinShipCorePatch.Prepare(null);
        OdinShipCorePatch.Verify();
        OdinShipInputPatch.Prepare(null);
        OdinShipInputPatch.Verify();
        OdinShipFishPatch.Prepare(null);
        OdinShipFishPatch.Verify();
        Assert.That(!Ours().Any(), "no optional hooks");
    }

    private OdinLab RequireLab()
    {
        if (lab == null)
            Assert.Ignore("OdinShip.dll is not installed in PROFILE_PATH.");

        return lab!;
    }

    [Test]
    public void ChangedOdinShipBuildRejectedBeforeAnyHook() => RequireLab().ChangedOdinShipBuildRejectedBeforeAnyHook();

    [Test]
    public void RealCanoeHandlerUsesOwningPeerAndSuppliedTimestep() =>
        RequireLab().RealCanoeHandlerUsesOwningPeerAndSuppliedTimestep();

    [Test]
    public void RenameRetainsOdinShipSanitizationAndOwnerWrite() =>
        RequireLab().RenameRetainsOdinShipSanitizationAndOwnerWrite();

    [Test]
    public void ParentDestructionRefundsOnceAndPreservesOtherCallbacks() =>
        RequireLab().ParentDestructionRefundsOnceAndPreservesOtherCallbacks();

    [Test]
    public void TurretHierarchySubscriptionWorksBeforeOrAfterAwake() =>
        RequireLab().TurretHierarchySubscriptionWorksBeforeOrAfterAwake();

    [Test]
    public void FailedCoreVerificationRemovesOnlyThisGroup() =>
        RequireLab().FailedCoreVerificationRemovesOnlyThisGroup();

    [Test]
    public void InstallationRepeatsWithoutDuplicatingCoreHooks() =>
        RequireLab().InstallationRepeatsWithoutDuplicatingCoreHooks();

    [Test]
    [ClientOnly]
    public void NameObserverFollowsDelayedAuthoritativeState() =>
        RequireLab().NameObserverFollowsDelayedAuthoritativeState();

    [TestCase("odinship_figurehead_index")]
    [TestCase("odinship_sail_index")]
    [TestCase("odinship_shield_index")]
    [TestCase("odinship_hull_index")]
    [ClientOnly]
    public void ObserverRedrawsShipWhenNewLookArrivesLate(string key) =>
        RequireLab().ObserverRedrawsShipWhenNewLookArrivesLate(key);

    [Test]
    [ClientOnly]
    public void OnlyThePressThatOpensTheQuickMenuReachesOdinShip() =>
        RequireLab().OnlyThePressThatOpensTheQuickMenuReachesOdinShip();

    [Test]
    [ClientOnly]
    public void InputGatesCoverAllSixOdinShipKeys() => RequireLab().InputGatesCoverAllSixOdinShipKeys();

    [Test]
    [ClientOnly]
    public void OdinShipKeypressesBlockedByGameplayAndUiGates() =>
        RequireLab().OdinShipKeypressesBlockedByGameplayAndUiGates();

    [Test]
    [ClientOnly]
    public void TeleportPanelBlocksPlayerOverrideAndOdinShipKeys()
    {
        OdinLab active = RequireLab();

        if (teleportPath == null)
            Assert.Ignore("TeleportEverything.dll is not installed in PROFILE_PATH.");

        active.TeleportPanelBlocksPlayerOverrideAndOdinShipKeys(teleportPath!);
    }

    [Test]
    [ClientOnly]
    public void MissingTeleportInputRegistrationRollsBackUiGroup()
    {
        OdinLab active = RequireLab();

        if (teleportPath == null)
            Assert.Ignore("TeleportEverything.dll is not installed in PROFILE_PATH.");

        active.MissingTeleportInputRegistrationRollsBackUiGroup(teleportPath!);
    }

    [Test]
    [ClientOnly]
    public void UnsupportedTeleportRejectsOnlyUiGroup() => RequireLab().UnsupportedTeleportRejectsOnlyUiGroup();

    [Test]
    [ServerOnly]
    public void InputGroupInactiveOnDedicatedServers() => RequireLab().InputGroupInactiveOnDedicatedServers();

    [Test]
    [ServerOnly]
    public void TeleportUiGroupInactiveOnDedicatedServers() => RequireLab().TeleportUiGroupInactiveOnDedicatedServers();

    [Test]
    public void MissingFishHooksRollBackOnlyFishGroup() => RequireLab().MissingFishHooksRollBackOnlyFishGroup();

    [Test]
    public void CapabilityPrecedesPaymentAndOnlyOwnerAnswers() =>
        RequireLab().CapabilityPrecedesPaymentAndOnlyOwnerAnswers();

    [Test]
    public void UnsupportedAbsentAndExpiredCapabilityRetainEveryFish() =>
        RequireLab().UnsupportedAbsentAndExpiredCapabilityRetainEveryFish();

    [Test]
    public void DelayedCapabilityRechecksActorItemRangeAndBusy() =>
        RequireLab().DelayedCapabilityRechecksActorItemRangeAndBusy();

    [Test]
    public void RejectionRestoresOriginalMetadataOnce() => RequireLab().RejectionRestoresOriginalMetadataOnce();

    [Test]
    public void FullInventoryRetainsConfirmedRefundUntilSlotFree() =>
        RequireLab().FullInventoryRetainsConfirmedRefundUntilSlotFree();

    [Test]
    public void RefundWaitsThroughDeathAndSkipsOtherPayers() =>
        RequireLab().RefundWaitsThroughDeathAndSkipsOtherPayers();

    [Test]
    public void RefundRespectsInstalledSlotSelector() => RequireLab().RefundRespectsInstalledSlotSelector();

    [Test]
    public void LostReplyAndSendFailureNeverGuessRefundOrResend() =>
        RequireLab().LostReplyAndSendFailureNeverGuessRefundOrResend();

    [Test]
    public void PaidReceiverRecordsMissingPlayerRejection() => RequireLab().PaidReceiverRecordsMissingPlayerRejection();

    [Test]
    public void SynchronousLocalRoutingCompletesBeforeSendThrows() =>
        RequireLab().SynchronousLocalRoutingCompletesBeforeSendThrows();

    [Test]
    public void RefundCallbacksCannotRestoreSameFishTwice() => RequireLab().RefundCallbacksCannotRestoreSameFishTwice();

    [Test]
    public void NestedUpdateInRefundCallbackLeavesOuterIntact() =>
        RequireLab().NestedUpdateInRefundCallbackLeavesOuterIntact();

    [Test]
    public void FailedDebitCallbackRestoresFishWithoutPayment() =>
        RequireLab().FailedDebitCallbackRestoresFishWithoutPayment();

    [Test]
    public void PendingPaymentsBoundedAndEndedSessionCannotCredit() =>
        RequireLab().PendingPaymentsBoundedAndEndedSessionCannotCredit();

    [Test]
    public void AcceptedReceiptSurvivesPlayerUnloadAndOwnerChange() =>
        RequireLab().AcceptedReceiptSurvivesPlayerUnloadAndOwnerChange();

    [Test]
    public void ReceiverDeniesOwnershipCapacityProcessingIdentityRangeWard() =>
        RequireLab().ReceiverDeniesOwnershipCapacityProcessingIdentityRangeWard();

    [Test]
    public void RoutedReceiverRejectsBroadcastAndAcceptsAddressedFeed() =>
        RequireLab().RoutedReceiverRejectsBroadcastAndAcceptsAddressedFeed();

    [Test]
    public void RepeatedFishRegistrationPreservesCapabilityResponses() =>
        RequireLab().RepeatedFishRegistrationPreservesCapabilityResponses();

    [TestCase(true)]
    [TestCase(false)]
    public void VcpStationRpcAndZdoReadsInstallOrder(bool vcpFirst)
    {
        OdinLab active = RequireLab();

        if (vcpStationRefund == null || vcpReads == null)
            Assert.Ignore("ValheimCommunityPatch.dll is not installed in PROFILE_PATH.");

        active.VcpStationRpcAndZdoReadsInstallOrder(vcpFirst, vcpStationRefund!, vcpReads!);
    }

    private static void InstallSceneHooks(Harmony harmony)
    {
        Hook(harmony, typeof(ZNet), "IsServer", nameof(False));
        Hook(harmony, typeof(ZDOMan), "ClientChanged", nameof(Skip));
        Hook(harmony, typeof(ZDOMan), "SetDirtySector", nameof(Skip));
        Hook(harmony, typeof(Object), "get_name", nameof(Name));
        Hook(harmony, typeof(Component), "get_transform", nameof(Transform));
        Hook(harmony, typeof(Component), "get_gameObject", nameof(GameObject));
        Hook(harmony, typeof(Transform), "get_position", nameof(Position));
        Hook(harmony, typeof(Transform), "get_forward", nameof(Forward));
        Hook(harmony, typeof(Ship), "HasPlayerOnboard", nameof(True));
        Hook(harmony, typeof(Ship), "GetSpeedSetting", nameof(Speed));
        Hook(harmony, typeof(Ship), "CustomFixedUpdate", nameof(Skip), [typeof(float)]);
        Hook(
            harmony,
            typeof(Rigidbody),
            "AddForceAtPosition",
            nameof(Force),
            [typeof(Vector3), typeof(Vector3), typeof(ForceMode)]
        );
        Hook(harmony, typeof(ZNetView), "InvokeRPC", nameof(Queue), [typeof(long), typeof(string), typeof(object[])]);
        Hook(harmony, typeof(ZNetView), "InvokeRPC", nameof(QueueOwner), [typeof(string), typeof(object[])]);
        Hook(harmony, typeof(Turret), "Awake", nameof(Skip));
        Hook(harmony, odin!.GetType("OdinShip.ShipCustomization", true)!, "UpdateNameplates", nameof(Paint));
        Hook(harmony, typeof(Input), "GetKey", nameof(False), [typeof(KeyCode)]);
        Hook(harmony, typeof(Input), "GetKeyDown", nameof(KeyDown), [typeof(KeyCode)]);
        Hook(harmony, typeof(Player), "GetPlayer", nameof(FindPlayer), [typeof(long)]);
        Hook(harmony, typeof(Player), "TakeInput", nameof(TakeInput));
        Hook(harmony, typeof(TextInput), "IsVisible", nameof(Text));
        Hook(harmony, typeof(Minimap), "IsOpen", nameof(Map));
        Hook(harmony, typeof(Hud), "InRadial", nameof(Radial));
        Hook(harmony, typeof(ZInput), "GetButtonDown", nameof(ButtonDown), [typeof(string)]);
        Hook(harmony, typeof(PrivateArea), "IsEnabled", nameof(True));
        Hook(harmony, typeof(PrivateArea), "IsInside", nameof(True));
        Hook(harmony, typeof(PrivateArea), "IsPermitted", nameof(Permitted));
        Hook(harmony, typeof(Piece), "GetCreator", nameof(Creator));
        Hook(harmony, typeof(Character), "IsDead", nameof(Dead));
        Hook(harmony, typeof(Player), "IsDead", nameof(Dead));
        Hook(
            harmony,
            typeof(Player),
            "Message",
            nameof(Message),
            [typeof(MessageHud.MessageType), typeof(string), typeof(int), typeof(Sprite), typeof(bool)]
        );
        Hook(harmony, typeof(ZLog), "Log", nameof(Skip));
        Hook(harmony, typeof(Inventory), "FindEmptySlot", nameof(SelectSlot), [typeof(bool)]);
    }

    private static object Press(long owner)
    {
        OdinShipFishPatch.Prepare(odin);
        OdinShipFishPatch.Verify();
        Type type = odin!.GetType("OdinShip.FishPress", true)!;
        object press = FormatterServices.GetUninitializedObject(type);
        AccessTools.Field(type, "m_nview").SetValue(press, View(owner));
        AccessTools.Field(type, "m_fishRequired").SetValue(press, 10);
        AccessTools.Field(type, "m_isInitialized").SetValue(press, true);
        ItemDrop drop = Fake<ItemDrop>("Fish1");
        drop.m_itemData = Item();
        AccessTools.Field(type, "m_allowedFish").SetValue(press, new List<ItemDrop> { drop });
        OdinShipFishPatch.Register(press);
        return press;
    }

    private static ItemDrop.ItemData Item() =>
        new ItemDrop.ItemData
        {
            m_dropPrefab = Fake<GameObject>("Fish1"),
            m_shared = new ItemDrop.ItemData.SharedData { m_name = "Fish1", m_maxStackSize = 50 },
            m_stack = 1,
            m_quality = 3,
            m_variant = 2,
            m_worldLevel = 1,
            m_durability = 7,
            m_crafterID = 42,
            m_crafterName = "original",
            m_customData = new Dictionary<string, string> { ["tag"] = "original" },
        };

    private static Inventory InventoryWithFish(int count)
    {
        var inventory = new Inventory("fish", null, 4, 4);
        ItemDrop.ItemData item = Item();
        item.m_stack = count;
        inventory.GetAllItems().Add(item);
        AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(player, inventory);
        return inventory;
    }

    private static bool Feed(object press, ItemDrop.ItemData item) =>
        (bool)AccessTools.Method(press.GetType(), "OnAddFish").Invoke(press, [null, player, item]);

    private static void Expire(long id) => OdinShipFishPatch.payments[id].Expires = -1d;

    private static long Pay(object press, ItemDrop.ItemData item)
    {
        Assert.That(Feed(press, item), "capability query started");
        long id = (long)messages.Last().Args[0];
        Deliver(press, 200, 100, CapabilityRpc, id, true);
        return id;
    }

    private static ZPackage Packet(long id)
    {
        var packet = new ZPackage();
        packet.Write(id);
        packet.Write(700L);
        packet.Write("Fish1");
        return new ZPackage(packet.GetArray());
    }

    private static void Receive(object press, long sender, ZPackage packet) =>
        Deliver(press, sender, 200, FeedRpc, packet);

    private static void Deliver(object press, long sender, long destination, string method, params object[] args)
    {
        var parameters = new ZPackage();
        ZRpc.Serialize(args, ref parameters);
        parameters.SetPos(0);

        PressView(press)
            .HandleRoutedRPC(
                new ZRoutedRpc.RoutedRPCData
                {
                    m_senderPeerID = sender,
                    m_targetPeerID = destination,
                    m_methodHash = method.GetStableHashCode(),
                    m_parameters = parameters,
                }
            );
    }

    private static void Fill(Inventory inventory)
    {
        for (int i = 0; i < 16; i++)
        {
            ItemDrop.ItemData item = Item();
            item.m_shared = new ItemDrop.ItemData.SharedData { m_name = "Filler", m_maxStackSize = 1 };
            item.m_gridPos = new Vector2i(i % 4, i / 4);
            inventory.GetAllItems().Add(item);
        }
    }

    private static int QueueSize(object press) =>
        (int)AccessTools.Method(press.GetType(), "GetQueueSize").Invoke(press, null);

    private static ZNetView PressView(object press) =>
        (ZNetView)AccessTools.Field(press.GetType(), "m_nview").GetValue(press);

    private static ZNetView ViewOf(Type type, object instance) =>
        (ZNetView)AccessTools.Field(type, "m_nview").GetValue(instance);

    private static void SetView(Type type, object instance, ZNetView view) =>
        AccessTools.Field(type, "m_nview").SetValue(instance, view);

    private static ZNetView View(long owner)
    {
        ZNetView view = Fake<ZNetView>("view");
        var zdo = (ZDO)FormatterServices.GetUninitializedObject(typeof(ZDO));
        zdo.m_uid = new ZDOID(100, (uint)++identifier);
        zdo.SetOwner(owner);
        zdo.Set(ZDOVars.s_playerID, 700L);
        zdos.Add(zdo);
        AccessTools.Field(typeof(ZNetView), "m_zdo").SetValue(view, zdo);
        FieldInfo functions = AccessTools.Field(typeof(ZNetView), "m_functions");
        functions.SetValue(view, Activator.CreateInstance(functions.FieldType));
        return view;
    }

    private static T Fake<T>(string name)
        where T : Object
    {
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        IntPtr pointer = Marshal.AllocHGlobal(sizeof(long));
        pointers.Add(pointer);
        Marshal.WriteInt64(pointer, ++identifier);
        AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(value, pointer);
        names.Add(value, name);
        return value;
    }

    private static void Peer(long id)
    {
        AccessTools.Field(typeof(ZDOMan), "m_sessionID").SetValue(man, id);

        foreach (ZDO zdo in zdos)
            zdo.SetOwnerInternal(zdo.GetOwner());
    }

    private static IEnumerable<Patch> Ours() =>
        Harmony
            .GetAllPatchedMethods()
            .SelectMany(m => Guard.All(Harmony.GetPatchInfo(m)))
            .Where(p => p.owner.StartsWith("CrossModCompat.OdinShip", StringComparison.Ordinal));

    private static object? Invoke(Type type, string name, params object?[] args) =>
        AccessTools.Method(type, name).Invoke(null, args);

    private static void Hook(Harmony harmony, Type type, string name, string prefix, Type[]? args = null) =>
        harmony.Patch(
            AccessTools.Method(type, name, args),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(OdinShipTests), prefix))
        );

    private static bool Enabled(Type type) => ((PatchGroup)AccessTools.Field(type, "Group").GetValue(null)).Enabled;

    private static void Cleanup()
    {
        new Harmony(Fixture + ".Mod").UnpatchSelf();
        OdinShipCorePatch.Group.Reset();
        OdinShipInputPatch.Group.Reset();
        OdinShipFishPatch.Group.Reset();
        PanelInputPatch.Group.Reset();
    }

    private static bool Skip() => false;

    private static bool True(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool False(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool Name(Object __instance, ref string __result)
    {
        __result = names.TryGetValue(__instance, out string? value) ? value : "fixture";
        return false;
    }

    private static bool Transform(ref Transform __result)
    {
        __result = transform;
        return false;
    }

    private static bool GameObject(Component __instance, ref GameObject __result)
    {
        __result = Fake<GameObject>(names[__instance]);
        return false;
    }

    private static bool Position(ref Vector3 __result)
    {
        __result = position;
        return false;
    }

    private static bool Forward(ref Vector3 __result)
    {
        __result = Vector3.forward;
        return false;
    }

    private static bool Speed(ref Ship.Speed __result)
    {
        __result = speed;
        return false;
    }

    private static bool Force(Vector3 __0)
    {
        forces.Add(__0);
        return false;
    }

    private static bool Queue(long __0, string __1, object[] __2)
    {
        messages.Add((__0, __1, __2));
        onSend?.Invoke(__0, __1, __2);

        if (failAfterFeed && __1 == FeedRpc)
            throw new IOException("fixture send failed after synchronous acceptance");

        if (failSend)
            throw new IOException("fixture transport failed after dispatch began");

        return false;
    }

    private static bool QueueOwner(ZNetView __instance, string __0, object[] __1) =>
        Queue(__instance.GetZDO().GetOwner(), __0, __1);

    private static WearNTear SceneWear(Component component) =>
        ReferenceEquals(component, parentShip) ? parentWear : childWear!;

    private static ZNetView SceneView(Component _) => parentView;

    private static Ship SceneShip(Component _) => parentShip;

    private static IEnumerable<CodeInstruction> SceneLookups(IEnumerable<CodeInstruction> instructions)
    {
        foreach (CodeInstruction source in instructions)
        {
            var code = new CodeInstruction(source);
            if (code.operand is MethodInfo method && method.IsGenericMethod)
            {
                Type type = method.GetGenericArguments()[0];
                string? helper = null;
                if (method.Name == "GetComponent" && type == typeof(WearNTear))
                    helper = nameof(SceneWear);
                else if (method.Name == "GetComponent" && type == typeof(ZNetView))
                    helper = nameof(SceneView);
                else if (method.Name == "GetComponentInParent" && type == typeof(Ship))
                    helper = nameof(SceneShip);

                if (helper != null)
                {
                    code.opcode = OpCodes.Call;
                    code.operand = AccessTools.Method(typeof(OdinShipTests), helper);
                }
            }

            yield return code;
        }
    }

    private static bool Paint(object __instance)
    {
        paintedNames.Add((string)AccessTools.Method(__instance.GetType(), "GetText").Invoke(__instance, null));
        return false;
    }

    private static void NameTick()
    {
        AccessTools.Field(typeof(OdinShipCorePatch), "nextNameTick").SetValue(null, 0d);
        OdinShipCorePatch.Tick();
    }

    private static bool KeyDown(KeyCode __0, ref bool __result)
    {
        __result = downKeys.Contains(__0);
        return false;
    }

    private static bool SelectSlot(Inventory __instance, ref Vector2i __result)
    {
        if (selectSlot == null)
            return true;

        __result = selectSlot(__instance);
        return false;
    }

    private static bool FindPlayer(long __0, ref Player __result)
    {
        __result = playerLoaded && __0 == 700 ? player : null!;
        return false;
    }

    private static bool TakeInput(ref bool __result)
    {
        __result = allowInput;
        return false;
    }

    private static bool Text(ref bool __result)
    {
        __result = text;
        return false;
    }

    private static bool Map(ref bool __result)
    {
        __result = map;
        return false;
    }

    private static bool ButtonDown(string __0, ref bool __result)
    {
        __result = __0 == downButton;
        return false;
    }

    private static bool Radial(ref bool __result)
    {
        __result = radial;
        return false;
    }

    private static bool Creator(ref long __result)
    {
        __result = wardCreator;
        return false;
    }

    private static bool Permitted(long __0, ref bool __result)
    {
        __result = permittedPlayer == __0;
        return false;
    }

    private static bool Dead(ref bool __result)
    {
        __result = dead;
        return false;
    }

    private static bool Message(string __1)
    {
        notifications.Add(__1);
        return false;
    }

    private sealed class OdinLab
    {
        internal void ChangedOdinShipBuildRejectedBeforeAnyHook()
        {
            foreach (
                Action<Assembly?> prepare in new Action<Assembly?>[]
                {
                    OdinShipCorePatch.Prepare,
                    OdinShipFishPatch.Prepare,
                }
            )
            {
                try
                {
                    prepare(typeof(Ship).Assembly);
                    throw new Exception("guard accepted unrelated build");
                }
                catch (NotSupportedException) { }
            }

            Assert.That(!Ours().Any(), "nothing installed");
        }

        internal void RealCanoeHandlerUsesOwningPeerAndSuppliedTimestep()
        {
            OdinShipCorePatch.Prepare(odin);
            OdinShipCorePatch.Verify();
            MethodInfo handler = AccessTools.Method(odin!.GetType("OdinShip.ShipPatches", true), "CustomFixedUpdate");
            new Harmony(Fixture + ".Mod").Patch(
                AccessTools.Method(typeof(Ship), "CustomFixedUpdate"),
                postfix: new HarmonyMethod(handler)
            );
            Ship ship = Fake<Ship>("RowingCanoe(Clone)");
            SetView(typeof(Ship), ship, View(300));
            ship.m_backwardForce = 2;
            ship.m_stearForceOffset = 1;
            AccessTools.Field(typeof(Ship), "m_body").SetValue(ship, Fake<Rigidbody>("body"));
            MethodInfo tick = AccessTools.Method(typeof(Ship), "CustomFixedUpdate");
            speed = Ship.Speed.Full;
            tick.Invoke(ship, [0.25f]);
            Assert.That(forces.Count == 0, "non-owner applies no extra impulse");
            ViewOf(typeof(Ship), ship).GetZDO().SetOwner(200);
            tick.Invoke(ship, [0.25f]);
            Assert.That(forces.Count == 1 && Math.Abs(forces[0].z - 0.25f) < 0.00001f, "full force uses actual dt");
            speed = Ship.Speed.Half;
            tick.Invoke(ship, [0.5f]);
            Assert.That(Math.Abs(forces.Last().z - 0.4f) < 0.00001f, "half formula retained");
            speed = Ship.Speed.Stop;
            tick.Invoke(ship, [0.5f]);
            Assert.That(forces.Count == 2, "stopped ship unchanged");
        }

        internal void RenameRetainsOdinShipSanitizationAndOwnerWrite()
        {
            OdinShipCorePatch.Prepare(odin);
            OdinShipCorePatch.Verify();
            Type type = odin!.GetType("OdinShip.ShipCustomization", true)!;
            object customization = FormatterServices.GetUninitializedObject(type);
            ZNetView view = View(200);
            AccessTools.Field(type, "m_nview").SetValue(customization, view);
            AccessTools
                .Method(type, "RPC_SetShipName")
                .Invoke(customization, [100L, "  " + new string('A', 35) + "  "]);
            Assert.That(
                view.GetZDO().GetString("shipName") == new string('A', 30),
                "OdinShip trim and length retained"
            );
            Assert.That(
                messages.Count == 1 && messages[0].Target == 200 && messages[0].Method == "OnCustomizationChanged",
                "OdinShip owner refresh retained"
            );
            view.GetZDO().SetOwner(300);
            messages.Clear();
            AccessTools.Method(type, "RPC_SetShipName").Invoke(customization, [100L, "other"]);
            Assert.That(
                messages.Count == 0 && view.GetZDO().GetString("shipName") == new string('A', 30),
                "non-owner does not write or broadcast"
            );
        }

        internal void ParentDestructionRefundsOnceAndPreservesOtherCallbacks()
        {
            OdinShipCorePatch.Prepare(odin);
            OdinShipCorePatch.Verify();
            Turret turret = Fake<Turret>("warshipturret");
            SetView(typeof(Turret), turret, View(200));
            turret.m_returnAmmoOnDestroy = true;
            WearNTear parent = Fake<WearNTear>("parent");
            int refunded = 0;
            int other = 0;
            Action callback = () => refunded += 17;
            parent.m_onDestroyed = () => other++;
            OdinShipCorePatch.Subscribe(parent, turret, callback);
            OdinShipCorePatch.Subscribe(parent, turret, callback);
            parent.m_onDestroyed();
            parent.m_onDestroyed();
            Assert.That(refunded == 17 && other == 2, "one counted refund; independent callback retained");
            Turret observer = Fake<Turret>("warshipturret");
            SetView(typeof(Turret), observer, View(300));
            observer.m_returnAmmoOnDestroy = true;
            WearNTear remote = Fake<WearNTear>("parent");
            OdinShipCorePatch.Subscribe(remote, observer, callback);
            remote.m_onDestroyed();
            Assert.That(refunded == 17, "observer cannot refund");
        }

        internal void TurretHierarchySubscriptionWorksBeforeOrAfterAwake()
        {
            OdinShipCorePatch.Prepare(odin);

            foreach (bool parentReady in new[] { false, true })
            {
                parentShip = Fake<Ship>("WarShip(Clone)");
                parentView = View(200);
                parentWear = Fake<WearNTear>("parent");
                SetView(typeof(Ship), parentShip, parentReady ? parentView : null!);
                Turret turret = Fake<Turret>("warshipturret");
                SetView(typeof(Turret), turret, parentView);
                AccessTools.Method(typeof(Turret), "Awake").Invoke(turret, null);
                AccessTools.Method(typeof(Turret), "Awake").Invoke(turret, null);
                int expectedBeforeVerify = parentReady ? 1 : 0;
                Assert.That(
                    (parentWear.m_onDestroyed?.GetInvocationList().Length ?? 0) == expectedBeforeVerify,
                    "pre-verification Awake records a candidate and post-verification Awake subscribes immediately"
                );
                OdinShipCorePatch.Verify();
                Assert.That(
                    parentWear.m_onDestroyed?.GetInvocationList().Length == 1,
                    "actual postfix subscribes once without Ship private view"
                );
                Turret foreign = Fake<Turret>("warshipturret");
                SetView(typeof(Turret), foreign, View(300));
                AccessTools.Method(typeof(Turret), "Awake").Invoke(foreign, null);
                childWear = Fake<WearNTear>("child");
                Turret independent = Fake<Turret>("warshipturret");
                SetView(typeof(Turret), independent, parentView);
                AccessTools.Method(typeof(Turret), "Awake").Invoke(independent, null);
                childWear = null;
                Assert.That(
                    parentWear.m_onDestroyed?.GetInvocationList().Length == 1,
                    "foreign view and child WearNTear rejected"
                );
            }
        }

        internal void FailedCoreVerificationRemovesOnlyThisGroup()
        {
            MethodInfo handler = AccessTools.Method(odin!.GetType("OdinShip.ShipPatches", true), "CustomFixedUpdate");
            new Harmony(Fixture + ".Mod").Patch(
                AccessTools.Method(typeof(Ship), "CustomFixedUpdate"),
                postfix: new HarmonyMethod(handler)
            );
            OdinShipCorePatch.Prepare(odin);
            CodeInstruction[] code = [new CodeInstruction(OpCodes.Ret)];
            Assert.That(OdinShipCorePatch.RewriteCanoe(code, handler).Single() == code[0], "unchanged mismatch");
            OdinShipCorePatch.Verify();
            Assert.That(!Ours().Any(), "own group rolled back");
            Assert.That(
                Harmony
                    .GetPatchInfo(AccessTools.Method(typeof(Ship), "CustomFixedUpdate"))!
                    .Postfixes.Any(p => p.owner == Fixture + ".Mod"),
                "OdinShip registration retained"
            );
        }

        internal void InstallationRepeatsWithoutDuplicatingCoreHooks()
        {
            OdinShipCorePatch.Prepare(odin);
            OdinShipCorePatch.Verify();
            int count = Ours().Count();
            OdinShipCorePatch.Prepare(odin);
            OdinShipCorePatch.Verify();
            Assert.That(count > 0 && Ours().Count() == count, "same registrations");
        }

        internal void NameObserverFollowsDelayedAuthoritativeState()
        {
            OdinShipCorePatch.Prepare(odin);
            Type type = odin!.GetType("OdinShip.ShipCustomization", true)!;

            object component = AccessTools
                .Method(typeof(OdinShipTests), "Fake")
                .MakeGenericMethod(type)
                .Invoke(null, ["customization"]);

            ZNetView nview = View(300);
            AccessTools.Field(type, "m_nview").SetValue(component, nview);
            AccessTools.Method(type, "Setup").Invoke(component, null);
            Assert.That(paintedNames.Count == 1 && paintedNames[0] == "", "initial OdinShip nameplate refresh");
            OdinShipCorePatch.Verify();
            var parameters = new ZPackage();
            ZRpc.Serialize([], ref parameters);
            parameters.SetPos(0);

            nview.HandleRoutedRPC(
                new ZRoutedRpc.RoutedRPCData
                {
                    m_senderPeerID = 300,
                    m_targetPeerID = 200,
                    m_methodHash = "OnCustomizationChanged".GetStableHashCode(),
                    m_parameters = parameters,
                }
            );

            Assert.That(paintedNames.Last() == "", "early RPC sees old ZDO");
            nview.GetZDO().Set("shipName", "late name");
            NameTick();
            Assert.That(paintedNames.Last() == "late name", "observer refreshes when authoritative name arrives");
            int count = paintedNames.Count;
            NameTick();
            Assert.That(paintedNames.Count == count, "unchanged name does not refresh");
            nview.GetZDO().Set("shipName", "next name");
            NameTick();
            Assert.That(paintedNames.Last() == "next name", "consecutive name update observed without an RPC");
        }

        internal void ObserverRedrawsShipWhenNewLookArrivesLate(string key)
        {
            OdinShipCorePatch.Prepare(odin);
            Type type = odin!.GetType("OdinShip.ShipCustomization", true)!;

            object component = AccessTools
                .Method(typeof(OdinShipTests), "Fake")
                .MakeGenericMethod(type)
                .Invoke(null, ["customization"]);

            ZNetView nview = View(300);
            AccessTools.Field(type, "m_nview").SetValue(component, nview);
            AccessTools.Method(type, "Setup").Invoke(component, null);
            OdinShipCorePatch.Verify();
            int count = paintedNames.Count;
            nview.GetZDO().Set(key, 2);
            NameTick();
            Assert.That(paintedNames.Count, Is.EqualTo(count + 1), "the ship keeps its previous look");
            NameTick();
            Assert.That(paintedNames.Count, Is.EqualTo(count + 1), "an unchanged look was drawn again");

            // OdinShip draws the next one itself, and before we look again it's changed back
            nview.GetZDO().Set(key, 1);
            AccessTools.Method(type, "UpdateVisuals").Invoke(component, null);
            nview.GetZDO().Set(key, 2);
            NameTick();
            Assert.That(paintedNames.Count, Is.EqualTo(count + 3), "the ship keeps a look it no longer has");
        }

        internal void OnlyThePressThatOpensTheQuickMenuReachesOdinShip()
        {
            OdinShipInputPatch.Prepare(odin);
            OdinShipInputPatch.Verify();
            Frame(open: false);
            downButton = "OpenRadial";
            Assert.That(Frame(open: true, pressed: true), "the press that opens the menu was lost");
            downButton = null;
            Assert.That(!Frame(open: true, pressed: true), "a press inside the menu went through");
            downButton = "OpenRadial";
            Assert.That(!Frame(open: true, pressed: true), "a press inside the menu went through");
            Assert.That(!Frame(open: false, pressed: true), "the press that closes the menu went through");
            downButton = null;
            Assert.That(Frame(open: false, pressed: true), "the key does nothing after the menu closed");
        }

        // Whether the menu is open once the game has dealt with the key
        private static bool Frame(bool open, bool pressed = false)
        {
            downKeys.Clear();

            if (pressed)
                downKeys.Add(KeyCode.G);

            radial = open;
            return Gate(KeyCode.G);
        }

        internal void InputGatesCoverAllSixOdinShipKeys()
        {
            OdinShipInputPatch.Prepare(odin);
            OdinShipInputPatch.Verify();
            Assert.That(Enabled(typeof(OdinShipInputPatch)), "both input gates verified");

            foreach (string type in new[] { "ShipCustomizationPatch", "TurretModePatch" })
            {
                Type patchType = odin!.GetType("OdinShip." + type, true)!;
                MethodInfo method = AccessTools.Method(patchType, "Player_Update_Postfix");
                Assert.That(
                    Harmony.GetPatchInfo(method)!.Prefixes.Count(p => p.owner == "CrossModCompat.OdinShip.Input") == 1,
                    "one input gate on " + type
                );
            }

            text = true;

            foreach (KeyCode key in new[] { KeyCode.G, KeyCode.H, KeyCode.J, KeyCode.L, KeyCode.K, KeyCode.T })
            {
                downKeys.Clear();
                downKeys.Add(key);
                Assert.That(!Gate(key), "open text input blocks " + key);
            }
        }

        internal void OdinShipKeypressesBlockedByGameplayAndUiGates()
        {
            OdinShipInputPatch.Prepare(odin);
            OdinShipInputPatch.Verify();
            downKeys.Add(KeyCode.G);
            Assert.That(Gate(KeyCode.G), "ordinary input allowed");

            foreach (
                Action block in new Action[]
                {
                    () => allowInput = false,
                    () => text = true,
                    () => map = true,
                    () => radial = true,
                }
            )
            {
                allowInput = true;
                text = map = radial = false;
                block();
                Assert.That(!Gate(KeyCode.G), "UI focus blocks the actual keypress");
            }

            text = true;
            downKeys.Clear();
            Assert.That(Gate(KeyCode.G), "a frame without an OdinShip key runs the handler unchanged");
            downKeys.Add(KeyCode.G);
            allowInput = true;
            text = map = radial = false;
            Player.m_localPlayer = null!;
            Assert.That(!Gate(KeyCode.G), "missing local player blocks input");
            OdinShipInputPatch.Group.Reset();
            Assert.That(Gate(KeyCode.G), "keys follow OdinShip input when the gate is not applied");
        }

        private static bool Gate(KeyCode key) =>
            (bool)
                Invoke(
                    typeof(OdinShipInputPatch),
                    key == KeyCode.T ? "GateTurret" : "GateCustomization",
                    [Player.m_localPlayer]
                )!;

        internal void TeleportPanelBlocksPlayerOverrideAndOdinShipKeys(string teleportPath)
        {
            var teleport = Assembly.LoadFrom(teleportPath);

            PropertyInfo open = AccessTools.Property(
                teleport.GetType("TeleportEverything.ConfigurationUi.ConfigurationPanel", true),
                "IsOpen"
            );

            bool previous = (bool)open.GetValue(null, null);
            Type plugin = teleport.GetType("TeleportEverything.TeleportEverythingPlugin", true)!;
            FieldInfo? enable = AccessTools.Field(plugin, "_enableMod");
            FieldInfo? instance = enable == null ? null : AccessTools.Field(plugin, "_instance");
            object? previousInstance = instance?.GetValue(null);
            string configPath = Path.Combine(Path.GetTempPath(), "cmc-teleport-" + Guid.NewGuid() + ".cfg");
            var settings = new BepInEx.Configuration.ConfigFile(configPath, false) { SaveOnConfigSet = false };
            BepInEx.Configuration.ConfigEntry<bool> enabled = settings.Bind("General", "Enable Mod", true);
            try
            {
                if (enable != null)
                {
                    object teleportPlugin = FormatterServices.GetUninitializedObject(plugin);
                    enable.SetValue(teleportPlugin, enabled);
                    instance!.SetValue(null, teleportPlugin);
                }

                Type characterPatches = teleport.GetType("TeleportEverything.Patches.CharacterPatches", true)!;
                new Harmony(Fixture + ".Mod").Patch(
                    AccessTools.Method(typeof(Character), "TakeInput"),
                    postfix: new HarmonyMethod(AccessTools.Method(characterPatches, "Postfix"))
                );
                OdinShipInputPatch.Prepare(odin);
                OdinShipInputPatch.Verify();
                open.SetValue(null, true, null);
                downKeys.Add(KeyCode.G);
                Assert.That(Gate(KeyCode.G), "TeleportEverything's base-class hook misses Player.TakeInput");
                var errors = new List<string>();
                CompatibilityInstaller.Install(
                    guid => guid == "odinplus.TeleportEverything" ? teleport : null,
                    _ => { },
                    _ => { },
                    errors.Add
                );
                PanelInputPatch.Verify();
                Assert.That(errors.Count == 0, "audited UI group installs");

                Assert.That(
                    OdinShipInputPatch.takeInput(Fake<Player>("remote input")),
                    "open local panel does not block remote players"
                );

                foreach (KeyCode key in new[] { KeyCode.G, KeyCode.H, KeyCode.J, KeyCode.L, KeyCode.K, KeyCode.T })
                {
                    downKeys.Clear();
                    downKeys.Add(key);
                    Assert.That(!Gate(key), "open panel blocks " + key);
                    open.SetValue(null, false, null);
                    Assert.That(Gate(key), "closing the panel restores " + key);
                    open.SetValue(null, true, null);
                }

                bool disabledAllowsInput = true;
                if (enable != null)
                {
                    enabled.Value = false;
                    disabledAllowsInput = Gate(KeyCode.T);
                    enabled.Value = true;
                }

                Assert.That(
                    disabledAllowsInput,
                    "disabled TeleportEverything leaves gameplay input available before its panel closes"
                );
                open.SetValue(null, false, null);
                allowInput = false;
                Assert.That(!Gate(KeyCode.T), "closed panel retains an existing input denial");
            }
            finally
            {
                open.SetValue(null, previous, null);
                instance?.SetValue(null, previousInstance);

                if (File.Exists(configPath))
                    File.Delete(configPath);

                PanelInputPatch.Group.Reset();
            }
        }

        internal void MissingTeleportInputRegistrationRollsBackUiGroup(string teleportPath)
        {
            OdinShipInputPatch.Prepare(odin);
            OdinShipInputPatch.Verify();
            int count = Ours().Count();
            var errors = new List<string>();
            var teleport = Assembly.LoadFrom(teleportPath);
            CompatibilityInstaller.Install(
                guid => guid == "odinplus.TeleportEverything" ? teleport : null,
                _ => { },
                _ => { },
                errors.Add
            );
            new Harmony("CrossModCompat.UI.TeleportEverything").UnpatchSelf();
            PanelInputPatch.Verify();
            Assert.That(
                errors.Count == 1 && errors[0].StartsWith("UI.TeleportEverything: NOT APPLIED"),
                "deferred hook omission is visible: " + string.Join(" | ", errors)
            );
            Assert.That(Ours().Count() == count, "independent input hooks retained after verification failure");
        }

        internal void UnsupportedTeleportRejectsOnlyUiGroup()
        {
            OdinShipInputPatch.Prepare(odin);
            OdinShipInputPatch.Verify();
            int count = Ours().Count();
            var errors = new List<string>();
            CompatibilityInstaller.Install(
                guid => guid == "odinplus.TeleportEverything" ? typeof(OdinShipTests).Assembly : null,
                _ => { },
                _ => { },
                errors.Add
            );
            Assert.That(
                errors.Count == 1 && errors[0].StartsWith("UI.TeleportEverything: NOT APPLIED"),
                "unsupported UI build is visible"
            );
            Assert.That(Ours().Count() == count, "independent OdinShip input hooks retained");
            Assert.That(
                !Harmony
                    .GetAllPatchedMethods()
                    .Any(method =>
                        Harmony.GetPatchInfo(method)!.Owners.Contains("CrossModCompat.UI.TeleportEverything")
                    ),
                "rejected UI group leaves no hooks"
            );
        }

        internal void InputGroupInactiveOnDedicatedServers()
        {
            OdinShipInputPatch.Prepare(odin);
            OdinShipInputPatch.Verify();
            Assert.That(!Ours().Any(), "no server input hooks");
        }

        internal void TeleportUiGroupInactiveOnDedicatedServers()
        {
            PanelInputPatch.Prepare(typeof(OdinShipTests).Assembly);
            Assert.That(
                !Harmony
                    .GetAllPatchedMethods()
                    .Any(method =>
                        Harmony.GetPatchInfo(method)!.Owners.Contains("CrossModCompat.UI.TeleportEverything")
                    ),
                "dedicated role leaves Player input untouched"
            );
        }

        internal void MissingFishHooksRollBackOnlyFishGroup()
        {
            OdinShipCorePatch.Prepare(odin);
            OdinShipCorePatch.Verify();
            int coreHooks = Ours().Count();
            OdinShipFishPatch.Prepare(odin);
            new Harmony("CrossModCompat.OdinShip.FishPress").UnpatchSelf();
            OdinShipFishPatch.Verify();
            Assert.That(
                !Enabled(typeof(OdinShipFishPatch)) && Ours().Count() == coreHooks,
                "fish inactive; core retained"
            );
        }

        internal void CapabilityPrecedesPaymentAndOnlyOwnerAnswers()
        {
            object press = Press(200);
            Peer(100);
            Inventory inventory = InventoryWithFish(2);
            ItemDrop.ItemData held = inventory.GetAllItems().Single();
            Assert.That(Feed(press, held) && held.m_stack == 2, "query keeps inventory intact");
            long id = (long)messages.Last().Args[0];
            Assert.That(messages.Last().Method == QueryRpc && messages.Last().Target == 200, "v2 query to owner");
            Deliver(press, 999, 100, CapabilityRpc, id, true);
            Assert.That(held.m_stack == 2, "wrong capability sender ignored");
            Deliver(press, 200, 0, CapabilityRpc, id, true);
            Assert.That(held.m_stack == 2, "broadcast capability ignored");
            Deliver(press, 200, 100, CapabilityRpc, id, true);
            Assert.That(held.m_stack == 1 && messages.Last().Method == FeedRpc, "one debit after positive capability");
            var packet = new ZPackage(((ZPackage)messages.Last().Args[0]).GetArray());
            Assert.That(
                packet.ReadLong() == id && packet.ReadLong() == 700 && packet.ReadString() == "Fish1",
                "profile and allowed fish only"
            );
            Deliver(press, 999, 100, ReplyRpc, id, false);
            Assert.That(held.m_stack == 1, "forged result ignored");
            Deliver(press, 200, 100, ReplyRpc, id, true);
            Deliver(press, 200, 100, ReplyRpc, id, false);
            Assert.That(held.m_stack == 1, "a later rejection cannot refund an accepted payment");
        }

        internal void RejectionRestoresOriginalMetadataOnce()
        {
            object press = Press(200);
            Peer(100);
            Inventory inventory = InventoryWithFish(2);
            ItemDrop.ItemData held = inventory.GetAllItems().Single();
            long id = Pay(press, held);
            held.m_customData["tag"] = "changed";
            held.m_variant = 9;
            held.m_crafterID = 99;
            PressView(press).GetZDO().SetOwner(300);
            Deliver(press, 300, 100, ReplyRpc, id, false);
            Assert.That(inventory.GetAllItems().Count == 1, "new owner cannot refund old payment");
            Deliver(press, 200, 100, ReplyRpc, id, false);
            Deliver(press, 200, 100, ReplyRpc, id, false);
            ItemDrop.ItemData refund = inventory.GetAllItems().Single(i => i != held);
            Assert.That(held.m_stack == 1 && refund.m_stack == 1, "exactly one refund in a separate stack");
            bool paid = refund.m_customData["tag"] == "original" && refund.m_variant == 2 && refund.m_crafterID == 42;
            bool levels = refund.m_worldLevel == 1 && refund.m_quality == 3 && refund.m_durability == 7;
            Assert.That(paid && levels, "paid metadata preserved");
        }

        internal void FullInventoryRetainsConfirmedRefundUntilSlotFree()
        {
            object press = Press(200);
            Peer(100);
            Inventory inventory = InventoryWithFish(1);
            long id = Pay(press, inventory.GetAllItems().Single());
            Fill(inventory);
            Deliver(press, 200, 100, ReplyRpc, id, false);
            Deliver(press, 200, 100, ReplyRpc, id, false);
            Assert.That(inventory.GetAllItems().Count == 16, "refund still owed; no occupied slot overwritten");
            inventory.GetAllItems().RemoveAt(0);
            OdinShipFishPatch.Tick();
            OdinShipFishPatch.Tick();
            Assert.That(
                inventory.GetAllItems().Count == 16
                    && inventory.GetAllItems().Single(i => i.m_shared.m_name == "Fish1").m_customData["tag"]
                        == "original",
                "one native-slot restoration"
            );
        }

        internal void RefundWaitsThroughDeathAndSkipsOtherPayers()
        {
            object press = Press(200);
            Peer(100);
            Inventory original = InventoryWithFish(1);
            long id = Pay(press, original.GetAllItems().Single());
            dead = true;
            Deliver(press, 200, 100, ReplyRpc, id, false);
            dead = false;
            ViewOf(typeof(Player), player).GetZDO().Set(ZDOVars.s_playerID, 701L);
            Inventory replacement = InventoryWithFish(0);
            replacement.GetAllItems().Clear();
            OdinShipFishPatch.Tick();
            Assert.That(replacement.GetAllItems().Count == 0, "different character receives nothing");
            ViewOf(typeof(Player), player).GetZDO().Set(ZDOVars.s_playerID, 700L);
            AccessTools.Field(typeof(Player), "m_isLoading").SetValue(player, true);
            OdinShipFishPatch.Tick();
            Assert.That(
                replacement.GetAllItems().Count == 0,
                "profile loading cannot receive a refund that later load would erase"
            );
            AccessTools.Field(typeof(Player), "m_isLoading").SetValue(player, false);
            OdinShipFishPatch.Tick();
            Assert.That(
                replacement.GetAllItems().Single().m_stack == 1 && original.GetAllItems().Count == 0,
                "same payer's active inventory receives refund"
            );
        }

        internal void RefundRespectsInstalledSlotSelector()
        {
            object press = Press(200);
            Peer(100);
            Inventory inventory = InventoryWithFish(1);
            long id = Pay(press, inventory.GetAllItems().Single());
            Fill(inventory);
            AccessTools.Field(typeof(Inventory), "m_height").SetValue(inventory, 5);
            selectSlot = _ => new Vector2i(-1, -1);
            Deliver(press, 200, 100, ReplyRpc, id, false);
            Assert.That(inventory.GetAllItems().Count == 16, "reserved fifth row cannot receive refund");
            selectSlot = _ => throw new IOException("slot selector temporarily unavailable");
            OdinShipFishPatch.Tick();
            Assert.That(
                inventory.GetAllItems().Count == 16,
                "selector failure retains refund without escaping into gameplay"
            );
            inventory.GetAllItems().RemoveAt(0);
            selectSlot = _ => new Vector2i(0, 0);
            OdinShipFishPatch.Tick();
            Assert.That(inventory.GetItemAt(0, 0).m_shared.m_name == "Fish1", "selected normal cell receives refund");
        }

        internal void LostReplyAndSendFailureNeverGuessRefundOrResend()
        {
            object press = Press(200);
            Peer(100);
            Inventory inventory = InventoryWithFish(2);
            Feed(press, inventory.GetAllItems().Single());
            long id = (long)messages.Last().Args[0];
            failSend = true;
            Deliver(press, 200, 100, CapabilityRpc, id, true);
            failSend = false;
            Expire(id);
            int sends = messages.Count;
            OdinShipFishPatch.Tick();
            OdinShipFishPatch.Tick();
            Assert.That(
                inventory.GetAllItems().Single().m_stack == 1 && messages.Count == sends,
                "uncertain payment retained; no fabricated refund"
            );
            Deliver(press, 200, 100, ReplyRpc, id, false);
            Assert.That(inventory.GetAllItems().Single().m_stack == 2, "late rejection returns fish once");
        }

        internal void PaidReceiverRecordsMissingPlayerRejection()
        {
            object press = Press(200);
            playerLoaded = false;
            Receive(press, 100, Packet(1));
            Receive(press, 100, Packet(1));
            Assert.That(
                QueueSize(press) == 0
                    && messages.Count == 2
                    && messages.All(m => m.Method == ReplyRpc && !(bool)m.Args[1]),
                "one recorded rejection, repeated reply, no queue or world drop"
            );
        }

        internal void SynchronousLocalRoutingCompletesBeforeSendThrows()
        {
            object press = Press(200);
            Peer(100);
            Inventory inventory = InventoryWithFish(2);
            failAfterFeed = true;

            onSend = (destination, method, args) =>
            {
                long sender = destination == 200 ? 100 : 200;
                Peer(destination);
                Deliver(press, sender, destination, method, args);
            };

            Assert.That(Feed(press, inventory.GetAllItems().Single()), "synchronous feed handled");
            Assert.That(
                QueueSize(press) == 1 && inventory.GetAllItems().Single().m_stack == 1,
                "completed acceptance is not changed into uncertainty or a duplicate refund"
            );
        }

        internal void RefundCallbacksCannotRestoreSameFishTwice()
        {
            object press = Press(200);
            Peer(100);
            Inventory inventory = InventoryWithFish(2);
            long id = Pay(press, inventory.GetAllItems().Single());
            bool previous = Player.m_localPlayerExists;
            Player.m_localPlayerExists = true;

            try
            {
                inventory.m_onChanged = () =>
                {
                    OdinShipFishPatch.Tick();
                    throw new IOException("callback after restored item");
                };

                Deliver(press, 200, 100, ReplyRpc, id, false);
                Assert.That(
                    inventory.GetAllItems().Single().m_stack == 2,
                    "consumed working copy closes refund despite callback exception and reentrant tick"
                );
            }
            finally
            {
                Player.m_localPlayerExists = previous;
                inventory.m_onChanged = null;
            }
        }

        // Freeing a slot triggers refund -> Inventory.Changed -> nested Tick
        // while the outer Tick is still walking payments
        internal void NestedUpdateInRefundCallbackLeavesOuterIntact()
        {
            object press = Press(200);
            Peer(100);
            Inventory inventory = InventoryWithFish(1);
            long id = Pay(press, inventory.GetAllItems().Single());
            Fill(inventory);
            Deliver(press, 200, 100, ReplyRpc, id, false);
            inventory.GetAllItems().RemoveAt(0);
            int nested = 0;
            bool previous = Player.m_localPlayerExists;
            Player.m_localPlayerExists = true;

            try
            {
                inventory.m_onChanged = () =>
                {
                    nested++;
                    OdinShipFishPatch.Tick();
                };

                OdinShipFishPatch.Tick();
                Assert.That(
                    nested > 0 && inventory.GetAllItems().Count(i => i.m_shared.m_name == "Fish1") == 1,
                    "one restoration; the outer update finishes"
                );
            }
            finally
            {
                Player.m_localPlayerExists = previous;
                inventory.m_onChanged = null;
            }
        }

        internal void FailedDebitCallbackRestoresFishWithoutPayment()
        {
            object press = Press(200);
            Peer(100);
            Inventory inventory = InventoryWithFish(2);
            inventory.m_onChanged = () => throw new IOException("callback after debit");
            Pay(press, inventory.GetAllItems().Single());
            Assert.That(
                inventory.GetAllItems().Single().m_stack == 2 && messages.All(m => m.Method != FeedRpc),
                "inventory mutation rolled back before dispatch"
            );
            inventory.m_onChanged = null;
        }

        internal void PendingPaymentsBoundedAndEndedSessionCannotCredit()
        {
            object press = Press(200);
            Peer(100);
            Inventory inventory = InventoryWithFish(50);
            ItemDrop.ItemData second = Item();
            second.m_stack = 15;
            second.m_gridPos = new Vector2i(1, 0);
            inventory.GetAllItems().Add(second);

            for (int i = 0; i < 64; i++)
                Pay(press, inventory.GetAllItems()[0]);

            Assert.That(
                !Feed(press, inventory.GetAllItems()[0]) && inventory.GetAllItems().Single().m_stack == 1,
                "limit precedes debit"
            );
            Peer(300);
            OdinShipFishPatch.Tick();
            Assert.That(inventory.GetAllItems().Single().m_stack == 1, "no refund across sessions");
        }

        internal void AcceptedReceiptSurvivesPlayerUnloadAndOwnerChange()
        {
            object press = Press(200);
            Receive(press, 100, Packet(2));
            playerLoaded = false;
            PressView(press).GetZDO().SetOwner(300);
            Receive(press, 100, Packet(2));
            Assert.That(
                QueueSize(press) == 1 && messages.Count == 2 && messages.All(m => (bool)m.Args[1]),
                "replay returns prior acceptance"
            );
        }

        internal void RoutedReceiverRejectsBroadcastAndAcceptsAddressedFeed()
        {
            object press = Press(200);
            Deliver(press, 100, 0, FeedRpc, Packet(4));
            Assert.That(QueueSize(press) == 0, "broadcast cannot queue");
            Receive(press, 100, Packet(4));
            Assert.That(QueueSize(press) == 1, "addressed feed queues one fish");
        }

        internal void RepeatedFishRegistrationPreservesCapabilityResponses()
        {
            object press = Press(200);
            OdinShipFishPatch.Register(press);
            OdinShipFishPatch.Register(press);
            Deliver(press, 100, 200, QueryRpc, 55L);
            Assert.That(
                messages.Count == 1
                    && messages[0].Target == 100
                    && messages[0].Method == CapabilityRpc
                    && (long)messages[0].Args[0] == 55L
                    && (bool)messages[0].Args[1],
                "verified owner answers once after repeated registration"
            );
        }

        internal void UnsupportedAbsentAndExpiredCapabilityRetainEveryFish()
        {
            foreach (string mode in new[] { "unsupported", "expired", "owner changed" })
            {
                object press = Press(200);
                Peer(100);
                Inventory inventory = InventoryWithFish(2);
                ItemDrop.ItemData held = inventory.GetAllItems().Single();
                Feed(press, held);
                long id = (long)messages.Last().Args[0];

                if (mode == "expired")
                {
                    Expire(id);
                    OdinShipFishPatch.Tick();
                }

                if (mode == "owner changed")
                    PressView(press).GetZDO().SetOwner(300);

                Deliver(press, 200, 100, CapabilityRpc, id, mode != "unsupported");
                Assert.That(held.m_stack == 2, mode + " cannot debit");
            }

            object noOwner = Press(0);
            Inventory untouched = InventoryWithFish(2);
            Assert.That(!Feed(noOwner, untouched.GetAllItems().Single()), "zero owner refused");
            Assert.That(notifications.Count > 0, "player receives feedback");
        }

        internal void DelayedCapabilityRechecksActorItemRangeAndBusy()
        {
            foreach (string mode in new[] { "item", "range", "dead", "busy", "inventory", "loading" })
            {
                object press = Press(200);
                Peer(100);
                Inventory inventory = InventoryWithFish(2);
                ItemDrop.ItemData held = inventory.GetAllItems().Single();
                Feed(press, held);
                long id = (long)messages.Last().Args[0];

                if (mode == "item")
                    inventory.GetAllItems().Clear();

                if (mode == "range")
                    position = new Vector3(20, 0, 0);

                if (mode == "dead")
                    dead = true;

                if (mode == "loading")
                    AccessTools.Field(typeof(Player), "m_isLoading").SetValue(player, true);

                if (mode == "busy")
                    PressView(press).GetZDO().Set("FP_IsProcessing".GetStableHashCode(), true);

                if (mode == "inventory")
                    InventoryWithFish(2);

                Deliver(press, 200, 100, CapabilityRpc, id, true);
                Assert.That(held.m_stack == 2, mode + " cancels before debit");
                position = Vector3.zero;
                dead = false;
                AccessTools.Field(typeof(Player), "m_isLoading").SetValue(player, false);
            }
        }

        internal void ReceiverDeniesOwnershipCapacityProcessingIdentityRangeWard()
        {
            foreach (string mode in new[] { "owner", "full", "busy", "sender", "range", "ward" })
            {
                object press = Press(mode == "owner" ? 300 : 200);
                Peer(200);

                if (mode == "full")
                    PressView(press).GetZDO().Set("FP_queued".GetStableHashCode(), 10);

                if (mode == "busy")
                    PressView(press).GetZDO().Set("FP_IsProcessing".GetStableHashCode(), true);

                if (mode == "range")
                    position = new Vector3(20, 0, 0);

                if (mode == "ward")
                {
                    PrivateArea ward = Fake<PrivateArea>("ward");
                    AccessTools.Field(typeof(PrivateArea), "m_piece").SetValue(ward, Fake<Piece>("ward piece"));
                    AccessTools.Field(typeof(PrivateArea), "m_allAreas").SetValue(null, new List<PrivateArea> { ward });
                    wardCreator = 900;
                    permittedPlayer = 0;
                }

                int before = QueueSize(press);
                Receive(press, mode == "sender" ? 999 : 100, Packet(3));
                Assert.That(
                    QueueSize(press) == before && !(bool)messages.Last().Args[1],
                    mode + " rejected without receiver item creation"
                );
                position = Vector3.zero;
                AccessTools.Field(typeof(PrivateArea), "m_allAreas").SetValue(null, new List<PrivateArea>());
            }
        }

        internal void VcpStationRpcAndZdoReadsInstallOrder(bool vcpFirst, Type stationRefund, Type reads)
        {
            var vcp = new Harmony(Fixture + ".Mod");

            void InstallVcp()
            {
                vcp.Patch(
                    AccessTools.Method(typeof(ZNetView), "HandleRoutedRPC"),
                    prefix: new HarmonyMethod(AccessTools.Method(stationRefund, "HandleRoutedRpcPrefix")),
                    postfix: new HarmonyMethod(AccessTools.Method(stationRefund, "HandleRoutedRpcPostfix"))
                );
                vcp.CreateClassProcessor(reads).Patch();
            }

            FieldInfo route = AccessTools.Field(stationRefund, "_target");
            object previous = route.GetValue(null);
            try
            {
                if (vcpFirst)
                    InstallVcp();

                object press = Press(200);

                if (!vcpFirst)
                    InstallVcp();

                PressView(press).GetZDO().Set("shipName", "replicated name");
                Assert.That(
                    PressView(press).GetZDO().GetString("shipName") == "replicated name",
                    "VCP reads preserve authoritative name data"
                );
                Peer(100);
                Inventory inventory = InventoryWithFish(2);
                long id = Pay(press, inventory.GetAllItems().Single());
                Assert.That(
                    inventory.GetAllItems().Single().m_stack == 1,
                    "one paid fish through the shared routed handler"
                );
                Deliver(press, 200, 100, ReplyRpc, id, false);
                Assert.That(
                    inventory.GetAllItems().Single().m_stack == 2,
                    "one inventory refund without a station world drop"
                );
            }
            finally
            {
                route.SetValue(null, previous);
            }
        }
    }
}
