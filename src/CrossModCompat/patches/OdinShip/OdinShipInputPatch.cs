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
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "OdinShip.Input",
            "OdinShip controls retained"
        );

        private static readonly KeyCode[] customizationKeys = [KeyCode.G, KeyCode.H, KeyCode.J, KeyCode.L, KeyCode.K];
        private static readonly KeyCode[] turretKeys = [KeyCode.T];
        private static bool customizationInRadial;
        private static bool turretInRadial;

        internal static readonly Func<Player, bool> takeInput = AccessTools.MethodDelegate<Func<Player, bool>>(
            Guard.Method(typeof(Player), "TakeInput", typeof(bool))
        );

        internal sealed class Members
        {
            internal required Func<Turret?, bool> IsCannon { get; init; }
        }

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed || Group.Absent(assembly, "OdinShip") || Group.OnServer())
                return;

            OdinShipCorePatch.CheckBuild(assembly);

            Group.State = new Members
            {
                IsCannon = AccessTools.MethodDelegate<Func<Turret?, bool>>(
                    Guard.Method(
                        Guard.Type(assembly, "OdinShip.TurretModePatch"),
                        "IsCustomTurret",
                        typeof(bool),
                        typeof(Turret)
                    )
                ),
            };

            Group.Prefix(Handler(assembly, "ShipCustomizationPatch"), GateCustomization);
            Group.Prefix(Handler(assembly, "TurretModePatch"), GateTurret);
            Group.Prefix(Guard.Method(typeof(Player), "HandleRadialInput", typeof(void)), LeaveEmotesClosed);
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

        private static bool GateCustomization(Player __0) => Gate(__0, customizationKeys, ref customizationInRadial);

        private static bool GateTurret(Player __0) => Gate(__0, turretKeys, ref turretInRadial);

        private static bool Gate(Player player, KeyCode[] keys, ref bool inRadial)
        {
            if (!Group.Enabled || player != Player.m_localPlayer)
                return true;

            // The press that closes a radial menu was meant for the menu
            bool wasInRadial = inRadial;
            inRadial = Hud.InRadial();

            // Check keys first so we don't pay the UI/TakeInput checks on idle frames
            return !AnyDown(keys) || (!wasInRadial && Available());
        }

        // T is the game's key for emotes too, and with that menu open the next T would only close it
        private static bool LeaveEmotesClosed(Player __instance)
        {
            if (
                !Group.Active(out Members? m)
                || !AnyDown(turretKeys)
                || __instance != Player.m_localPlayer
                || Hud.InRadial()
            )
                return true;

            GameObject? aimed = __instance.GetHoverObject();
            return aimed == null || !m.IsCannon(aimed.GetComponentInParent<Turret>());
        }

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

            // G also opens the game's quick menu, so a press that does that isn't a press inside the menu
            bool inRadial = Hud.InRadial() && !ZInput.GetButtonDown("OpenRadial");
            bool uiOpen = TextInput.IsVisible() || Minimap.IsOpen() || inRadial;
            return !uiOpen && (TextViewer.instance == null || !TextViewer.instance.IsVisible());
        }
    }
}
