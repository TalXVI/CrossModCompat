using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // TeleportBoats passes Time.time to WaterVolume.GetWaterSurface, but that parameter is waveFactor. So the waves
    // grow with every second you play. After a few minutes boats fall from the sky or land on the beach, and later it
    // can't find any water at all.
    internal static class BoatLandingPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup(
            "TeleportBoats.Landing",
            applied: "boats that come through a portal with you land on the water."
        );

        private static readonly MethodInfo surface = Guard.Method(
            typeof(WaterVolume),
            "GetWaterSurface",
            typeof(float),
            typeof(Vector3),
            typeof(float)
        );

        private static readonly MethodInfo time = Guard.Getter(typeof(Time), "time", typeof(float));

        internal static void Prepare(Assembly? boats)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(boats, "TeleportBoats") || Group.OnServer())
                return;

            Guard.Build(boats, ExpectedBuilds.TeleportBoats);
            Guard.Build(typeof(WaterVolume).Assembly, ExpectedBuilds.ValheimClient);

            Type transport = Guard.Type(boats, "TeleportBoats.BoatTransport");
            Group.Transpiler(
                Guard.Method(
                    transport,
                    "TryGetWaterSurfaceHeight",
                    typeof(bool),
                    typeof(Vector3),
                    typeof(float),
                    typeof(float).MakeByRefType(),
                    Guard.Type(boats, "TeleportBoats.BoatTransport+WaterRejection").MakeByRefType()
                ),
                Rewrite
            );
        }

        private static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "TeleportBoats' search for water changed",
                code =>
                {
                    int ask = Unique(code, i => Sequence(code, i, Calls(time), Calls(surface)));
                    if (ask < 0)
                        return false;

                    code[ask].opcode = OpCodes.Ldc_R4;
                    code[ask].operand = 1f;
                    return true;
                }
            );
    }
}
