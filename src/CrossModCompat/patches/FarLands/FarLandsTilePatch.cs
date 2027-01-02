using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // FarLands registers its tiles' RenderGroupSubscriber before they're ever active, and Unity doesn't call OnDisable
    // on objects that never were. So a destroyed spare tile stays registered, throws at the next dungeon door, and
    // every distant tile after it stays hidden.
    internal static class FarLandsTilePatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "FarLands.Tiles",
            applied: "the distant land comes back when you leave a dungeon."
        );

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<object, GameObject?> Tile { get; init; }
            internal required Action<RenderGroupSubscriber> SignOff { get; init; }
        }

        internal static void Prepare(Assembly? farlands)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(farlands, "FarLands") || Group.OnServer())
                return;

            Guard.Build(farlands, ExpectedBuilds.FarLands);
            Guard.Build(typeof(RenderGroupSubscriber).Assembly, ExpectedBuilds.ValheimClient);
            Type view = Guard.Type(farlands, "FarLands.TileView");

            Group.State = new Members
            {
                Tile = AccessTools.FieldRefAccess<object, GameObject?>(
                    Guard.Field(view, "Object", typeof(GameObject), isStatic: false)
                ),
                SignOff = ModAccess.Call<Action<RenderGroupSubscriber>>(
                    Guard.Method(typeof(RenderGroupSubscriber), "Unregister", typeof(void))
                ),
            };

            Group.Prefix(Guard.Method(view, "Destroy", typeof(void)), Destroying);
        }

        private static void Destroying(object __instance)
        {
            if (!Group.Active(out Members? m))
                return;

            GameObject? tile = m.Tile(__instance);
            if (tile != null && tile.GetComponent(typeof(RenderGroupSubscriber)) is RenderGroupSubscriber land)
                m.SignOff(land);
        }
    }
}
