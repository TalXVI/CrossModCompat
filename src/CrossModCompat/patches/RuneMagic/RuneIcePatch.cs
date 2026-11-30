using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    internal static class RuneIcePatch
    {
        internal static readonly PatchGroup<AccessTools.FieldRef<MonoBehaviour, Vector3>> Group =
            new PatchGroup<AccessTools.FieldRef<MonoBehaviour, Vector3>>("RuneMagic.Ice");

        private const float InitialScale = 0.001f;

        internal static void Prepare(Assembly? rune)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(rune, "RuneMagic"))
                return;

            Guard.Build(rune, ExpectedBuilds.RuneMagic);
            Guard.Build(typeof(ZNet).Assembly, ExpectedBuilds.ValheimAllRoles);
            Type ice = Guard.Type(rune, "ValheimMod.Monobehaviours.IceTimedDestruction");
            MethodInfo awake = Guard.Method(ice, "Awake", typeof(void));
            Group.State = AccessTools.FieldRefAccess<MonoBehaviour, Vector3>(
                Guard.Field(ice, "maxScale", typeof(Vector3), isStatic: false)
            );
            Group.Postfix(awake, Initialize);
        }

        internal static void Verify()
        {
            Group.Confirm("water-walking ice starts at a non-zero scale.");
        }

        // Spawning a convex collider at scale = 0 makes PhysX instantly lose its fucking mind
        // and banish every nearby boat, cart, and whatever the fuck else it feels like into the FUCKING VOID.
        // Start at 0.1% size instead.
        private static void Initialize(MonoBehaviour __instance)
        {
            if (Group.Active(out AccessTools.FieldRef<MonoBehaviour, Vector3>? maxScale))
                __instance.transform.localScale = maxScale(__instance) * InitialScale;
        }
    }
}
