using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // Skip ClientSync once an object has settled and nothing moved or changed.
    // Revision + owner + target checks catch network updates, cached pose catches local moves,
    // and non-sleeping / gravity bodies just fall back to vanilla.
    internal static class IdleSyncPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "Performance.IdleSync",
            "vanilla sync retained",
            Clear
        );

        private static readonly Dictionary<ZSyncTransform, Rest> rest = new Dictionary<ZSyncTransform, Rest>(
            ReferenceComparer<ZSyncTransform>.Instance
        );

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<ZSyncTransform, ZNetView> NetView { get; init; }
            internal required AccessTools.FieldRef<ZSyncTransform, Rigidbody> Body { get; init; }
            internal required AccessTools.FieldRef<ZSyncTransform, bool> IsKinematicBody { get; init; }
            internal required AccessTools.FieldRef<ZSyncTransform, float> TargetPosTimer { get; init; }
        }

        internal static long Checked;
        internal static long Skipped;
        internal static bool Active => Group.Enabled;
        internal static int Settled => rest.Count;

        internal static void Prepare()
        {
            if (Group.Installed)
                return;

            if (Group.OnServer())
                return;

            Guard.Build(typeof(ZSyncTransform).Assembly, ExpectedBuilds.ValheimClient);
            MethodInfo clientSync = Guard.Method(typeof(ZSyncTransform), "ClientSync", typeof(void), typeof(float));
            MethodInfo onDisable = Guard.Method(typeof(ZSyncTransform), "OnDisable", typeof(void));

            Group.State = new Members
            {
                NetView = AccessTools.FieldRefAccess<ZSyncTransform, ZNetView>(Field("m_nview", typeof(ZNetView))),
                Body = AccessTools.FieldRefAccess<ZSyncTransform, Rigidbody>(Field("m_body", typeof(Rigidbody))),
                IsKinematicBody = AccessTools.FieldRefAccess<ZSyncTransform, bool>(
                    Field("m_isKinematicBody", typeof(bool))
                ),
                TargetPosTimer = AccessTools.FieldRefAccess<ZSyncTransform, float>(
                    Field("m_targetPosTimer", typeof(float))
                ),
            };

            Group.Prefix(clientSync, Skip);
            Group.Postfix(clientSync, Settle);
            Group.Postfix(onDisable, Forget);
        }

        internal static void Verify()
        {
            Group.Confirm("skipping unchanged transform sync for resting remote objects.");
        }

        internal static bool IsSettled(ZSyncTransform sync) => rest.ContainsKey(sync);

        // Thresholds match vanilla SyncPosition / ClientSync
        internal static bool Converged(
            bool syncPosition,
            Vector3 position,
            Vector3 target,
            Vector3 velocity,
            float timer,
            bool syncRotation,
            Quaternion rotation,
            Quaternion targetRotation
        )
        {
            if (syncPosition)
            {
                if (!velocity.Equals(Vector3.zero) && timer < 2f)
                    return false;

                if (Vector3.Distance(position, target + velocity * Mathf.Min(timer, 2f)) > 0.001f)
                    return false;
            }

            return !syncRotation || Quaternion.Angle(rotation, targetRotation) <= 0.001f;
        }

        private static bool Skip(ZSyncTransform __instance, out bool __state)
        {
            __state = false;

            if (!Group.Active(out Members? m))
                return true;

            Checked++;

            if (!rest.TryGetValue(__instance, out Rest? state))
                return true;

            ZNetView view = m.NetView(__instance);
            if (!view)
            {
                rest.Remove(__instance);
                return true;
            }

            ZDO? zdo = view.GetZDO();
            if (zdo == null || Changed(zdo, state))
            {
                rest.Remove(__instance);
                return true;
            }

            Rigidbody rigidbody = m.Body(__instance);
            if (rigidbody && (!rigidbody.IsSleeping() || rigidbody.useGravity))
            {
                rest.Remove(__instance);
                return true;
            }

            if (
                state.Transform == null
                || !state.Transform.position.Equals(state.Position)
                || !state.Transform.rotation.Equals(state.Rotation)
            )
            {
                rest.Remove(__instance);
                return true;
            }

            Skipped++;
            __state = true;
            return false;
        }

        private static void Settle(ZSyncTransform __instance, bool __state)
        {
            if (!Group.Active(out Members? m) || __state)
                return;

            if (
                m.IsKinematicBody(__instance)
                || __instance.m_characterParentSync
                || __instance.m_syncScale
                || __instance.m_syncBodyVelocity
            )
            {
                rest.Remove(__instance);
                return;
            }

            ZNetView view = m.NetView(__instance);
            if (!view)
            {
                rest.Remove(__instance);
                return;
            }

            ZDO? zdo = view.GetZDO();
            if (zdo == null || zdo.IsOwner())
            {
                rest.Remove(__instance);
                return;
            }

            Rigidbody rigidbody = m.Body(__instance);
            if (rigidbody && (!rigidbody.IsSleeping() || rigidbody.useGravity))
            {
                rest.Remove(__instance);
                return;
            }

            bool hasOwner = zdo.HasOwner();
            Vector3 velocity = hasOwner ? zdo.GetVec3(ZDOVars.s_velHash, Vector3.zero) : Vector3.zero;
            Transform transform = __instance.transform;
            Vector3 position = transform.position;
            Quaternion rotation = transform.rotation;
            Vector3 target = zdo.GetPosition();
            Quaternion targetRotation = zdo.GetRotation();
            float timer = m.TargetPosTimer(__instance);
            if (
                !Converged(
                    __instance.m_syncPosition,
                    position,
                    target,
                    velocity,
                    timer,
                    __instance.m_syncRotation,
                    rotation,
                    targetRotation
                )
            )
            {
                rest.Remove(__instance);
                return;
            }

            if (!rest.TryGetValue(__instance, out Rest? state))
            {
                state = new Rest();
                rest.Add(__instance, state);
            }

            state.Zdo = zdo;
            state.Revision = zdo.DataRevision;
            state.HadOwner = hasOwner;
            state.Target = target;
            state.Position = position;
            state.Rotation = rotation;
            state.Transform = transform;
        }

        private static void Forget(ZSyncTransform __instance) => rest.Remove(__instance);

        private static FieldInfo Field(string name, Type fieldType) =>
            Guard.Field(typeof(ZSyncTransform), name, fieldType, isStatic: false);

        private static void Clear()
        {
            rest.Clear();
            Checked = Skipped = 0;
        }

        private static bool Changed(ZDO zdo, Rest state) =>
            !ReferenceEquals(zdo, state.Zdo)
            || zdo.IsOwner()
            || zdo.DataRevision != state.Revision
            || zdo.HasOwner() != state.HadOwner
            || !zdo.GetPosition().Equals(state.Target);

        private sealed class Rest
        {
            internal ZDO? Zdo;
            internal uint Revision;
            internal bool HadOwner;
            internal Vector3 Target;
            internal Vector3 Position;
            internal Quaternion Rotation;
            internal Transform? Transform;
        }
    }
}
