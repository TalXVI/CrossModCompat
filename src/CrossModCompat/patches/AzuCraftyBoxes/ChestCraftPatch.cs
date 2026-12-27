using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // CraftyBoxes saves chest inventories synchronously, so we need ownership handed over before crafting
    // (same deal as opening a chest, just without the UI). Requester side here, owner side is ChestHandoff.
    internal static class ChestCraftPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "ChestCraft",
            clearState: () => Stop("rolled-back"),
            requires: ChestRegistry.Group
        );

        private const float Timeout = 8f;
        private const float ReservationTime = 10f;
        private const int MaxAttempts = 3;

        internal sealed class Members
        {
            internal required CraftyAccess Crafty { get; init; }
            internal required AccessTools.FieldRef<int> QueryFrame { get; init; }
            internal required AccessTools.FieldRef<float> QueryTime { get; init; }
            internal required AccessTools.FieldRef<int> BankFrame { get; init; }
            internal required Action InvalidateCounts { get; init; }
            internal required AccessTools.FieldRef<InventoryGui, float> CraftTimer { get; init; }
        }

        private static long sequence;
        internal static Pending? pending;

        private static bool consuming;

        private static readonly Dictionary<Container, float> reserved = new Dictionary<Container, float>(
            ReferenceComparer<Container>.Instance
        );

        private sealed class CraftState
        {
            internal readonly Action? EndScope = CompatEvents.EnterScope("craft");
            internal readonly bool Consuming = consuming;
            internal Action<Exception?>? EndCraft;
            internal bool Ran;
        }

        internal sealed class Request
        {
            internal readonly Container Chest;
            internal long Target;
            internal long Nonce;
            internal int Attempts;
            internal uint Revision;
            internal string? Hash;
            internal bool Granted;

            internal Request(Container chest)
            {
                Chest = chest;
            }
        }

        internal sealed class Pending
        {
            internal readonly InventoryGui Gui;
            internal readonly Player Player;
            internal readonly CraftRequest Craft;
            internal readonly List<Request> Requests;
            internal readonly List<Container> Owned;
            internal readonly float Started;
            internal readonly float Timer;
            internal readonly string? Qualities;

            internal Pending(
                InventoryGui gui,
                Player player,
                CraftRequest craft,
                IEnumerable<Container> remote,
                IEnumerable<Container> owned
            )
            {
                Gui = gui;
                Player = player;
                Craft = craft;
                Requests = remote.Select(chest => new Request(chest)).ToList();
                Owned = owned.ToList();
                Started = Time.unscaledTime;
                Timer = Group.State.CraftTimer(gui);
                Qualities = QualityPatch.CraftQualities(player, craft);
            }
        }

        internal static void Install(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(assembly, "AzuCraftyBoxes") || Group.OnServer())
                return;

            Guard.Build(assembly, ExpectedBuilds.CraftyBoxes);
            CraftRequest.Resolve();
            var access = CraftyAccess.Resolve(assembly);

            Group.State = new Members
            {
                Crafty = access,
                QueryFrame = AccessTools.StaticFieldRefAccess<int>(
                    Guard.Field(access.QueryGet.DeclaringType, "FrameId", typeof(int), isStatic: true)
                ),
                QueryTime = AccessTools.StaticFieldRefAccess<float>(
                    Guard.Field(access.Boxes, "_lastQueryTime", typeof(float), isStatic: true)
                ),
                BankFrame = AccessTools.StaticFieldRefAccess<int>(
                    Guard.Field(
                        Guard.Type(assembly, "AzuCraftyBoxes.Util.Functions.UiItemBank"),
                        "_frameId",
                        typeof(int),
                        isStatic: true
                    )
                ),
                InvalidateCounts = AccessTools.MethodDelegate<Action>(
                    Guard.Method(access.Boxes, "InvalidateCounts", typeof(void))
                ),
                CraftTimer = AccessTools.FieldRefAccess<InventoryGui, float>(
                    Guard.Field(typeof(InventoryGui), "m_craftTimer", typeof(float), isStatic: false)
                ),
            };

            Group.Postfix(
                access.QueryGet,
                new HarmonyMethod(
                    AccessTools
                        .Method(typeof(ChestCraftPatch), nameof(OwnedSources))
                        .MakeGenericMethod(access.Container)
                )
            );

            var before = new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ChestCraftPatch), nameof(BeforeCraft)))
            {
                priority = Priority.First + 100,
            };

            before.before = [QualityPatch.Group.Owner, Mods.ImpactfulSkills, Mods.AaaCrafting];
            MethodInfo doCrafting = Guard.Method(typeof(InventoryGui), "DoCrafting", typeof(void), typeof(Player));
            Group.Prefix(doCrafting, before);
            Group.Finalizer(doCrafting, EndCraft);

            MethodInfo updatePanel = Guard.Method(
                typeof(InventoryGui),
                "UpdateCraftingPanel",
                typeof(void),
                typeof(bool)
            );

            Group.Prefix(updatePanel, BeginPanel, Priority.First);
            Group.Finalizer(updatePanel, EndPanel);
            Group.Postfix(Guard.Method(typeof(InventoryGui), "OnCraftPressed", typeof(void)), Pressed);

            MethodInfo updateRecipe = Guard.Method(
                typeof(InventoryGui),
                "UpdateRecipe",
                typeof(void),
                typeof(Player),
                typeof(float)
            );

            Group.Prefix(updateRecipe, Update, Priority.First + 100);
            Group.Postfix(updateRecipe, KeepTimer, Priority.First + 100);

            foreach (string name in new[] { "Hide", "OnCraftCancelPressed" })
            {
                Group.Prefix(Guard.Method(typeof(InventoryGui), name, typeof(void)), Cancel);
            }
        }

        internal static void Verify() =>
            Group.Confirm("chest crafting waits for an owner-approved handoff and inventory refresh.");

        internal static void InvalidateQuery()
        {
            if (!Group.Active(out Members? m))
                return;

            m.QueryFrame() = -1;
            m.QueryTime() = float.NegativeInfinity;
            m.BankFrame() = -1;
            m.InvalidateCounts();
        }

        private static void OwnedSources<T>(ref List<T> __result)
        {
            if (!consuming || !Group.Active(out Members? m))
                return;

            // Make a fresh list instead of mutating Crafty's cached preview list
            __result = __result
                .Where(adapter =>
                {
                    Container? chest = adapter is null ? null : new CraftyContainer(m.Crafty, adapter).Vanilla;
                    return ReferenceEquals(chest, null) || ChestRegistry.Owned(chest);
                })
                .ToList();
        }

        // Vanilla DoCrafting refreshes the recipe list right after crafting,
        // don't apply the owned-only filter to the UI preview
        private static void BeginPanel(out bool __state)
        {
            __state = consuming;
            consuming = false;
        }

        private static Exception? EndPanel(Exception? __exception, bool __state)
        {
            consuming = __state;
            return __exception;
        }

        private static List<CraftyContainer> Sources(Player player) =>
            Group.Active(out Members? m) ? m.Crafty.Containers(player).ToList() : [];

        private static bool CanPull(CraftyContainer adapter, Piece.Requirement requirement) =>
            adapter.Prefab is { } prefab && Group.State.Crafty.CanPull(prefab, requirement.m_resItem.name, "");

        // Figures out which chests Crafty will actually pull from, matching its order and rules
        private static List<Container> Needed(Player player, CraftRequest request)
        {
            float limit = CraftyAccess.Range * CraftyAccess.Range;
            foreach (Container chest in ChestRegistry.Containers)
            {
                if (
                    ChestRegistry.LiveZdo(chest) is { } zdo
                    && (zdo.GetPosition() - player.transform.position).sqrMagnitude <= limit
                )
                    ChestRegistry.Refresh(chest);
            }

            InvalidateQuery();
            List<Container>? qualitySources = QualityPatch.CraftContainers(player, request);
            if (qualitySources != null)
                return qualitySources;

            List<Piece.Requirement> requirements = request.Requirements();
            List<CraftyContainer> adapters = Sources(player);

            if (request.Recipe.m_requireOnlyOneIngredient)
                return SingleSource(player, requirements, adapters, request);

            return MultiSource(player, requirements, adapters, request);
        }

        // Matches Crafty's ProcessRequirements: player inv first, then chests in order
        private static List<Container> MultiSource(
            Player player,
            List<Piece.Requirement> requirements,
            List<CraftyContainer> adapters,
            CraftRequest request
        )
        {
            var result = new List<Container>();
            foreach (Piece.Requirement requirement in requirements)
                PullRequirement(player, requirement, adapters, result, request.Amount(requirement));

            return result;
        }

        private static void PullRequirement(
            Player player,
            Piece.Requirement requirement,
            List<CraftyContainer> adapters,
            List<Container> result,
            int amount
        )
        {
            string name = requirement.m_resItem.m_itemData.m_shared.m_name;
            int remaining = amount - player.GetInventory().CountItems(name);

            var seen = new HashSet<Container>(result, ReferenceComparer<Container>.Instance);
            foreach (CraftyContainer adapter in adapters)
            {
                if (remaining <= 0)
                    break;

                if (!CanPull(adapter, requirement))
                    continue;

                int count = CraftyAccess.Pullable(adapter.Count(name));
                if (count <= 0)
                    continue;

                Container? chest = adapter.Vanilla;
                if (chest != null && seen.Add(chest))
                {
                    result.Add(chest);
                }

                remaining -= count;
            }
        }

        // Vanilla checks if the player covers any one requirement at a single quality first, otherwise Crafty grabs
        // the first requirement a single container can cover on its own
        private static List<Container> SingleSource(
            Player player,
            List<Piece.Requirement> requirements,
            List<CraftyContainer> adapters,
            CraftRequest request
        )
        {
            foreach (Piece.Requirement requirement in requirements)
            {
                if (PlayerCovers(player, requirement, request.Amount(requirement)))
                    return [];
            }

            foreach (Piece.Requirement requirement in requirements)
            {
                List<Container>? source = SourceFor(requirement, adapters, request.Amount(requirement));
                if (source != null)
                    return source;
            }

            return [];
        }

        private static bool PlayerCovers(Player player, Piece.Requirement requirement, int amount)
        {
            ItemDrop.ItemData.SharedData shared = requirement.m_resItem.m_itemData.m_shared;
            for (int level = 0; level <= shared.m_maxQuality; level++)
            {
                if (player.GetInventory().CountItems(shared.m_name, level) >= amount)
                    return true;
            }

            return false;
        }

        private static List<Container>? SourceFor(
            Piece.Requirement requirement,
            List<CraftyContainer> adapters,
            int amount
        )
        {
            string name = requirement.m_resItem.m_itemData.m_shared.m_name;
            foreach (CraftyContainer adapter in adapters)
            {
                bool usable =
                    CanPull(adapter, requirement)
                    && CraftyAccess.Pullable(adapter.Count(name)) >= amount
                    && adapter.Contents?.GetItem(name) != null;

                if (usable)
                {
                    Container? chest = adapter.Vanilla;
                    return chest != null ? [chest] : [];
                }
            }

            return null;
        }

        private static string Ids(IEnumerable<Container> chests) =>
            string.Join(",", chests.Select(chest => ChestRegistry.IdOf(chest)?.ToString() ?? "?"));

        private static string Describe(CraftRequest request) =>
            "recipe="
            + (request.Recipe.m_item != null ? request.Recipe.m_item.name : request.Recipe.name)
            + ";quality="
            + request.Quality
            + ";multiplier="
            + request.Multiplier
            + ";single_ingredient="
            + request.Recipe.m_requireOnlyOneIngredient;

        private static bool Start(InventoryGui gui, Player player)
        {
            if (pending != null)
                return false;

            if (!Group.Active(out Members? m) || ZNet.instance == null || ZRoutedRpc.instance == null)
                return true;

            if (player != Player.m_localPlayer || CraftRequest.Free(player) || m.Crafty.ShouldPrevent())
                return true;

            if (CraftRequest.From(gui, player) is not { } craft)
                return true;

            List<Container> needed = Needed(player, craft);
            var remote = needed.Where(chest => !ChestRegistry.Owned(chest)).ToList();
            CompatEvents.Emit(
                "craft-plan",
                null,
                Describe(craft) + ";sources=" + Ids(needed) + ";handoff=" + Ids(remote)
            );

            if (remote.Count == 0)
                return true;

            pending = new Pending(
                gui,
                player,
                craft,
                remote,
                needed.Except(remote, ReferenceComparer<Container>.Instance)
            );

            foreach (Request request in pending.Requests)
                Send(request);

            return false;
        }

        // Ping current owner. If owner == 0, just wait for the game to assign one.
        private static void Send(Request request)
        {
            ZNetView? nview = ChestRegistry.View(request.Chest);
            if (nview == null || pending is not { } current)
                return;

            ZDO zdo = nview.GetZDO();
            long owner = zdo.GetOwner();
            if (owner == 0)
            {
                request.Target = 0;
                return;
            }

            request.Target = owner;
            request.Nonce = ++sequence;
            request.Attempts++;
            var packet = new ZPackage();
            packet.Write(request.Nonce);
            packet.Write(current.Player.GetPlayerID());
            packet.Write(zdo.DataRevision);
            CompatEvents.Emit(
                "craft-handoff-request",
                request.Chest,
                "nonce=" + request.Nonce + ";target=" + owner + ";attempt=" + request.Attempts
            );
            nview.InvokeRPC(owner, ChestHandoff.RequestRpc, packet);
        }

        private static void Pressed(InventoryGui __instance)
        {
            if (Group.State.CraftTimer(__instance) >= 0 && Player.m_localPlayer != null)
                Start(__instance, Player.m_localPlayer);
        }

        internal static bool Update(InventoryGui __instance)
        {
            if (pending == null || pending.Gui != __instance)
                return true;

            return Ready();
        }

        internal static void KeepTimer(InventoryGui __instance)
        {
            // UpdateRecipe resets m_craftTimer after DoCrafting returns
            // Keep it alive while waiting or AAA's queue chokes
            if (pending?.Gui == __instance)
                Group.State.CraftTimer(__instance) = Math.Max(0, pending.Timer);
        }

        private static bool BeforeCraft(InventoryGui __instance, Player __0, out CraftState __state)
        {
            __state = new CraftState();

            if (pending != null && !Ready())
                return false;

            bool ready = Start(__instance, __0);
            consuming = ready;
            __state.Ran = ready;

            if (
                ready
                && CompatEvents.HasObserver
                && !CraftRequest.Free(__0)
                && CraftRequest.From(__instance, __0) is { } request
            )
                __state.EndCraft = ObserveCraft(__0, request);

            return ready;
        }

        private static Action<Exception?>? ObserveCraft(Player player, CraftRequest request)
        {
            var inventories = new List<Inventory> { player.GetInventory() };
            var seen = new HashSet<Inventory>(inventories);
            bool unmeasured = false;
            foreach (CraftyContainer adapter in Sources(player))
            {
                if (adapter.Contents is { } inventory)
                {
                    if (seen.Add(inventory))
                        inventories.Add(inventory);
                }
                else
                {
                    unmeasured = true;
                }
            }

            return CompatEvents.BeginCraft(player, Describe(request), inventories, unmeasured);
        }

        private static Exception? EndCraft(Exception? __exception, CraftState __state)
        {
            try
            {
                __state.EndCraft?.Invoke(__exception);
            }
            finally
            {
                if (__state.Ran)
                    reserved.Clear();

                consuming = __state.Consuming;
                InvalidateQuery();
                __state.EndScope?.Invoke();
            }

            return __exception;
        }

        internal static bool Ready()
        {
            if (pending is not { } craft)
                return false;

            if (ContextChanged(craft))
            {
                CancelPending("craft-context-changed", CompatEvents.Info, null);
                return false;
            }

            if (Time.unscaledTime - craft.Started >= Timeout)
            {
                TimedOut(craft);
                return false;
            }

            // Don't break early on Waiting so later requests still get polled/resent
            bool waiting = false;
            foreach (Request request in craft.Requests)
            {
                Handoff state = CheckRequest(request);
                if (state == Handoff.Cancelled)
                    return false;

                waiting |= state == Handoff.Waiting;
            }

            return !waiting && SameQualities(craft) && Grant(craft);
        }

        private enum Handoff
        {
            Ready,
            Waiting,
            Cancelled,
        }

        private static bool ContextChanged(Pending craft) =>
            craft.Player != Player.m_localPlayer || !craft.Craft.Matches(craft.Gui, craft.Player);

        private static void TimedOut(Pending craft)
        {
            string waiting = string.Join(
                ",",
                craft
                    .Requests.Where(request => !request.Granted)
                    .Select(request =>
                        ChestRegistry.IdOf(request.Chest) + "@peer" + request.Target + "x" + request.Attempts
                    )
            );

            CancelPending(
                "handoff-timeout;no_reply_from="
                    + waiting
                    + ";hint=the owner may be lagging or Chests.Registry did not apply",
                CompatEvents.Problem,
                "Chest owner did not respond. Try crafting again."
            );
        }

        private static Handoff CheckRequest(Request request)
        {
            ZNetView? nview = ChestRegistry.View(request.Chest);
            if (nview == null || !nview.IsValid())
            {
                CancelPending("chest-unloaded", CompatEvents.Warning, "Chest unloaded. Try crafting again.");
                return Handoff.Cancelled;
            }

            ZDO zdo = nview.GetZDO();

            if (!request.Granted)
                return Ungranted(request, nview, zdo);

            return Granted(request, nview, zdo);
        }

        private static Handoff Ungranted(Request request, ZNetView nview, ZDO zdo)
        {
            if (request.Target != 0)
            {
                return Handoff.Waiting;
            }

            if (!nview.IsOwner())
            {
                if (request.Attempts >= MaxAttempts)
                {
                    CancelPending(
                        "owner-moved;attempts=" + request.Attempts,
                        CompatEvents.Warning,
                        "Chest owner changed. Try crafting again."
                    );
                    return Handoff.Cancelled;
                }

                Send(request);
                return Handoff.Waiting;
            }

            request.Granted = true;
            request.Revision = zdo.DataRevision;
            CompatEvents.Emit("craft-handoff-owned", request.Chest, "ownership arrived without a handoff");
            return Handoff.Ready;
        }

        private static Handoff Granted(Request request, ZNetView nview, ZDO zdo)
        {
            if (!nview.IsOwner())
            {
                long owner = zdo.GetOwner();
                if (owner != request.Target)
                {
                    CancelPending(
                        "ownership-lost-after-grant;owner=" + owner,
                        CompatEvents.Warning,
                        "Another player took the chest. Try crafting again."
                    );
                    return Handoff.Cancelled;
                }

                return Handoff.Waiting;
            }

            if (zdo.DataRevision < request.Revision)
            {
                return Handoff.Waiting;
            }

            ChestRegistry.Refresh(request.Chest);

            if (ChestRegistry.LoadedRevision(request.Chest) != zdo.DataRevision)
            {
                CancelPending(
                    "owner-inventory-not-current;loaded="
                        + ChestRegistry.LoadedRevision(request.Chest)
                        + ";data="
                        + zdo.DataRevision,
                    CompatEvents.Problem,
                    "Chest ingredients are unavailable. Try crafting again."
                );
                return Handoff.Cancelled;
            }

            if (
                request.Hash == null
                || zdo.DataRevision != request.Revision
                || ChestRegistry.PayloadHash(zdo) == request.Hash
            )
                return Handoff.Ready;

            CancelPending(
                "payload-diverged;revision="
                    + zdo.DataRevision
                    + ";owner_payload="
                    + CompatEvents.Short(request.Hash)
                    + ";local_payload="
                    + CompatEvents.Short(ChestRegistry.PayloadHash(zdo)),
                CompatEvents.Problem,
                "Chest contents differ from the owner's. Try crafting again."
            );
            return Handoff.Cancelled;
        }

        // Somebody else may have used up what the panel showed when the craft button was pressed
        private static bool SameQualities(Pending craft)
        {
            InvalidateQuery();
            string? qualities = QualityPatch.CraftQualities(craft.Player, craft.Craft);
            if (qualities == craft.Qualities)
                return true;

            CancelPending(
                "ingredients-changed;shown=" + craft.Qualities + ";now=" + qualities,
                CompatEvents.Warning,
                "Chest contents changed. Try crafting again."
            );
            return false;
        }

        private static bool Grant(Pending craft)
        {
            // Hold onto the chests until DoCrafting finishes this tick so nobody else can yoink them mid-craft
            pending = null;
            InvalidateQuery();

            foreach (Request request in craft.Requests)
                reserved[request.Chest] = Time.unscaledTime + ReservationTime;

            CompatEvents.Emit(
                "craft-handoff-ready",
                null,
                "chests="
                    + Ids(craft.Requests.Select(request => request.Chest))
                    + ";waited_ms="
                    + (int)((Time.unscaledTime - craft.Started) * 1000)
            );
            return true;
        }

        // True while we're waiting on or actively consuming from this chest (owner denies other peers)
        internal static bool Holds(Container chest) =>
            (
                pending != null
                && (
                    pending.Requests.Exists(request => ReferenceEquals(request.Chest, chest))
                    || pending.Owned.Contains(chest, ReferenceComparer<Container>.Instance)
                )
            ) || (reserved.TryGetValue(chest, out float until) && until > Time.unscaledTime);

        internal static void ReceiveReply(Container chest, long sender, ZPackage packet)
        {
            long nonce = packet.ReadLong();
            var status = (ChestHandoff.Status)packet.ReadByte();
            string reason = packet.ReadString();
            uint revision = packet.ReadUInt();
            string hash = packet.ReadString();
            long owner = packet.ReadLong();

            Request? request = pending?.Requests.Find(value =>
                ReferenceEquals(value.Chest, chest) && value.Nonce == nonce && value.Target == sender
            );

            CompatEvents.Emit(
                "craft-handoff-reply",
                chest,
                "nonce="
                    + nonce
                    + ";sender="
                    + sender
                    + ";status="
                    + status
                    + ";reason="
                    + reason
                    + ";revision="
                    + revision
                    + ";owner_payload="
                    + CompatEvents.Short(hash)
                    + ";owner_reported="
                    + owner
                    + ";matched="
                    + (request != null)
            );

            if (request == null)
                return;

            switch (status)
            {
                case ChestHandoff.Status.Granted:
                    request.Granted = true;
                    request.Revision = revision;
                    request.Hash = hash.Length == 0 ? null : hash;
                    break;
                case ChestHandoff.Status.NotOwner:
                    // Owner changed mid-flight, retry against whoever owns it now
                    request.Target = 0;
                    break;
                default:
                    CancelPending("owner-denied;reason=" + reason, CompatEvents.Warning, ChestHandoff.Message(reason));
                    break;
            }
        }

        internal static void Cancel() => CancelPending("player-cancelled", CompatEvents.Info, null);

        private static void CancelPending(string reason, int severity, string? message)
        {
            Pending? craft = pending;
            pending = null;
            reserved.Clear();

            if (craft == null)
                return;

            Group.State.CraftTimer(craft.Gui) = -1f;
            CompatEvents.Emit(
                "craft-handoff-cancelled",
                null,
                reason + ";chests=" + Ids(craft.Requests.Select(request => request.Chest)),
                severity
            );

            if (message != null)
            {
                CompatibilityInstaller.Warning("ChestCraft: cancelled before consumption: " + reason);
                craft.Player.Message(MessageHud.MessageType.Center, message);
            }
        }

        internal static void Reset() => Stop("world-shutdown");

        private static void Stop(string reason)
        {
            CancelPending(reason, CompatEvents.Info, null);
            consuming = false;
        }
    }
}
