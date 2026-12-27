using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

// The game's own window, box and inventories. Only what they draw is left out
[TestFixture]
[ClientOnly]
public sealed class OpenHoldTests
{
    private const string Fixture = "CrossModCompat.Tests.OpenHold";
    private const long Me = 41;
    private const long Other = 42;

    private static readonly int version = "itemsVersion".GetStableHashCode();
    private static bool isServer;
    private static bool visible;
    private static bool? answered;

    private readonly Dictionary<FieldInfo, object?> saved = [];
    private readonly Harmony fixture = new Harmony(Fixture);
    private readonly Inventory bag = new Inventory("bag", null, 8, 4);
    private Inventory hold = null!;
    private Container container = null!;
    private InventoryGui window = null!;
    private InventoryGrid bagGrid = null!;
    private InventoryGrid holdGrid = null!;
    private Player player = null!;
    private ZDOMan man = null!;
    private ZRpc connection = null!;
    private ZDO box = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        Hook(AccessTools.PropertyGetter(typeof(Time), "time"), nameof(Now));
        Hook(AccessTools.Method(typeof(ZDOMan), "AddIfPortal"), nameof(Skip));
        Hook(AccessTools.Method(typeof(ZDOMan), "SetDirtySector"), nameof(Skip));
        Hook(AccessTools.Method(typeof(ZDO), "SetSector"), nameof(Skip));
        Hook(AccessTools.Method(typeof(ZRpc), "Invoke"), nameof(Skip));
        Hook(
            AccessTools.Method(typeof(ZNetView), "InvokeRPC", [typeof(long), typeof(string), typeof(object[])]),
            nameof(Answer)
        );
        Hook(AccessTools.Method(typeof(Container), "CheckAccess"), nameof(Yes));
        Hook(AccessTools.Method(typeof(ZLog), "Log"), nameof(Skip));
        Hook(AccessTools.Method(typeof(ZInput), "IsTouchActive"), nameof(No));
        Hook(AccessTools.Method(typeof(ZNet), "IsServer"), nameof(IsServer));
        Hook(AccessTools.Method(typeof(ZNet), "IsDedicated"), nameof(No));
        Hook(AccessTools.Method(typeof(ZNetScene), "InActiveArea", [typeof(Vector3), typeof(Vector3)]), nameof(Yes));
        Hook(AccessTools.PropertyGetter(typeof(UnityEngine.Object), "name"), nameof(Name));
        Hook(AccessTools.Method(typeof(UnityEngine.Object), "Destroy", [typeof(UnityEngine.Object)]), nameof(Skip));
        Hook(AccessTools.PropertyGetter(typeof(Component), "transform"), nameof(TransformOf));
        Hook(AccessTools.PropertyGetter(typeof(Component), "gameObject"), nameof(ObjectOf));
        Hook(AccessTools.PropertyGetter(typeof(Transform), "position"), nameof(Origin));
        Hook(AccessTools.PropertyGetter(typeof(Transform), "rotation"), nameof(Straight));
        Hook(AccessTools.Method(typeof(Animator), "GetBool", [typeof(string)]), nameof(Yes));
        Hook(AccessTools.Method(typeof(GameObject), "SetActive"), nameof(SetVisible));
        Hook(AccessTools.Method(typeof(SplitDialog), "SetActive"), nameof(Skip));
        Hook(
            AccessTools.Method(typeof(Inventory), "AddItem", [typeof(int), typeof(ItemDrop.ItemData), typeof(bool)]),
            nameof(AddWood)
        );
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        OpenHoldPatch.Group.Reset();
        TakeoverPatch.Group.Reset();
        ChestRegistry.Reset();
        fixture.UnpatchSelf();

        foreach (KeyValuePair<FieldInfo, object?> field in saved)
            field.Key.SetValue(null, field.Value);
    }

    [SetUp]
    public void SetUp()
    {
        isServer = false;
        visible = true;
        answered = null;
        bag.RemoveAll();
        SetUpWorld();
        SetUpWindow();

        TakeoverPatch.Group.Reset();
        TakeoverPatch.Prepare();
        TakeoverPatch.Verify();
        OpenHoldPatch.Group.Reset();
        OpenHoldPatch.Prepare(multiUser: null);
        OpenHoldPatch.Verify();
        Assert.That(TakeoverPatch.Group.Enabled && OpenHoldPatch.Group.Enabled, "the groups did not install");
    }

    // The game leaves an open window alone, and the next thing you do puts everything back that somebody else took.
    // It's the same for the host of a world
    [TestCase(false, Me, 6)]
    [TestCase(true, Me, 6)]
    [TestCase(true, Other, 5)]
    public void OpenWindowShowsWhatSomebodyElseDid(bool hosted, long owner, int ownerRevision)
    {
        isServer = hosted;
        Open(wood: 1);
        uint dataRevision = owner == Me ? 200u : box.DataRevision;
        Receive(owner, ownerRevision, dataRevision, number: hosted ? 5L : 6L, wood: 2);
        Assert.That(Wood(hold), Is.EqualTo(2), "the window still shows what was in it before");
        Assert.That(container.IsInUse(), "the window closed");
        PutInOneMore();
        Assert.That(Wood(Saved()), Is.EqualTo(3), "what somebody else put in is gone");
    }

    // The game looks once a second, and never again once the window is open
    [TestCase(true)]
    [TestCase(false)]
    public void WindowOpensWithWhatIsInTheBox(bool drawn)
    {
        Load(wood: 1);
        Receive(Me, ownerRevision: 6, dataRevision: 200, number: 6L, wood: 2);

        if (drawn)
            container.SetInUse(true);

        PutInOneMore();
        Assert.That(Wood(Saved()), Is.EqualTo(3), "what somebody else put in is gone");
    }

    // Mods take things out of closed boxes too, and the game only looks into those once a second
    [TestCase(false)]
    [TestCase(true)]
    public void ClosedBoxHasWhatIsReallyInIt(bool hosted)
    {
        isServer = hosted;
        Load(wood: 1);
        Receive(Me, ownerRevision: 6, dataRevision: 200, number: hosted ? 5L : 6L, wood: 2);
        Assert.That(Wood(hold), Is.EqualTo(2), "it still has what was in it before");
        Assert.That(container.IsInUse(), Is.False);

        // The game still has to close the lid, and to remove a crate that's empty
        Assert.That(AccessTools.Method(typeof(Container), "Load").Invoke(container, []), Is.True);
    }

    // It takes until the next frame before the window is gone
    [TestCase(InventoryGrid.Modifier.Select)]
    [TestCase(InventoryGrid.Modifier.Move)]
    public void NothingGoesIntoABoxYouJustLost(InventoryGrid.Modifier modifier)
    {
        Open(wood: 1);
        ItemDrop.ItemData item = Piece(1);
        bag.GetAllItems().Add(item);

        if (modifier == InventoryGrid.Modifier.Select)
        {
            Set(window, "m_dragGo", Fake<GameObject>());
            Set(window, "m_dragItem", item);
            Set(window, "m_dragInventory", bag);
            Set(window, "m_dragAmount", 1);
        }

        Receive(Other, ownerRevision: 7, box.DataRevision, number: 5L, wood: 1);
        InventoryGrid grid = modifier == InventoryGrid.Modifier.Select ? holdGrid : bagGrid;
        AccessTools
            .Method(typeof(InventoryGui), "OnSelectedItem")
            .Invoke(
                window,
                [grid, modifier == InventoryGrid.Modifier.Select ? null : item, new Vector2i(1, 0), modifier]
            );
        Assert.That(Wood(bag), Is.EqualTo(1), "it's in a box that isn't yours");
    }

    // MultiUserChest asks the owner to put it in. There has to be one, and mods can keep it out of their boxes
    [TestCase(Other, false, true)]
    [TestCase(Other, true, false)]
    [TestCase(0, false, false)]
    public void MultiUserChestGetsWhatItTakesCareOf(long owner, bool ignored, bool goes)
    {
        OpenHoldPatch.Group.Reset();
        OpenHoldPatch.Prepare(multiUser: typeof(OpenHoldTests).Assembly);
        OpenHoldPatch.Verify();
        Open(wood: 1);

        if (ignored)
            ZDOExtraData.Set(box.m_uid, "MUC_Ignore".GetStableHashCode(), 1);

        box.SetOwnerInternal(owner);
        PutInOneMore();
        Assert.That(Wood(bag), Is.EqualTo(goes ? 0 : 1));
    }

    // Handing it over would leave it behind
    [TestCase(true)]
    [TestCase(false)]
    public void NobodyGetsWhatYouBringThroughAPortal(bool traveling)
    {
        Load(wood: 1);
        ZDOExtraData.Set(box.m_uid, ZDOVars.s_tamed, 1);
        Set(player, "m_teleporting", traveling);
        AccessTools.Method(typeof(Container), "RPC_RequestOpen").Invoke(container, [Other, 0L]);
        Assert.That(box.GetOwner(), Is.EqualTo(traveling ? Me : Other));
        Assert.That(answered, Is.EqualTo(!traveling), "they don't hear anything back");
    }

    // The window only hides, and it's still where the game puts your things
    [Test]
    public void NothingGoesIntoABoxThatIsNotYoursAnyMore()
    {
        Open(wood: 1);
        Receive(Other, ownerRevision: 7, dataRevision: 200, number: 6L, wood: 2);
        AccessTools.Method(typeof(InventoryGui), "UpdateContainer").Invoke(window, [player]);
        Assert.That(visible, Is.False);
        PutInOneMore();
        Assert.That(Wood(bag), Is.EqualTo(1), "it's in a box that nobody can see");
        AccessTools.Method(typeof(InventoryGui), "OnStackAll").Invoke(window, []);
        Assert.That(Wood(bag), Is.EqualTo(1), "it's in a box that nobody can see");

        // It comes back, and somebody else has used it since
        Receive(Other, ownerRevision: 7, dataRevision: 201, number: 7L, wood: 4);
        AccessTools.Method(typeof(Container), "CheckForChanges").Invoke(container, []);
        Receive(Me, ownerRevision: 8, dataRevision: 202, number: 7L, wood: 4);
        container.SetInUse(true);
        Assert.That(Wood(hold), Is.EqualTo(4), "the window still shows what was in it before");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void DraggingEndsWhenTheItemIsGone(bool splitting)
    {
        Open(wood: 3);
        ItemDrop.ItemData item = hold.GetItemAt(0, 0);
        Set(window, "m_dragGo", splitting ? null : Fake<GameObject>());
        Set(window, splitting ? "m_splitItem" : "m_dragItem", item);
        Set(window, splitting ? "m_splitInventory" : "m_dragInventory", hold);
        Receive(Me, ownerRevision: 6, dataRevision: 200, number: 6L, wood: 2);
        Assert.That(Get(window, "m_splitItem"), Is.Null);
        Assert.That(Get(window, "m_dragItem"), Is.Null);
        Assert.That(Get(window, "m_isSplitDropping"), Is.False);
    }

    private void SetUpWorld()
    {
        connection = Fake<ZRpc>();
        ZNetPeer peer = Fake<ZNetPeer>();
        peer.m_rpc = connection;
        peer.m_uid = Other;
        man = Fake<ZDOMan>();
        box = Fake<ZDO>();
        box.m_uid = new ZDOID(Other, 9);
        ZDOExtraData.Release(box, box.m_uid);
        Set(man, "m_sessionID", Me);
        Set(man, "m_objectsByID", new Dictionary<ZDOID, ZDO> { [box.m_uid] = box });
        Set(man, "m_peers", new List<ZDOMan.ZDOPeer> { new() { m_peer = peer } });
        Set(man, "m_clientChangeQueue", new HashSet<ZDOID>());
        Replace(typeof(ZDOMan), "s_instance", man);
        ZNet net = Fake<ZNet>();
        Set(net, "m_players", new List<ZNet.PlayerInfo>());
        Replace(typeof(ZNet), "m_instance", net);
        box.SetOwnerInternal(Me);
        box.OwnerRevision = 6;
        box.DataRevision = 100;
        ZDOExtraData.Set(box.m_uid, version, 5L);
    }

    private void SetUpWindow()
    {
        ZNetView view = Fake<ZNetView>();
        Set(view, "m_zdo", box);
        FieldInfo messages = AccessTools.Field(typeof(ZNetView), "m_functions");
        messages.SetValue(view, Activator.CreateInstance(messages.FieldType));
        player = Fake<Player>();
        Set(player, "m_nview", view);
        Set(player, "m_inventory", bag);
        FieldInfo actions = AccessTools.Field(typeof(Player), "m_actionQueue");
        actions.SetValue(player, Activator.CreateInstance(actions.FieldType));
        Replace(typeof(Player), "m_localPlayer", player);

        hold = new Inventory("hold", null, 4, 2);
        container = Fake<Container>();
        container.m_height = 2;
        container.m_openEffects = new EffectList();
        container.m_closeEffects = new EffectList();
        Set(container, "m_nview", view);
        Set(container, "m_inventory", hold);
        ChestRegistry.Reset();
        ChestRegistry.Track(container);
        hold.m_onChanged = AccessTools.MethodDelegate<Action>(
            AccessTools.Method(typeof(Container), "OnContainerChanged"),
            container
        );

        bagGrid = Fake<InventoryGrid>();
        Set(bagGrid, "m_inventory", bag);
        holdGrid = Fake<InventoryGrid>();
        Set(holdGrid, "m_inventory", hold);
        window = Fake<InventoryGui>();
        window.m_container = Fake<RectTransform>();
        window.m_playerGrid = bagGrid;
        window.m_moveItemEffects = new EffectList();
        window.m_splitDialog = Fake<SplitDialog>();
        window.m_splitDialog.m_splitSlider = Fake<Slider>();
        Set(window, "m_containerGrid", holdGrid);
        Set(window, "m_uiGroups", Array.Empty<UIGroupHandler>());
        Set(window, "m_animator", Fake<Animator>());
        Set(window, "m_currentContainer", container);
        Replace(typeof(InventoryGui), "m_instance", window);
    }

    private void Load(int wood)
    {
        ZDOExtraData.Set(box.m_uid, ZDOVars.s_items, Contents(wood));
        AccessTools.Method(typeof(Container), "Load").Invoke(container, []);
        Assert.That(Wood(hold), Is.EqualTo(wood));
    }

    private void Open(int wood)
    {
        Load(wood);
        container.SetInUse(true);
        Assert.That(container.IsInUse());
    }

    private void PutInOneMore()
    {
        ItemDrop.ItemData item = Piece(1);
        bag.GetAllItems().Add(item);
        AccessTools
            .Method(typeof(InventoryGui), "OnSelectedItem")
            .Invoke(window, [bagGrid, item, Vector2i.zero, InventoryGrid.Modifier.Move]);
    }

    private Inventory Saved()
    {
        var inventory = new Inventory("saved", null, 4, 2);
        inventory.Load(new ZPackage(box.GetByteArray(ZDOVars.s_items)));
        return inventory;
    }

    private static int Wood(Inventory inventory) => inventory.CountItems("Wood");

    private static byte[] Contents(int wood)
    {
        var inventory = new Inventory("saved", null, 4, 2);
        inventory.GetAllItems().Add(Piece(wood));
        var package = new ZPackage();
        inventory.Save(package);
        return package.GetArray();
    }

    private static ItemDrop.ItemData Piece(int count) =>
        new()
        {
            m_dropPrefab = Fake<GameObject>(),
            m_shared = new ItemDrop.ItemData.SharedData { m_name = "Wood", m_maxStackSize = 50 },
            m_stack = count,
            m_quality = 1,
        };

    private void Receive(long owner, int ownerRevision, uint dataRevision, long number, int wood)
    {
        const int longs = 1 << 5;
        const int byteArrays = 1 << 7;
        var contents = new ZPackage();
        contents.Write((ushort)(longs | byteArrays));
        contents.Write(0);
        contents.WriteNumItems(1);
        contents.Write(version);
        contents.Write(number);
        contents.WriteNumItems(1);
        contents.Write(ZDOVars.s_items);
        contents.Write(Contents(wood));

        var update = new ZPackage();
        update.Write(0);
        update.Write(box.m_uid);
        update.Write((ushort)ownerRevision);
        update.Write(dataRevision);
        update.Write(owner);
        update.Write(Vector3.zero);
        update.Write(contents);
        update.Write(ZDOID.None);
        update.SetPos(0);
        AccessTools.Method(typeof(ZDOMan), "RPC_ZDOData").Invoke(man, [connection, update]);
    }

    private void Hook(MethodBase target, string prefix) =>
        fixture.Patch(target, prefix: new HarmonyMethod(typeof(OpenHoldTests), prefix));

    private void Replace(Type type, string name, object? value)
    {
        FieldInfo field = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.Name, name);
        if (!saved.ContainsKey(field))
            saved[field] = field.GetValue(null);

        field.SetValue(null, value);
    }

    private static void Set(object target, string name, object? value) =>
        AccessTools.Field(target.GetType(), name).SetValue(target, value);

    private static object? Get(object target, string name) =>
        AccessTools.Field(target.GetType(), name).GetValue(target);

    private static T Fake<T>()
        where T : class
    {
        var result = (T)FormatterServices.GetUninitializedObject(typeof(T));

        if (result is UnityEngine.Object)
            AccessTools.Field(typeof(T), "m_CachedPtr").SetValue(result, new IntPtr(93001));

        return result;
    }

    private static bool Now(ref float __result)
    {
        __result = 1f;
        return false;
    }

    private static bool IsServer(ref bool __result)
    {
        __result = isServer;
        return false;
    }

    private static bool Yes(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool No(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool Name(ref string __result)
    {
        __result = "Wood";
        return false;
    }

    private static bool TransformOf(ref Transform __result)
    {
        __result = Fake<Transform>();
        return false;
    }

    private static bool ObjectOf(ref GameObject __result)
    {
        __result = Fake<GameObject>();
        return false;
    }

    private static bool Origin(ref Vector3 __result)
    {
        __result = Vector3.zero;
        return false;
    }

    private static bool Straight(ref Quaternion __result)
    {
        __result = Quaternion.identity;
        return false;
    }

    private static bool SetVisible(bool value)
    {
        visible = value;
        return false;
    }

    private static bool AddWood(Inventory __instance, ItemDrop.ItemData __1, ref bool __result)
    {
        __1.m_shared = new ItemDrop.ItemData.SharedData { m_name = "Wood", m_maxStackSize = 50 };
        __1.m_dropPrefab = Fake<GameObject>();
        __instance.GetAllItems().Add(__1);
        __result = true;
        return false;
    }

    private static bool Answer(string method, object[] parameters)
    {
        if (method == "RPC_OpenResponse")
            answered = (bool)parameters[0];

        return false;
    }

    private static bool Skip() => false;
}
