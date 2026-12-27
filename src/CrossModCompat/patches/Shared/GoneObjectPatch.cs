using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // Three mods that ask something about an object that's already gone.
    // All you get is an error in the log, so skip the question.
    internal static class GoneObjectPatch
    {
        internal static readonly PatchGroup Elevators = new PatchGroup("OdinArchitect.Elevators");
        internal static readonly PatchGroup Saplings = new PatchGroup("MyLittleUI.Saplings");
        internal static readonly PatchGroup Fires = new PatchGroup("NoSmokeStayLit.Leaving");

        private static AccessTools.FieldRef<Plant, ZNetView>? plantView;

        internal static void PrepareElevators(Assembly? odin)
        {
            if (Elevators.Installed)
                return;

            if (Elevators.Absent(odin, "OdinArchitect") || Elevators.OnServer())
                return;

            Guard.Build(odin, ExpectedBuilds.OdinArchitect);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);
            Elevators.Prefix(
                Guard.Method(Guard.Type(odin, "OdinArchitect.MultiFloorElevator"), "Update", typeof(void)),
                LooksAtSomethingReal
            );
        }

        internal static void VerifyElevators() =>
            Elevators.Confirm("elevators don't cause errors when what you're looking at disappears.");

        internal static void PrepareSaplings(Assembly? ui)
        {
            if (Saplings.Installed)
                return;

            if (Saplings.Absent(ui, "MyLittleUI") || Saplings.OnServer())
                return;

            Guard.Build(ui, ExpectedBuilds.MyLittleUi);
            Guard.Build(typeof(Plant).Assembly, ExpectedBuilds.ValheimClient);
            plantView = AccessTools.FieldRefAccess<Plant, ZNetView>(
                Guard.Field(typeof(Plant), "m_nview", typeof(ZNetView))
            );

            // MyLittleUI adds nothing to an empty text
            Saplings.Postfix(Guard.Method(typeof(Plant), "GetHoverText", typeof(string)), Forget, Priority.First);
        }

        internal static void VerifySaplings() =>
            Saplings.Confirm("the time left to grow doesn't cause errors when a sapling disappears.");

        internal static void PrepareFires(Assembly? fires)
        {
            if (Fires.Installed)
                return;

            if (Fires.Absent(fires, "NoSmokeStayLit"))
                return;

            Guard.Build(fires, ExpectedBuilds.NoSmokeStayLit);
            Guard.Build(typeof(Fireplace).Assembly, ExpectedBuilds.ValheimAllRoles);
            Fires.Prefix(
                Guard.Method(
                    Guard.Type(fires, "NoSmokeStayLit.Patches.FireplaceIsBurning_Patch"),
                    "Postfix",
                    typeof(void),
                    typeof(Fireplace),
                    typeof(bool).MakeByRefType(),
                    typeof(GameObject).MakeByRefType(),
                    typeof(ZNetView).MakeByRefType()
                ),
                HasWeather
            );
        }

        internal static void VerifyFires() => Fires.Confirm("fires don't cause errors while you leave a world.");

        // It reads the keys again next frame
        private static bool LooksAtSomethingReal()
        {
            Player player = Player.m_localPlayer;
            if (!Elevators.Enabled || player == null)
                return true;

            GameObject target = player.GetHoverObject();
            return ReferenceEquals(target, null) || target != null;
        }

        private static void Forget(Plant __instance, ref string __result)
        {
            if (Saplings.Enabled && plantView?.Invoke(__instance).IsValid() == false)
                __result = "";
        }

        private static bool HasWeather() => !Fires.Enabled || EnvMan.instance != null;
    }
}
