using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // MagicRevamp thinks a summon is yours if you own the ZDO. Walk away once and another peer owns it, then they can
    // dismiss it and you can't. So save the caster on the ZDO.
    internal static class MagicRevampSummonPatch
    {
        internal static readonly PatchGroup<AccessTools.FieldRef<Tameable, ZNetView>> Group =
            new PatchGroup<AccessTools.FieldRef<Tameable, ZNetView>>(
                "MagicRevamp.Summons",
                applied: "you can always send your own summons away, and nobody else can."
            );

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

        internal static void Prepare(Assembly? magic)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(magic, "MagicRevamp") || Group.OnServer())
                return;

            Guard.Build(magic, ExpectedBuilds.MagicRevamp);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);

            Group.State = AccessTools.FieldRefAccess<Tameable, ZNetView>(
                Guard.Field(typeof(Tameable), "m_nview", typeof(ZNetView))
            );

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

        // SpawnAbility calls Command on a new summon to make it follow the caster
        private static void Sign(Tameable __instance, Humanoid user)
        {
            Player me = Player.m_localPlayer;
            if (
                !Group.Active(out AccessTools.FieldRef<Tameable, ZNetView>? view)
                || user != me
                || !__instance.name.StartsWith("BMR_")
            )
                return;

            ZDO zdo = view(__instance).GetZDO();
            if (zdo.m_uid.UserID == ZDOMan.GetSessionID() && zdo.GetLong(CasterKey) == 0)
                zdo.Set(CasterKey, me.GetPlayerID());
        }

        private static bool IsMine(ZNetView view)
        {
            if (!Group.Enabled)
                return view.IsOwner();

            // No caster saved, so it was summoned without this fix
            long caster = view.GetZDO().GetLong(CasterKey);
            if (caster == 0)
                return view.IsOwner();

            Player me = Player.m_localPlayer;
            return me != null && caster == me.GetPlayerID();
        }
    }
}
