using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // PrivateArea.CheckAccess hardcodes Player.m_localPlayer.
    // Completely fucking useless on a dedicated server or another owning client.
    // Truly peak multiplayer architecture. FUCK YOU IRONGATE!!!
    internal static class Wards
    {
        private static readonly AccessTools.FieldRef<List<PrivateArea>> areas = AccessTools.StaticFieldRefAccess<
            List<PrivateArea>
        >(Guard.Field(typeof(PrivateArea), "m_allAreas", typeof(List<PrivateArea>), isStatic: true));

        private static readonly AccessTools.FieldRef<PrivateArea, Piece> piece = AccessTools.FieldRefAccess<
            PrivateArea,
            Piece
        >(Guard.Field(typeof(PrivateArea), "m_piece", typeof(Piece), isStatic: false));

        private static readonly Func<PrivateArea, bool> enabled = AccessTools.MethodDelegate<Func<PrivateArea, bool>>(
            Guard.Method(typeof(PrivateArea), "IsEnabled", typeof(bool))
        );

        private static readonly Func<PrivateArea, Vector3, float, bool> inside = AccessTools.MethodDelegate<
            Func<PrivateArea, Vector3, float, bool>
        >(Guard.Method(typeof(PrivateArea), "IsInside", typeof(bool), typeof(Vector3), typeof(float)));

        private static readonly Func<PrivateArea, long, bool> permitted = AccessTools.MethodDelegate<
            Func<PrivateArea, long, bool>
        >(Guard.Method(typeof(PrivateArea), "IsPermitted", typeof(bool), typeof(long)));

        // Force the static ctor at startup so renamed ward fields fail the group right away instead of mid-game
        internal static void Resolve() => RuntimeHelpers.RunClassConstructor(typeof(Wards).TypeHandle);

        internal static bool Permits(Vector3 position, long playerId)
        {
            foreach (PrivateArea ward in areas())
            {
                if (
                    enabled(ward)
                    && inside(ward, position, 0f)
                    && piece(ward).GetCreator() != playerId
                    && !permitted(ward, playerId)
                )
                {
                    return false;
                }
            }

            return true;
        }
    }
}
