using System;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace CrossModCompat
{
    // Vanilla chest members for ChestRegistry and ChestHandoff. Kept off those classes so a renamed one
    // fails the registry install (through Resolve) instead of every later call into them
    internal static class ContainerAccess
    {
        internal static readonly AccessTools.FieldRef<Container, ZNetView> View = AccessTools.FieldRefAccess<
            Container,
            ZNetView
        >(Guard.Field(typeof(Container), "m_nview", typeof(ZNetView)));

        internal static readonly AccessTools.FieldRef<Container, uint> LastRevision = AccessTools.FieldRefAccess<
            Container,
            uint
        >(Guard.Field(typeof(Container), "m_lastRevision", typeof(uint)));

        internal static readonly AccessTools.FieldRef<Container, bool> InUse = AccessTools.FieldRefAccess<
            Container,
            bool
        >(Guard.Field(typeof(Container), "m_inUse", typeof(bool), isStatic: false));

        internal static readonly Func<Container, bool> Load = AccessTools.MethodDelegate<Func<Container, bool>>(
            Guard.Method(typeof(Container), "Load", typeof(bool))
        );

        internal static readonly Func<Container, long, bool> CheckAccess = AccessTools.MethodDelegate<
            Func<Container, long, bool>
        >(Guard.Method(typeof(Container), "CheckAccess", typeof(bool), typeof(long)));

        internal static readonly Action<ZDO> IncreaseRevision = AccessTools.MethodDelegate<Action<ZDO>>(
            Guard.Method(typeof(ZDO), "IncreaseDataRevision", typeof(void))
        );

        internal static void Resolve() => RuntimeHelpers.RunClassConstructor(typeof(ContainerAccess).TypeHandle);
    }
}
