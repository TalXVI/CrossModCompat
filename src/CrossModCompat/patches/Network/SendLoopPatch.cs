using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

namespace CrossModCompat
{
    // Network's adaptive scheduler and Zen.ModLib's "SendToPeers Sync" both take over ZDOMan.SendZDOToPeers2, and
    // both are on by default. Neither one checks if the other already ran. Network resets the timer that Zen waits for,
    // so that goes well until a frame takes longer than 50 ms, and then the server goes looking for updates twice
    // right when it's already lagging. Network's scheduler is pretty much the whole point of that mod, so Zen's sits out while
    // Network's is on.
    internal static class SendLoopPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "Network.SendLoop",
            "both send loops retained"
        );

        internal sealed class Members
        {
            internal required MethodInfo NetworkSend { get; init; }
            internal required MethodInfo ZenSend { get; init; }
            internal required Func<bool> NetworkSending { get; init; }
        }

        internal static void Prepare(Assembly? network, Assembly? zen)
        {
            if (Group.Installed || Group.Absent(network, "Network") || Group.Absent(zen, "Zen.ModLib"))
                return;

            // Zen only sends on a dedicated server
            if (!Guard.KnownServerBuild())
            {
                Group.Inactive("client build");
                return;
            }

            Guard.Build(network, ExpectedBuilds.Network);
            Guard.Build(zen, ExpectedBuilds.ZenModLib);

            Type plugin = Guard.Type(network, "Network.Network");
            Type entry = typeof(ConfigEntry<>).MakeGenericType(Guard.Type(network, "Network.Network+Toggle"));

            AccessTools.FieldRef<object> schedulerEntry = AccessTools.StaticFieldRefAccess<object>(
                Guard.Field(plugin, "adaptiveZdoScheduler", entry, isStatic: true)
            );

            Func<object, bool> improvementEnabled = ModAccess.Call<Func<object, bool>>(
                Guard.Method(plugin, "ImprovementEnabled", typeof(bool), entry)
            );

            Group.State = new Members
            {
                NetworkSend = Guard.Method(
                    Guard.Type(network, "Network.Sending.PeerSendRate+ServeEveryPeerOnAnInterval"),
                    "Prefix",
                    typeof(bool),
                    typeof(ZDOMan),
                    typeof(float)
                ),
                ZenSend = Guard.Method(
                    Guard.Type(zen, "Zen.FixVanilla.Optimizations.OptimizeNetworkZDOManSendToPeers2"),
                    "ZDOMan_SendZDOToPeers2",
                    typeof(void),
                    typeof(ZDOMan),
                    typeof(float),
                    typeof(bool).MakeByRefType()
                ),

                // Same check Network's prefix makes, read live so a config change takes effect right away
                NetworkSending = () => improvementEnabled(schedulerEntry()),
            };

            Group.Prefix(Group.State.ZenSend, SkipZen);
        }

        internal static void Verify() =>
            Group.Confirm(
                "Zen.ModLib's send loop sits out while Network's scheduler is on.",
                () =>
                {
                    Members m = Group.State;
                    MethodInfo target = Guard.Method(typeof(ZDOMan), "SendZDOToPeers2", typeof(void), typeof(float));
                    Guard.Sole(target, m.NetworkSend, Mods.Network, HarmonyPatchType.Prefix);
                    Guard.Sole(target, m.ZenSend, Mods.ZenModLib, HarmonyPatchType.Prefix);
                    Group.Rebuild(target, "Zen.ModLib");
                }
            );

        // Network's prefix already skips the original whenever it's on, so skipping Zen's body leaves one sender
        private static bool SkipZen() => !Group.Active(out Members? m) || !m.NetworkSending();
    }
}
