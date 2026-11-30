using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // OdinShip checks chat/console/menus/inv before handling ship and turret keys,
    // and somehow forgot TakeInput, TextInput, map, radial, AND TextViewer.
    // Enjoy accidentally firing cannons while typing on a sign or looking at your map.
    internal static class OdinShipInputPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup("OdinShip.Input", "OdinShip controls retained");
        private static readonly KeyCode[] customizationKeys = [KeyCode.G, KeyCode.H, KeyCode.J, KeyCode.L, KeyCode.K];
        private static readonly KeyCode[] turretKeys = [KeyCode.T];

        internal static readonly Func<Player, bool> takeInput = AccessTools.MethodDelegate<Func<Player, bool>>(
            Guard.Method(typeof(Player), "TakeInput", typeof(bool))
        );

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed || Group.Absent(assembly, "OdinShip") || Group.OnServer())
                return;

            OdinShipCorePatch.CheckBuild(assembly);
            Group.Prefix(Handler(assembly, "ShipCustomizationPatch"), GateCustomization);
            Group.Prefix(Handler(assembly, "TurretModePatch"), GateTurret);
        }

        internal static void Verify()
        {
            Group.Confirm("OdinShip hotkeys ignored while typing or in menus.");
        }

        private static MethodInfo Handler(Assembly assembly, string type) =>
            Guard.Method(
                Guard.Type(assembly, "OdinShip." + type),
                "Player_Update_Postfix",
                typeof(void),
                typeof(Player)
            );

        private static bool GateCustomization(Player __0) => Gate(__0, customizationKeys);

        private static bool GateTurret(Player __0) => Gate(__0, turretKeys);

        // Check keys first so we don't pay the UI/TakeInput checks on idle frames
        private static bool Gate(Player player, KeyCode[] keys) =>
            !Group.Enabled || player != Player.m_localPlayer || !AnyDown(keys) || Available();

        private static bool AnyDown(KeyCode[] keys)
        {
            foreach (KeyCode key in keys)
            {
                if (Input.GetKeyDown(key))
                    return true;
            }

            return false;
        }

        private static bool Available()
        {
            Player player = Player.m_localPlayer;
            if (player == null || !takeInput(player))
                return false;

            bool uiOpen = TextInput.IsVisible() || Minimap.IsOpen() || Hud.InRadial();
            return !uiOpen && (TextViewer.instance == null || !TextViewer.instance.IsVisible());
        }
    }
}
