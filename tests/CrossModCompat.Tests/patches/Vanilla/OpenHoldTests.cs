using System;
using System.Collections.Generic;
using System.Reflection;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using static Fakes;
using static ZdoLab;

// The game's own window, box and inventories. Drawing and sending are left out, and every item that loads is wood
// because there's no ObjectDB here
[TestFixture]
[ClientOnly]
public sealed class OpenHoldTests
{
    private const string Fixture = "CrossModCompat.Tests.OpenHold";
    private const long Me = 41;
    private const long Other = 42;

    private static bool isServer;
    private static bool? answered;

    private readonly ZdoLab lab = new(Fixture);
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
        lab.Hook(AccessTools.PropertyGetter(typeof(Time), "time"), Now);
        lab.Hook(AccessTools.Method(typeof(ZDOMan), "AddIfPortal"), Skip);
        lab.Hook(AccessTools.Method(typeof(ZDOMan), "SetDirtySector"), Skip);
        lab.Hook(AccessTools.Method(typeof(ZDO), "SetSector"), Skip);
        lab.Hook(AccessTools.Method(typeof(ZRpc), "Invoke"), Skip);
        lab.Hook(
            AccessTools.Method(typeof(ZNetView), "InvokeRPC", [typeof(long), typeof(string), typeof(object[])]),
            Answer
        );
        lab.Hook(AccessTools.Method(typeof(Container), "CheckAccess"), Yes);
        lab.Hook(AccessTools.Method(typeof(ZLog), "Log"), Skip);
        lab.Hook(AccessTools.Method(typeof(ZInput), "IsTouchActive"), No);
        lab.Hook(AccessTools.Method(typeof(ZNet), "IsServer"), IsServer);
        lab.Hook(AccessTools.Method(typeof(ZNet), "IsDedicated"), No);
        lab.Hook(AccessTools.Method(typeof(ZNetScene), "InActiveArea", [typeof(Vector3), typeof(Vector3)]), Yes);
        lab.Hook(AccessTools.PropertyGetter(typeof(UnityEngine.Object), "name"), Name);
        lab.Hook(AccessTools.Method(typeof(UnityEngine.Object), "Destroy", [typeof(UnityEngine.Object)]), Skip);
        lab.Hook(AccessTools.PropertyGetter(typeof(Component), "transform"), TransformOf);
        lab.Hook(AccessTools.PropertyGetter(typeof(Component), "gameObject"), ObjectOf);
        lab.Hook(AccessTools.PropertyGetter(typeof(Transform), "position"), Origin);
        lab.Hook(AccessTools.PropertyGetter(typeof(Transform), "rotation"), Straight);
        lab.Hook(AccessTools.Method(typeof(SplitDialog), "SetActive"), Skip);
        lab.Hook(
            AccessTools.Method(typeof(Inventory), "AddItem", [typeof(int), typeof(ItemDrop.ItemData), typeof(bool)]),
            AddWood
        );
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        OpenHoldPatch.Group.Reset();
        TakeoverPatch.Group.Reset();
        ChestRegistry.Reset();
        lab.Dispose();
    }

    [SetUp]
    public void SetUp()
    {
        Clock = 1f;
        isServer = false;
        answered = null;
        bag.RemoveAll();
        SetUpWorld();
        SetUpWindow();

        TakeoverPatch.Group.Reset();
        TakeoverPatch.Prepare();
        TakeoverPatch.Group.Confirm();
        OpenHoldPatch.Group.Reset();
        OpenHoldPatch.Prepare(multiUser: null);
        OpenHoldPatch.Group.Confirm();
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
    [Test]
    public void WindowOpensWithWhatIsInTheBox()
    {
        Load(wood: 1);

        // Or it loads the box as soon as the update is in
        TakeoverPatch.Group.Reset();
        Receive(Me, ownerRevision: 6, dataRevision: 200, number: 6L, wood: 2);
        PutInOneMore();
        Assert.That(Wood(Saved()), Is.EqualTo(3), "what somebody else put in is gone");
    }

    // Mods take things out of closed boxes too, and the game only looks into those once a second
    [Test]
    public void ClosedBoxHasWhatIsReallyInIt()
    {
        Load(wood: 1);
        Receive(Me, ownerRevision: 6, dataRevision: 200, number: 6L, wood: 2);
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
        OpenHoldPatch.Group.Confirm();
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
        bag.GetAllItems().Add(Piece(1));
        AccessTools.Method(typeof(InventoryGui), "OnStackAll").Invoke(window, []);
        Assert.That(Wood(bag), Is.EqualTo(1), "it's in a box that nobody can see");

        // The game looks into it once a second
        AccessTools.Method(typeof(Container), "CheckForChanges").Invoke(container, []);
        Assert.That(container.IsInUse(), Is.False, "nobody else can ever open it again");
    }

    // Every item is a new one after the update, and other mods' slots take an old one without looking
    [TestCase(true)]
    [TestCase(false)]
    public void DraggingEndsWhenTheItemIsGone(bool splitting)
    {
        Open(wood: 3);
        Set(window, "m_dragGo", splitting ? null : Fake<GameObject>());
        Set(window, splitting ? "m_splitItem" : "m_dragItem", hold.GetItemAt(0, 0));
        Set(window, splitting ? "m_splitInventory" : "m_dragInventory", hold);
        Receive(Me, ownerRevision: 6, dataRevision: 200, number: 6L, wood: 2);
        Assert.That(Get(window, "m_splitItem"), Is.Null);
        Assert.That(Get(window, "m_dragItem"), Is.Null);
    }

    [Test]
    public void LosingTheStackAfterSplittingItClearsDropFocus()
    {
        Open(wood: 3);
        Drag(amount: 2);
        PropertyInfo dropping = AccessTools.Property(typeof(InventoryGui), "IsSplitDropping");
        dropping.SetValue(window, true);
        Receive(Me, ownerRevision: 6, dataRevision: 200, number: 6L, wood: 2);
        Assert.That(Get(window, "m_dragItem"), Is.Null);
        Assert.That(dropping.GetValue(window), Is.False);
        Assert.That(bagGrid.m_showDropFocus || holdGrid.m_showDropFocus, Is.False);
    }

    // MultiUserChest picks up the item that's in the same slot now
    [Test]
    public void MultiUserChestKeepsWhatYouAreDragging()
    {
        Assembly multiUser = Program.LoadOrIgnore("MultiUserChest.dll");
        MethodInfo load = AccessTools.Method(typeof(Inventory), "Load", [typeof(ZPackage)]);

        MethodInfo select = AccessTools.Method(
            multiUser.GetType("MultiUserChest.Patches.InventoryGuiPatch", true),
            "InventorySelectSameItemAfterLoad"
        );

        var mod = new Harmony(Fixture + ".MultiUserChest");
        mod.Patch(load, postfix: new HarmonyMethod(select));

        try
        {
            Open(wood: 3);
            Drag(amount: 3);
            Receive(Me, ownerRevision: 6, dataRevision: 200, number: 6L, wood: 2);
            Assert.That(Get(window, "m_dragItem"), Is.SameAs(hold.GetItemAt(0, 0)), "it's off your cursor");
            Assert.That(Get(window, "m_dragInventory"), Is.SameAs(hold));
            Assert.That(Get(window, "m_dragAmount"), Is.EqualTo(2));
        }
        finally
        {
            mod.UnpatchSelf();
        }
    }

    private void SetUpWorld()
    {
        connection = Fake<ZRpc>();
        ZNetPeer peer = Fake<ZNetPeer>();
        peer.m_rpc = connection;
        peer.m_uid = Other;
        man = Fake<ZDOMan>();
        Set(man, "m_sessionID", Me);
        Set(man, "m_objectsByID", new Dictionary<ZDOID, ZDO>());
        Set(man, "m_peers", new List<ZDOMan.ZDOPeer> { new() { m_peer = peer } });
        Set(man, "m_clientChangeQueue", new HashSet<ZDOID>());
        lab.Replace(typeof(ZDOMan), "s_instance", man);
        ZNet net = Fake<ZNet>();
        Set(net, "m_players", new List<ZNet.PlayerInfo>());
        lab.Replace(typeof(ZNet), "m_instance", net);
        box = Known(man, new ZDOID(Other, 9), Me, ownerRevision: 6, dataRevision: 100);
        ZDOExtraData.Set(box.m_uid, "itemsVersion".GetStableHashCode(), 5L);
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
        lab.Replace(typeof(Player), "m_localPlayer", player);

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
        window.m_playerGrid = bagGrid;
        window.m_moveItemEffects = new EffectList();
        window.m_splitDialog = Fake<SplitDialog>();
        window.m_splitDialog.m_splitSlider = Fake<Slider>();
        Set(window, "m_containerGrid", holdGrid);
        Set(window, "m_uiGroups", Array.Empty<UIGroupHandler>());
        Set(window, "m_currentContainer", container);
        lab.Replace(typeof(InventoryGui), "m_instance", window);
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

    private void Drag(int amount)
    {
        Set(window, "m_dragGo", Fake<GameObject>());
        Set(window, "m_dragItem", hold.GetItemAt(0, 0));
        Set(window, "m_dragInventory", hold);
        Set(window, "m_dragAmount", amount);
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

    private void Receive(long owner, int ownerRevision, uint dataRevision, long number, int wood) =>
        ZdoLab.Receive(
            man,
            connection,
            box,
            owner,
            ownerRevision,
            dataRevision,
            Vector3.zero,
            Hold(number, Contents(wood))
        );

    private static object? Get(object target, string name) =>
        AccessTools.Field(target.GetType(), name).GetValue(target);

    private static bool IsServer(ref bool __result)
    {
        __result = isServer;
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
}
