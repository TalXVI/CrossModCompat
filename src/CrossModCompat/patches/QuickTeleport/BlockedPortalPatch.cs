using System;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    // When there's no floor in front of the portal, because it faces a slope for example, the game waits until its
    // timer passes 15 seconds and puts you on top of the ground. QuickTeleport sets that timer to 8.001 every frame,
    // so 15 never comes and you stare at the loading screen until you kill the game.
    internal static class BlockedPortalPatch
    {
        internal static readonly PatchGroup<Func<object, float>> Group = new PatchGroup<Func<object, float>>(
            "QuickTeleport.BlockedPortals"
        );

        private const float DistantTrip = 8f;
        private const float GivesUp = 15f;

        internal static void Prepare(Assembly? teleport)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(teleport, "QuickTeleport") || Group.OnServer())
                return;

            Guard.Build(teleport, ExpectedBuilds.QuickTeleport);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);
            Type policy = Guard.Type(teleport, "QuickTeleport.Teleport.TeleportPolicy");
            Group.State = ModAccess.Call<Func<object, float>>(Guard.Getter(policy, "Elapsed", typeof(float)));
            Group.Postfix(
                Guard.Method(policy, "Advance", typeof(float), typeof(float), typeof(bool)),
                PassRealTime,
                Priority.Last
            );
        }

        internal static void Verify() =>
            Group.Confirm("portals that face a slope let you out on top of it after 15 seconds.");

        private static void PassRealTime(object __instance, ref float __result)
        {
            // Dungeon doors stay at 2.001, the game has its own way out of those
            if (__result <= DistantTrip || !Group.Active(out Func<object, float>? elapsed))
                return;

            float time = elapsed(__instance);
            if (time > GivesUp)
                __result = time;
        }
    }
}
