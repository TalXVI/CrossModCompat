using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // G is MagicRevamp's key for the next spell and the game's key for the quick menu, so with a staff in your hands
    // every new spell also throws that menu in your face
    internal static class MagicRevampCycleKeyPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("MagicRevamp.CycleKey");

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<ConfigEntry<KeyCode>?> Key { get; init; }
            internal required Func<bool> CanCycle { get; init; }
            internal required Func<KeyCode, bool, string> Path { get; init; }
        }

        internal static void Prepare(Assembly? magic)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(magic, "MagicRevamp") || Group.OnServer())
                return;

            Guard.Build(magic, ExpectedBuilds.MagicRevamp);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);

            Group.State = new Members
            {
                Key = AccessTools.StaticFieldRefAccess<ConfigEntry<KeyCode>?>(
                    Guard.Field(
                        Guard.Type(magic, "MagicRevamp.Plugin"),
                        "_cycleSpell",
                        typeof(ConfigEntry<KeyCode>),
                        isStatic: true
                    )
                ),
                CanCycle = AccessTools.MethodDelegate<Func<bool>>(
                    Guard.Method(Guard.Type(magic, "MagicRevamp.Functions.CycleSpells"), "StavesEquipped", typeof(bool))
                ),
                Path = AccessTools.MethodDelegate<Func<KeyCode, bool, string>>(
                    Guard.Method(typeof(ZInput), "KeyCodeToPath", typeof(string), typeof(KeyCode), typeof(bool))
                ),
            };

            Group.Prefix(Guard.Method(typeof(Player), "HandleRadialInput", typeof(void)), LeaveMenuClosed);
        }

        internal static void Verify() =>
            Group.Confirm("the key for the next spell doesn't open the quick menu while you hold a staff.");

        private static bool LeaveMenuClosed(Player __instance)
        {
            if (
                !Group.Active(out Members? m)
                || !ZInput.GetButtonDown("OpenRadial")
                || __instance != Player.m_localPlayer
                || Hud.InRadial()
            )
                return true;

            // Somebody who gave the menu a key of its own can open it while the other one is still down
            ConfigEntry<KeyCode>? key = m.Key();
            return key == null
                || !Input.GetKey(key.Value)
                || ZInput.instance.GetButtonDef("OpenRadial").GetActionPath() != m.Path(key.Value, false)
                || !m.CanCycle();
        }
    }
}
