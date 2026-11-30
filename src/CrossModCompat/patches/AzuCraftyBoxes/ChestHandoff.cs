using System.Reflection;

namespace CrossModCompat
{
    // Owner side of the craft handoff.
    // Installed on every peer via ChestRegistry so even servers / peers
    // without crafting hooks still answer handoff requests.
    internal static class ChestHandoff
    {
        internal const string RequestRpc = "CrossModCompat.ChestHandoffRequest.v2";
        internal const string ReplyRpc = "CrossModCompat.ChestHandoffReply.v2";

        internal enum Status : byte
        {
            Granted,
            Denied,
            NotOwner,
        }

        private static bool ready;

        internal static void Prepare(Assembly? crafty)
        {
            Wards.Resolve();
            CraftyAccess.ResolveSettings(crafty);
            ready = true;
        }

        internal static void Clear() => ready = false;

        internal static void Register(Container chest, ZNetView nview)
        {
            if (!ready)
                return;

            nview.Register<ZPackage>(RequestRpc, (sender, packet) => ReceiveRequest(chest, sender, packet));
            nview.Register<ZPackage>(ReplyRpc, (sender, packet) => ChestCraftPatch.ReceiveReply(chest, sender, packet));
        }

        private static string Denial(Container chest, ZNetView nview, long sender, long playerId)
        {
            if (ChestCraftPatch.Holds(chest))
                return "owner-crafting";

            var player = Player.GetPlayer(playerId);
            if (player == null)
                return "requester-not-loaded";

            if (player.GetOwner() != sender)
                return "identity-mismatch";

            if (!ContainerAccess.CheckAccess(chest, playerId))
                return "no-access";

            if (chest.IsInUse())
                return "in-use";

            if (chest.m_wagon != null && chest.m_wagon.InUse())
                return "wagon-in-use";

            if (
                (nview.GetZDO().GetPosition() - player.transform.position).sqrMagnitude
                > CraftyAccess.Range * CraftyAccess.Range
            )
                return "out-of-range";

            if (!Wards.Permits(nview.GetZDO().GetPosition(), playerId))
                return "ward";

            return "";
        }

        // What the requester tells the player for a Denial reason; anything else (other versions, internal
        // reasons) gets the generic message
        internal static string Message(string reason) =>
            reason switch
            {
                "in-use" => "Another player has this chest open.",
                "wagon-in-use" => "Another player is using this cart.",
                "owner-crafting" => "Another player is crafting from this chest.",
                "no-access" => "This chest is private.",
                "ward" => "A ward blocks access to this chest.",
                "out-of-range" => "The chest owner sees you out of range.",
                _ => "Chest ingredients are unavailable. Try crafting again.",
            };

        internal static void ReceiveRequest(Container chest, long sender, ZPackage packet)
        {
            long nonce = packet.ReadLong();
            long playerId = packet.ReadLong();
            uint requesterRevision = packet.ReadUInt();
            ZNetView? nview = ChestRegistry.View(chest);
            if (nview == null || !nview.IsValid())
                return;

            ZDO zdo = nview.GetZDO();
            Status status = Status.NotOwner;
            string reason = "not-owner";
            string hash = "";
            uint ownerRevision = zdo.DataRevision;

            if (nview.IsOwner())
            {
                reason = Denial(chest, nview, sender, playerId);
                if (reason.Length == 0)
                {
                    ChestRegistry.Refresh(chest);

                    if (ChestRegistry.LoadedRevision(chest) != zdo.DataRevision)
                        reason = "owner-data-not-loaded";
                }

                status = reason.Length == 0 ? Status.Granted : Status.Denied;
            }

            if (status == Status.Granted)
                hash = Grant(chest, sender, requesterRevision, zdo);

            CompatEvents.Emit(
                "craft-handoff-owner",
                chest,
                "nonce="
                    + nonce
                    + ";requester="
                    + sender
                    + ";player="
                    + playerId
                    + ";status="
                    + status
                    + ";reason="
                    + reason
                    + ";requester_revision="
                    + requesterRevision
                    + ";owner_revision="
                    + ownerRevision
                    + ";revision="
                    + zdo.DataRevision,
                status == Status.Granted && requesterRevision > ownerRevision
                    ? CompatEvents.Problem
                    : CompatEvents.Info,
                status == Status.Granted && requesterRevision > ownerRevision
                    ? "revision-ahead: the requester held a newer revision than the owner, "
                        + "which only a save without ownership produces. "
                        + "The owner's copy replaces it; look for NON_OWNER_WRITE on the requester."
                    : ""
            );
            var reply = new ZPackage();
            reply.Write(nonce);
            reply.Write((byte)status);
            reply.Write(reason);
            reply.Write(zdo.DataRevision);
            reply.Write(hash);
            reply.Write(zdo.GetOwner());
            nview.InvokeRPC(sender, ReplyRpc, reply);
        }

        private static string Grant(Container chest, long sender, uint requesterRevision, ZDO zdo)
        {
            // Valheim only accepts a strictly higher revision and ignores equal ones
            // (this game's netcode is fucking garbage).
            // If the requester somehow had a stale non-owner save at the same or higher rev,
            // bump past it so our copy actually wins.
            if (requesterRevision >= zdo.DataRevision)
            {
                zdo.DataRevision = requesterRevision;
                ContainerAccess.IncreaseRevision(zdo);
                ChestRegistry.SetLoadedRevision(chest, zdo.DataRevision);
            }

            string hash = ChestRegistry.PayloadHash(zdo);
            zdo.SetOwner(sender);
            ZDOMan.instance.ForceSendZDO(sender, zdo.m_uid);
            return hash;
        }
    }
}
