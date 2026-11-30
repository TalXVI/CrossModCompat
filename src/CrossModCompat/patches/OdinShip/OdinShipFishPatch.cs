using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    internal static class OdinShipFishPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "OdinShip.FishPress",
            clearState: Clear
        );

        internal const string QueryRpc = "CrossModCompat.OdinShip.FishCapability.v2";
        internal const string CapabilityRpc = "CrossModCompat.OdinShip.FishCapabilityResult.v2";
        internal const string FeedRpc = "CrossModCompat.OdinShip.PaidFish.v2";
        internal const string ReplyRpc = "CrossModCompat.OdinShip.FishResult.v2";
        private const float FeedRange = 8f;
        private static long nonce;

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<object, ZNetView> View { get; init; }
            internal required AccessTools.FieldRef<object, List<ItemDrop>> Allowed { get; init; }
            internal required AccessTools.FieldRef<object, int> Required { get; init; }
            internal required AccessTools.FieldRef<object, bool> Initialized { get; init; }
            internal required AccessTools.FieldRef<object, GameObject> Effect { get; init; }
            internal required Func<object, bool> Processing { get; init; }
            internal required Func<object, int> QueueSize { get; init; }
            internal required Action<object, string> Queue { get; init; }
            internal required Action<object, GameObject> Trigger { get; init; }
            internal required Func<Inventory, ItemDrop.ItemData, int, int, int, bool, bool> SlotAdd { get; init; }
            internal required Func<Inventory, bool, Vector2i> FindEmpty { get; init; }
            internal required AccessTools.FieldRef<Player, bool> IsLoading { get; init; }
        }

        private static readonly ConditionalWeakTable<object, State> states = new ConditionalWeakTable<object, State>();
        internal static readonly Dictionary<long, Payment> payments = [];
        private static readonly Stopwatch clock = Stopwatch.StartNew();

        private static long target;

        private static void Clear() => payments.Clear();

        private sealed class State
        {
            internal bool Registered;
            internal readonly Dictionary<(long Sender, long Nonce), bool> Receipts = [];
            internal readonly Queue<(long, long)> Order = new Queue<(long, long)>();
        }

        internal enum Stage
        {
            Checking,
            Debiting,
            AwaitingResult,
            RefundDue,
            Restoring,
        }

        internal sealed class Payment
        {
            internal readonly long Id;
            internal readonly long Receiver;
            internal readonly long Session;
            internal readonly long Payer;
            internal readonly ZDOID PressId;
            internal readonly Player Actor;
            internal readonly Inventory Inventory;
            internal readonly ItemDrop.ItemData Held;
            internal ItemDrop.ItemData Paid;
            internal Stage Stage;
            internal double Expires;
            internal bool Warned;
            internal bool RefundErrorReported;

            internal Payment(long id, long receiver, ZNetView nview, Player actor, ItemDrop.ItemData held)
            {
                Id = id;
                Receiver = receiver;
                Session = ZDOMan.GetSessionID();
                PressId = nview.GetZDO().m_uid;
                Actor = actor;
                Payer = actor.GetPlayerID();
                Inventory = actor.GetInventory();
                Held = held;
                Paid = held.Clone();
                Paid.m_stack = 1;
                Expires = clock.Elapsed.TotalSeconds + 5;
            }
        }

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed || Group.Absent(assembly, "OdinShip"))
                return;

            OdinShipCorePatch.CheckBuild(assembly);
            Wards.Resolve();
            Type press = Guard.Type(assembly, "OdinShip.FishPress");

            FieldInfo Field(string name, Type type) => Guard.Field(press, name, type);

            Group.State = new Members
            {
                View = AccessTools.FieldRefAccess<object, ZNetView>(Field("m_nview", typeof(ZNetView))),
                Allowed = AccessTools.FieldRefAccess<object, List<ItemDrop>>(
                    Field("m_allowedFish", typeof(List<ItemDrop>))
                ),
                Required = AccessTools.FieldRefAccess<object, int>(Field("m_fishRequired", typeof(int))),
                Initialized = AccessTools.FieldRefAccess<object, bool>(Field("m_isInitialized", typeof(bool))),
                Effect = AccessTools.FieldRefAccess<object, GameObject>(Field("m_fishAddedEffect", typeof(GameObject))),
                Processing = ModAccess.Call<Func<object, bool>>(Guard.Method(press, "IsProcessing", typeof(bool))),
                QueueSize = ModAccess.Call<Func<object, int>>(Guard.Method(press, "GetQueueSize", typeof(int))),
                Queue = ModAccess.Call<Action<object, string>>(
                    Guard.Method(press, "QueueItem", typeof(void), typeof(string))
                ),
                Trigger = ModAccess.Call<Action<object, GameObject>>(
                    Guard.Method(press, "TriggerEffect", typeof(void), typeof(GameObject))
                ),
                SlotAdd = AccessTools.MethodDelegate<Func<Inventory, ItemDrop.ItemData, int, int, int, bool, bool>>(
                    Guard.Method(
                        typeof(Inventory),
                        "AddItem",
                        typeof(bool),
                        typeof(ItemDrop.ItemData),
                        typeof(int),
                        typeof(int),
                        typeof(int),
                        typeof(bool)
                    )
                ),
                FindEmpty = AccessTools.MethodDelegate<Func<Inventory, bool, Vector2i>>(
                    Guard.Method(typeof(Inventory), "FindEmptySlot", typeof(Vector2i), typeof(bool))
                ),
                IsLoading = AccessTools.FieldRefAccess<Player, bool>(
                    Guard.Field(typeof(Player), "m_isLoading", typeof(bool), isStatic: false)
                ),
            };

            Group.Postfix(Guard.Method(press, "OneTimeInitialization", typeof(void)), Register);
            Group.Prefix(
                Guard.Method(
                    press,
                    "OnAddFish",
                    typeof(bool),
                    typeof(Switch),
                    typeof(Humanoid),
                    typeof(ItemDrop.ItemData)
                ),
                Feed
            );

            MethodInfo route = Guard.Method(
                typeof(ZNetView),
                "HandleRoutedRPC",
                typeof(void),
                typeof(ZRoutedRpc.RoutedRPCData)
            );

            Group.Prefix(route, BeginRoute);
            Group.Finalizer(route, EndRoute);
        }

        internal static void Verify()
        {
            Group.Confirm("FishPress checks owner support before taking fish.");
        }

        private static void BeginRoute(ZRoutedRpc.RoutedRPCData __0, out long __state)
        {
            __state = target;
            target = __0.m_targetPeerID;
        }

        private static Exception? EndRoute(Exception? __exception, long __state)
        {
            target = __state;
            return __exception;
        }

        // Thin wrapper over FishPress (held as object since OdinShip isn't a compile-time ref)
        private readonly struct FishPress
        {
            private readonly Members members;
            private readonly object instance;

            internal FishPress(Members members, object instance)
            {
                this.members = members;
                this.instance = instance;
            }

            internal State State => states.GetOrCreateValue(instance);
            internal ZNetView View => members.View(instance);
            internal List<ItemDrop> Allowed => members.Allowed(instance);
            internal bool Initialized => members.Initialized(instance);
            internal int Required => members.Required(instance);
            internal bool Processing => members.Processing(instance);
            internal int QueueSize => members.QueueSize(instance);

            internal bool Loading(Player player) => members.IsLoading(player);

            internal void Queue(string fish) => members.Queue(instance, fish);

            internal void TriggerEffect() => members.Trigger(instance, members.Effect(instance));
        }

        private static bool Targeted(ZNetView nview) =>
            nview != null && nview.IsValid() && target != 0 && target == ZDOMan.GetSessionID();

        private static void Notify(string message)
        {
            Player player = Player.m_localPlayer;
            if (player != null)
                player.Message(MessageHud.MessageType.TopLeft, message);
        }

        internal static void Register(object __instance)
        {
            if (!Group.Active(out Members? m))
                return;

            var press = new FishPress(m, __instance);
            ZNetView nview = press.View;
            if (nview == null || !nview.IsValid())
                return;

            State state = states.GetOrCreateValue(__instance);
            if (state.Registered)
                return;

            nview.Register<long>(QueryRpc, (sender, id) => Query(press, sender, id));
            nview.Register<long, bool>(
                CapabilityRpc,
                (sender, id, supported) => Capability(press, sender, id, supported)
            );
            nview.Register<ZPackage>(FeedRpc, (sender, packet) => Receive(press, sender, packet));
            nview.Register<long, bool>(ReplyRpc, (sender, id, accepted) => Reply(press, sender, id, accepted));
            state.Registered = true;
        }

        private static bool Eligible(FishPress press, Player player, ItemDrop.ItemData? item)
        {
            ZNetView nview = press.View;
            if (nview == null || !nview.IsValid() || !press.Initialized || player.IsDead())
                return false;

            return !press.Loading(player) && player.GetPlayerID() != 0 && ValidItem(press, nview, player, item);
        }

        private static bool ValidItem(FishPress press, ZNetView nview, Player player, ItemDrop.ItemData? item)
        {
            if (item == null || item.m_dropPrefab == null)
                return false;

            if (item.m_stack <= 0 || item.m_quality <= 0 || item.m_variant < 0 || item.m_worldLevel < 0)
                return false;

            if (float.IsNaN(item.m_durability) || float.IsInfinity(item.m_durability))
                return false;

            return player.GetInventory().ContainsItem(item) && Accepts(press, nview, player, item.m_dropPrefab.name);
        }

        // Requester checks this before sending, owner again before queueing
        private static bool Accepts(FishPress press, ZNetView nview, Player player, string fish) =>
            press.Allowed.Exists(f => f.gameObject.name == fish)
            && !press.Processing
            && press.QueueSize < press.Required
            && (player.transform.position - nview.GetZDO().GetPosition()).sqrMagnitude <= FeedRange * FeedRange;

        private static bool Feed(object __instance, Humanoid user, ItemDrop.ItemData item, ref bool __result)
        {
            if (!Group.Active(out Members? m))
                return true;

            __result = false;
            Tick();

            if (user is not Player player || user != Player.m_localPlayer)
                return false;

            var press = new FishPress(m, __instance);
            ZNetView nview = press.View;
            if (nview == null || !nview.IsValid() || !press.Initialized)
            {
                Notify("The fish press is not ready. Your fish has been kept.");
                return false;
            }

            item ??= press
                .Allowed.Select(f => player.GetInventory().GetItem(f.m_itemData.m_shared.m_name))
                .FirstOrDefault(i => i != null);

            if (!Eligible(press, player, item))
            {
                Notify("The fish press cannot take that fish now. Your fish has been kept.");
                return false;
            }

            long receiver = nview.GetZDO().GetOwner();
            if (receiver == 0)
            {
                Notify("The fish press is unavailable. Your fish has been kept.");
                return false;
            }

            if (payments.Count >= 64)
            {
                Notify("Too many fish deliveries or refunds are pending. Your fish has been kept.");
                return false;
            }

            if (payments.Values.Any(p => p.PressId == nview.GetZDO().m_uid && p.Stage == Stage.Checking))
            {
                Notify("Waiting for the fish press. Your fish has been kept.");
                return false;
            }

            Register(__instance);
            var payment = new Payment(++nonce, receiver, nview, player, item);
            payments.Add(payment.Id, payment);

            try
            {
                nview.InvokeRPC(receiver, QueryRpc, payment.Id);
            }
            catch (Exception error)
            {
                SendFailed(payment, error);
            }

            __result = true;
            return false;
        }

        private static void Query(FishPress press, long sender, long id)
        {
            ZNetView nview = press.View;
            if (!Targeted(nview) || sender == 0 || id <= 0)
                return;

            bool supported = Group.Enabled && nview.IsOwner() && press.Initialized && press.State.Registered;
            nview.InvokeRPC(sender, CapabilityRpc, id, supported);
        }

        private static Payment? Match(FishPress press, long sender, long id, Stage stage)
        {
            ZNetView nview = press.View;
            if (!Targeted(nview) || !payments.TryGetValue(id, out Payment? payment))
                return null;

            bool mismatch =
                payment.Stage != stage
                || payment.Receiver != sender
                || payment.Session != ZDOMan.GetSessionID()
                || payment.PressId != nview.GetZDO().m_uid;

            if (mismatch)
                return null;

            return payment;
        }

        private static void Capability(FishPress press, long sender, long id, bool supported)
        {
            if (Match(press, sender, id, Stage.Checking) is not { } payment)
                return;

            bool stale =
                clock.Elapsed.TotalSeconds >= payment.Expires
                || press.View.GetZDO().GetOwner() != sender
                || Player.m_localPlayer != payment.Actor
                || payment.Actor.GetInventory() != payment.Inventory
                || payment.Actor.GetPlayerID() != payment.Payer;

            if (!Group.Enabled || !supported || stale || !Eligible(press, payment.Actor, payment.Held))
            {
                payments.Remove(id);
                Notify("The fish press is unavailable. Your fish has been kept.");
                return;
            }

            payment.Paid = payment.Held.Clone();
            payment.Paid.m_stack = 1;
            var packet = new ZPackage();
            packet.Write(id);
            packet.Write(payment.Payer);
            packet.Write(payment.Paid.m_dropPrefab.name);

            if (packet.Size() > 256)
            {
                payments.Remove(id);
                Notify("The fish press cannot take that fish. Your fish has been kept.");
                return;
            }

            payment.Stage = Stage.Debiting;
            int before = payment.Held.m_stack;
            try
            {
                if (!payment.Inventory.RemoveItem(payment.Held, 1))
                {
                    payments.Remove(id);
                    return;
                }
            }
            catch (Exception error)
            {
                bool removed = !payment.Inventory.ContainsItem(payment.Held) || payment.Held.m_stack == before - 1;
                if (removed)
                {
                    payment.Stage = Stage.RefundDue;
                    Restore(payment);
                }
                else
                {
                    payments.Remove(id);
                }

                CompatibilityInstaller.Warning("OdinShip.FishPress: inventory debit failed before dispatch. " + error);
                return;
            }

            payment.Stage = Stage.AwaitingResult;
            payment.Expires = clock.Elapsed.TotalSeconds + 5;

            try
            {
                press.View.InvokeRPC(sender, FeedRpc, packet);
            }
            catch (Exception error)
            {
                SendFailed(payment, error);
            }
        }

        private static void SendFailed(Payment payment, Exception error)
        {
            // Local/sync RPC might have already handled and removed it
            if (!payments.ContainsKey(payment.Id))
                return;

            CompatibilityInstaller.Warning(
                "OdinShip.FishPress: " + $"request {payment.Id} to peer {payment.Receiver} failed. {error}"
            );

            if (payment.Stage == Stage.Checking)
            {
                payments.Remove(payment.Id);
                Notify("The fish press could not be reached. Your fish has been kept.");
            }
            else if (payment.Stage == Stage.AwaitingResult)
            {
                Uncertain(payment);
            }
        }

        private static void Reply(FishPress press, long sender, long id, bool accepted)
        {
            if (Match(press, sender, id, Stage.AwaitingResult) is not { } payment)
                return;

            if (accepted)
            {
                payments.Remove(id);
                return;
            }

            payment.Stage = Stage.RefundDue;
            payment.Warned = false;
            Restore(payment);
        }

        private static void Receive(FishPress press, long sender, ZPackage packet)
        {
            ZNetView nview = press.View;
            if (!Group.Enabled || !Targeted(nview) || sender == 0)
                return;

            long id;
            long playerId;
            string fish;
            try
            {
                if (packet.Size() > 256)
                    return;

                id = packet.ReadLong();
                playerId = packet.ReadLong();
                fish = packet.ReadString();

                if (id <= 0 || packet.GetPos() != packet.Size())
                    return;
            }
            catch (Exception error) when (error is IOException or ArgumentException)
            {
                CompatibilityInstaller.Warning("OdinShip.FishPress: rejected malformed paid feed: " + error.Message);
                return;
            }

            State state = press.State;
            if (state.Receipts.TryGetValue((sender, id), out bool earlier))
            {
                nview.InvokeRPC(sender, ReplyRpc, id, earlier);
                return;
            }

            var player = Player.GetPlayer(playerId);

            bool accepted =
                player != null
                && playerId != 0
                && player.GetOwner() == sender
                && !player.IsDead()
                && Feedable(press, nview, player, fish, playerId);

            // If Queue throws we don't know if it took the fish, so don't send a false ack and dupe it
            if (accepted)
                press.Queue(fish);

            state.Receipts.Add((sender, id), accepted);
            state.Order.Enqueue((sender, id));

            if (state.Order.Count > 1024)
                state.Receipts.Remove(state.Order.Dequeue());

            if (accepted)
            {
                try
                {
                    press.TriggerEffect();
                }
                catch (Exception error)
                {
                    CompatibilityInstaller.Warning(
                        "OdinShip.FishPress: feed accepted, but its visual effect failed: " + error
                    );
                }
            }

            nview.InvokeRPC(sender, ReplyRpc, id, accepted);
        }

        private static bool Feedable(FishPress press, ZNetView nview, Player player, string fish, long playerId) =>
            !press.Loading(player)
            && nview.IsOwner()
            && Accepts(press, nview, player, fish)
            && Wards.Permits(nview.GetZDO().GetPosition(), playerId);

        // Pending refunds check every inv item each frame,
        // so check cheap fields before touching .name (which allocates a string)
        private static bool SameMetadata(ItemDrop.ItemData item, ItemDrop.ItemData paid)
        {
            bool version =
                item.m_shared.m_name == paid.m_shared.m_name
                && item.m_quality == paid.m_quality
                && item.m_variant == paid.m_variant
                && item.m_worldLevel == paid.m_worldLevel;

            bool state =
                item.m_durability.Equals(paid.m_durability)
                && item.m_crafterID == paid.m_crafterID
                && item.m_crafterName == paid.m_crafterName;

            bool flags =
                item.m_equipped == paid.m_equipped
                && item.m_pickedUp == paid.m_pickedUp
                && item.m_cheated == paid.m_cheated;

            if (!version || !state || !flags || item.m_customData.Count != paid.m_customData.Count)
                return false;

            foreach (KeyValuePair<string, string> pair in item.m_customData)
            {
                if (!paid.m_customData.TryGetValue(pair.Key, out string value) || value != pair.Value)
                    return false;
            }

            return item.m_dropPrefab != null && item.m_dropPrefab.name == paid.m_dropPrefab.name;
        }

        private static void Restore(Payment payment)
        {
            try
            {
                RestoreInventory(payment);
            }
            catch (Exception error)
            {
                if (payment.Stage == Stage.Restoring)
                    payment.Stage = Stage.RefundDue;

                RefundFailed(payment, error);
            }
        }

        private static void RefundFailed(Payment payment, Exception error)
        {
            if (payment.RefundErrorReported)
                return;

            payment.RefundErrorReported = true;
            CompatibilityInstaller.Warning(
                "OdinShip.FishPress: inventory refund failed; "
                    + "the paid record is retained unless its working copy was consumed. "
                    + error
            );
        }

        private static void RestoreInventory(Payment payment)
        {
            Player player = Player.m_localPlayer;
            Members m = Group.State;
            if (player == null || player.IsDead() || m.IsLoading(player) || player.GetPlayerID() != payment.Payer)
                return;

            Inventory inventory = player.GetInventory();
            var slot = new Vector2i(-1, -1);
            foreach (ItemDrop.ItemData item in inventory.GetAllItems())
            {
                if (Holds(inventory, item, payment.Paid))
                {
                    slot = item.m_gridPos;
                    break;
                }
            }

            if (slot.x < 0)
                slot = m.FindEmpty(inventory, false);

            if (slot.x < 0)
            {
                if (!payment.Warned)
                {
                    payment.Warned = true;
                    Notify("Your rejected fish is waiting to be returned. Free an inventory slot.");
                }

                return;
            }

            payment.Stage = Stage.Restoring;
            ItemDrop.ItemData? work = null;
            try
            {
                work = payment.Paid.Clone();
                m.SlotAdd(inventory, work, 1, slot.x, slot.y, false);
            }
            catch (Exception error)
            {
                RefundFailed(payment, error);
            }

            if (work != null && work.m_stack == 0)
            {
                payments.Remove(payment.Id);
                Notify("The fish press rejected the fish; it has been returned to your inventory.");
            }
            else
            {
                payment.Stage = Stage.RefundDue;
            }
        }

        private static bool Holds(Inventory inventory, ItemDrop.ItemData item, ItemDrop.ItemData paid)
        {
            bool inBounds =
                item.m_gridPos.x >= 0
                && item.m_gridPos.y >= 0
                && item.m_gridPos.x < inventory.GetWidth()
                && item.m_gridPos.y < inventory.GetHeight();

            return inBounds && item.m_stack < item.m_shared.m_maxStackSize && SameMetadata(item, paid);
        }

        private static void Uncertain(Payment payment)
        {
            if (payment.Warned)
                return;

            payment.Warned = true;
            Notify("Fish delivery could not be confirmed. Check the press before adding more fish.");
            CompatibilityInstaller.Warning(
                $"OdinShip.FishPress: payment {payment.Id} to {payment.Receiver} "
                    + "remains unconfirmed; no automatic retry or refund."
            );
        }

        internal static void Tick()
        {
            if (payments.Count == 0)
                return;

            long session = ZDOMan.instance == null ? 0 : ZDOMan.GetSessionID();
            // Snapshot values before iterating.
            // Refunding triggers Inventory.Changed which can re-enter Tick and mutate payments.
            foreach (Payment payment in payments.Values.ToArray())
            {
                if (payments.ContainsKey(payment.Id))
                    Advance(payment, session);
            }
        }

        private static void Advance(Payment payment, long session)
        {
            if (payment.Session != session)
            {
                if (payment.Stage != Stage.Checking)
                {
                    CompatibilityInstaller.Warning(
                        $"OdinShip.FishPress: session ended with payment {payment.Id} in state {payment.Stage}; "
                            + "its in-memory record cannot recover across sessions."
                    );
                }

                payments.Remove(payment.Id);
                return;
            }

            if (payment.Stage == Stage.RefundDue)
            {
                Restore(payment);
            }
            else if (clock.Elapsed.TotalSeconds >= payment.Expires)
            {
                if (payment.Stage == Stage.Checking)
                {
                    payments.Remove(payment.Id);
                    Notify("The fish press did not answer. Your fish has been kept.");
                }
                else if (payment.Stage == Stage.AwaitingResult)
                {
                    Uncertain(payment);
                }
            }
        }
    }
}
