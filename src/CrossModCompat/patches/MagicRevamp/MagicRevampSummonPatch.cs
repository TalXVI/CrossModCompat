using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // MagicRevamp thinks a summon is yours when your PC owns it. Walk away from it once and another player owns it,
    // then you can't send it away anymore and they can. So write down on it who summoned it.
    internal static class MagicRevampSummonPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("MagicRevamp.Summons");

        internal static readonly int CasterKey = "CrossModCompat_Caster".GetStableHashCode();

        private static readonly MethodInfo isOwner = Guard.Method(
            typeof(ZNetView),
            nameof(ZNetView.IsOwner),
            typeof(bool)
        );

        private static readonly MethodInfo isMine = AccessTools.DeclaredMethod(
            typeof(MagicRevampSummonPatch),
            nameof(IsMine)
        );

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<Tameable, ZNetView> View { get; init; }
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
                View = AccessTools.FieldRefAccess<Tameable, ZNetView>(
                    Guard.Field(typeof(Tameable), "m_nview", typeof(ZNetView))
                ),
            };

            // At the summon limit it can be gone right after this
            Group.Prefix(Guard.Method(typeof(Tameable), "Command", typeof(void), typeof(Humanoid), typeof(bool)), Sign);

            Group.Transpiler(
                Guard.Method(
                    Guard.Type(magic, "MagicRevamp.Plugin+<>c"),
                    "<Update>b__26_0",
                    typeof(bool),
                    typeof(Character)
                ),
                Rewrite
            );

            Group.Transpiler(
                Guard.Method(
                    Guard.Type(magic, "MagicRevamp.Patches.TameablePatch"),
                    "Postfix",
                    typeof(void),
                    typeof(Tameable),
                    typeof(string).MakeByRefType()
                ),
                Rewrite
            );
        }

        internal static void Verify() =>
            Group.Confirm("you can always send your own summons away, and nobody else can.");

        private static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "MagicRevamp's check for your own summons changed",
                code =>
                {
                    int site = Unique(code, i => code[i].Calls(isOwner));
                    if (site < 0)
                        return false;

                    code[site].opcode = OpCodes.Call;
                    code[site].operand = isMine;
                    return true;
                }
            );

        // The first thing a summon hears is that it has to follow whoever summoned it
        private static void Sign(Tameable __instance, Humanoid user)
        {
            Player me = Player.m_localPlayer;
            if (!Group.Active(out Members? m) || user != me || !__instance.name.StartsWith("BMR_"))
                return;

            ZDO zdo = m.View(__instance).GetZDO();
            if (zdo.m_uid.UserID == ZDOMan.GetSessionID() && zdo.GetLong(CasterKey) == 0)
                zdo.Set(CasterKey, me.GetPlayerID());
        }

        private static bool IsMine(ZNetView view)
        {
            if (!Group.Enabled)
                return view.IsOwner();

            // Summoned before you had this fix, or by somebody who doesn't have it
            long caster = view.GetZDO().GetLong(CasterKey);
            if (caster == 0)
                return view.IsOwner();

            Player me = Player.m_localPlayer;
            return me != null && caster == me.GetPlayerID();
        }
    }
}
