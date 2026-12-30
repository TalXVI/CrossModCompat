using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // FarLands' tiles sign up to hear when you go indoors before they're ever switched on, and Unity doesn't tell an
    // object that was never on that it's being destroyed. So a spare tile that gets thrown away never signs off, the
    // game trips over it at the next door, and all the distant land after it stays hidden.
    internal static class FarLandsTilePatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("FarLands.Tiles");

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

        internal static void Verify() => Group.Confirm("the distant land comes back when you leave a dungeon.");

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
