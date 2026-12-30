using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    internal static class BetterMapPortalPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "Map.Portals",
            requires: BetterMapPersistencePatch.Group
        );

        internal sealed class Members
        {
            internal required BetterMapAccess Api { get; init; }
            internal required Func<ZDO, string> Tag { get; init; }
            internal required Func<string, string> Label { get; init; }
            internal required Func<int, bool> IsPortal { get; init; }
            internal required MethodInfo MapPins { get; init; }
        }

        private static readonly MethodInfo automaticPins = AccessTools.DeclaredMethod(
            typeof(BetterMapPortalPatch),
            nameof(AutomaticPins)
        );

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (BetterMapAccess.Prepare(assembly, Group, true) is not { } api)
                return;

            Group.State = new Members
            {
                Api = api,
                Tag = AccessTools.MethodDelegate<Func<ZDO, string>>(
                    api.Method("Pins.PortalPins", "TagOf", typeof(string), typeof(ZDO))
                ),
                Label = AccessTools.MethodDelegate<Func<string, string>>(
                    api.Method("Pins.PortalPins", "Label", typeof(string), typeof(string))
                ),
                IsPortal = AccessTools.MethodDelegate<Func<int, bool>>(
                    api.Method("Pins.PortalPins", "IsPortal", typeof(bool), typeof(int))
                ),
                MapPins = api.Method("MapPins", "Of", typeof(List<Minimap.PinData>), typeof(Minimap)),
            };

            Group.Prefix(
                api.Method("Pins.NamedPins", "Retag", typeof(void), typeof(Vector3), typeof(string)),
                RetagRequest
            );
            Group.Prefix(
                api.Method(
                    "Pins.AutoPins",
                    "Portal",
                    typeof(void),
                    typeof(ZDO),
                    typeof(Vector3),
                    typeof(float),
                    typeof(float)
                ),
                Refresh
            );
            MethodInfo destroyed = api.Method("Pins.PortalPins", "Destroyed", typeof(void), typeof(ZDO));
            Group.Transpiler(destroyed, DestructionSelection);
            Group.Prefix(destroyed, BeforeDestruction);
        }

        internal static void Verify() =>
            Group.Confirm("updating and removing BetterMap portal pins on rename and destroy.");

        private static bool RetagRequest() => !Group.Enabled;

        private static IEnumerable<CodeInstruction> DestructionSelection(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        ) =>
            Group.Transpile(
                original,
                instructions,
                (List<CodeInstruction> code) =>
                {
                    Members m = Group.State;
                    if (code.Count(i => i.Calls(m.MapPins)) != 1)
                        return "PortalPins.Destroyed no longer reads the map pins once";

                    for (int i = 0; i < code.Count; i++)
                    {
                        if (code[i].Calls(m.MapPins))
                            code[i] = new CodeInstruction(code[i]) { opcode = OpCodes.Call, operand = automaticPins };
                    }

                    return null;
                }
            );

        private static List<Minimap.PinData> AutomaticPins(Minimap map) =>
            Group.Enabled
                ? BetterMapAccess.Pins(map).Where(BetterMapPersistencePatch.AutomaticPortal).ToList()
                : BetterMapAccess.Pins(map);

        // BetterMap's PortalPins.Destroyed refuses to delete a portal pin unless PinRecord.Remove finds a discovery
        // record for it first. The funny thing? SHARED AUTO-PINS DONT EVEN FUCKING HAVE ONE!!! >:(
        // BetterMap's own cleanup just bails out and leaves dead pins behind forever, so we seed a fake discovery
        // record milliseconds before Destroyed runs just to trick BetterMap into cleaning up its own mess.
        private static void BeforeDestruction(ZDO zdo)
        {
            Minimap map = Minimap.instance;
            if (!Group.Active(out Members? m) || map == null || zdo == null || !m.IsPortal(zdo.GetPrefab()))
                return;

            Vector3 position = zdo.GetPosition();
            Minimap.PinType type = m.Api.PortalType;
            foreach (Minimap.PinData pin in BetterMapAccess.Pins(map))
            {
                if (
                    pin.m_type == type
                    && (pin.m_pos - position).sqrMagnitude <= 4f
                    && BetterMapPersistencePatch.AutomaticPortal(pin)
                )
                {
                    BetterMapPersistencePatch.Record(BetterMapAccess.PortalCategory, position);
                    return;
                }
            }
        }

        private static void Refresh(ZDO zdo, Vector3 origin, float rangeSqr)
        {
            if (!Group.Active(out Members? m) || !m.Api.AutoPinPortals)
                return;

            Vector3 position = zdo.GetPosition();
            if ((position - origin).sqrMagnitude > rangeSqr)
                return;

            Minimap map = Minimap.instance;
            string current = m.Label(m.Tag(zdo));
            foreach (Minimap.PinData pin in BetterMapAccess.Pins(map))
            {
                if (BetterMapPersistencePatch.AutomaticPortal(pin) && (pin.m_pos - position).sqrMagnitude <= .01f)
                {
                    BetterMapPersistencePatch.Rename(map, pin, current);
                }
            }
        }
    }
}
