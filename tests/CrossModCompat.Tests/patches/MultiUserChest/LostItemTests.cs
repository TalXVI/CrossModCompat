using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using MultiUserChest;
using NUnit.Framework;

// MUC's own requests and answers, on the side of whoever has the chest and of whoever asked
[TestFixture]
public sealed class LostItemTests
{
    private const string Fixture = "CrossModCompat.Tests.LostItem";

    private static readonly List<int> dropped = [];
    private static bool canEat;

    private readonly Harmony fixture = new Harmony(Fixture);
    private readonly Player previous = Player.m_localPlayer;
    private readonly bool existed = Player.m_localPlayerExists;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        var multiUser = Assembly.LoadFrom(
            Path.Combine(Program.Profile, "BepInEx/plugins/MSchmoecker-MultiUserChest/MultiUserChest.dll")
        );

        Hook(AccessTools.Method(typeof(InventoryHelper), "PrefabName"), nameof(PrefabName));
        Hook(AccessTools.Method(typeof(Player), "CanConsumeItem"), nameof(CanEat));
        Hook(AccessTools.Method(typeof(Player), "EatFood"), nameof(Skip));
        Hook(AccessTools.Method(typeof(ZLog), "LogWarning"), nameof(Skip));
        Hook(
            AccessTools.Method(typeof(InventoryHandler), "DropItem", [typeof(ItemDrop.ItemData), typeof(int)]),
            nameof(Drop)
        );
        LostItemPatch.Group.Reset();
        LostItemPatch.Prepare(multiUser);
        LostItemPatch.Verify();
        Assert.That(LostItemPatch.Group.Enabled, "the group did not install");
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        LostItemPatch.Group.Reset();
        fixture.UnpatchSelf();
        Player.m_localPlayer = previous;
        Player.m_localPlayerExists = existed;
    }

    [SetUp]
    public void SetUp()
    {
        dropped.Clear();
        Player.m_localPlayer = null;
        Player.m_localPlayerExists = false;
    }

    // Nobody plays on a dedicated server, and it can still have the chest
    [Test]
    public void ServerSavesWhatYouPutIn()
    {
        var chest = new Inventory("chest", null, 4, 2);
        int saved = 0;
        chest.m_onChanged = () => saved = chest.CountItems("Berries");
        var bag = new Inventory("bag", null, 4, 2);
        var request = new RequestChestAdd(new Vector2i(1, 0), 3, Berries(3), bag, chest);
        RequestChestAddResponse response = chest.RequestItemAdd(request);
        Assert.That(response.Success);
        Assert.That(saved, Is.EqualTo(3), "you're told that it's in there, and it isn't");
    }

    // Somebody swapped it for something else, or it's your second berry and you're full now
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    public void YouKeepWhatYouCannotEat(bool eats, bool full)
    {
        canEat = eats;
        Player player = Fake<Player>();
        Player.m_localPlayer = player;
        var bag = new Inventory("bag", null, 1, 1);
        AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(player, bag);

        if (full)
            bag.GetAllItems().Add(Berries(50));

        int had = bag.CountItems("Berries");
        var response = new RequestConsumeResponse { Success = true, Amount = 1 };
        AccessTools.Field(typeof(RequestConsumeResponse), "item").SetValue(response, Berries(1));
        InventoryHandler.RPC_RequestItemConsumeResponse(response);
        Assert.That(bag.CountItems("Berries") - had, Is.EqualTo(eats || full ? 0 : 1));
        Assert.That(dropped, Is.EqualTo(full ? new[] { 1 } : []), "it's gone");
    }

    private static ItemDrop.ItemData Berries(int count) =>
        new()
        {
            m_shared = new ItemDrop.ItemData.SharedData { m_name = "Berries", m_maxStackSize = 50 },
            m_stack = count,
            m_quality = 1,
        };

    private void Hook(MethodBase target, string prefix) =>
        fixture.Patch(target, prefix: new HarmonyMethod(typeof(LostItemTests), prefix));

    private static T Fake<T>()
        where T : UnityEngine.Object
    {
        var result = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AccessTools.Field(typeof(T), "m_CachedPtr").SetValue(result, new IntPtr(93001));
        return result;
    }

    private static bool PrefabName(ref string __result)
    {
        __result = "Berries";
        return false;
    }

    private static bool CanEat(ref bool __result)
    {
        __result = canEat;
        return false;
    }

    private static bool Drop(int amount)
    {
        dropped.Add(amount);
        return false;
    }

    private static bool Skip() => false;
}
