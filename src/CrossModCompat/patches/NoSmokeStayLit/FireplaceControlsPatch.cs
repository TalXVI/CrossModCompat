using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    internal static class FireplaceControlsPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup("NoSmokeStayLit.Controls");

        private static readonly AccessTools.FieldRef<Fireplace, ZNetView> netView = AccessTools.FieldRefAccess<
            Fireplace,
            ZNetView
        >("m_nview");

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(assembly, "NoSmokeStayLit"))
                return;

            if (Group.OnServer())
                return;

            Guard.Build(assembly, ExpectedBuilds.NoSmokeStayLit);
            Guard.Build(typeof(Fireplace).Assembly, ExpectedBuilds.ValheimClient);
            Group.Prefix(
                Guard.Method(
                    Guard.Type(assembly, "NoSmokeStayLit.TastyUtils"),
                    "ToggleFireplaceMode",
                    typeof(void),
                    typeof(Fireplace)
                ),
                Claim
            );
        }

        internal static void Verify() =>
            Group.Confirm("fireplace mode controls claim ownership before NoSmokeStayLit writes.");

        private static void Claim(Fireplace __0)
        {
            ZNetView view = netView(__0);
            // Same as their smelter code - ClaimOwnership is sync and a no-op if we already own it
            if (view != null && view.IsValid())
                view.ClaimOwnership();
        }
    }
}
