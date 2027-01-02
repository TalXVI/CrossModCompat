using System;
using System.Reflection;

namespace CrossModCompat
{
    // QuickTeleport holds the timer at 2.001 once the screen is black, but SteadyFrame can wait until 2.5 for a floor
    // before it lets vanilla send you back out of a blocked dungeon door. So you're stuck on the loading screen.
    internal static class DungeonDoorPatch
    {
        internal static readonly PatchGroup<Func<object, float>> Group = new PatchGroup<Func<object, float>>(
            "QuickTeleport.DungeonDoors",
            applied: "a blocked dungeon door sends you back even with a long fade."
        );

        internal static void Prepare(Assembly? teleport, Assembly? steady)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(teleport, "QuickTeleport") || Group.Absent(steady, "SteadyFrame") || Group.OnServer())
                return;

            Guard.Build(teleport, ExpectedBuilds.QuickTeleport);
            Guard.Build(steady, ExpectedBuilds.SteadyFrame);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);
            Type policy = Guard.Type(teleport, "QuickTeleport.Teleport.TeleportPolicy");
            Group.State = ModAccess.Call<Func<object, float>>(Guard.Getter(policy, "Elapsed", typeof(float)));
            Group.Postfix(
                Guard.Method(policy, "Advance", typeof(float), typeof(float), typeof(bool), typeof(bool)),
                PassRealTime
            );
        }

        private static void PassRealTime(object __instance, ref float __result)
        {
            if (__result == 2.001f && Group.Active(out Func<object, float>? elapsed))
                __result = Math.Max(__result, elapsed(__instance));
        }
    }
}
