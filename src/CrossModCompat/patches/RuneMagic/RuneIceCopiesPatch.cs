using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // Two players can both freeze the same spot before either one sees the other's ice. RuneMagic then removes
    // whichever piece shows up second, but only on your own screen if it isn't yours. The game puts it right back,
    // RuneMagic removes it again, and a portal next to it never finishes loading.
    // Pick the same piece on every PC and delete it for everybody.
    internal static class RuneIceCopiesPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("RuneMagic.IceCopies");

        private static readonly MethodInfo copy = AccessTools.DeclaredMethod(typeof(RuneIceCopiesPatch), nameof(Copy));

        internal sealed class Members
        {
            internal required MethodInfo DestroyNow { get; init; }
            internal required MethodInfo Has { get; init; }
            internal required AccessTools.FieldRef<object> Pieces { get; init; }
            internal required Func<object, string, MonoBehaviour> Get { get; init; }
            internal required Action<object, string, object> Set { get; init; }
            internal required AccessTools.FieldRef<MonoBehaviour, ZNetView> View { get; init; }
            internal required AccessTools.FieldRef<MonoBehaviour, float> Size { get; init; }
        }

        internal static void Prepare(Assembly? rune)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(rune, "RuneMagic"))
                return;

            Guard.Build(rune, ExpectedBuilds.RuneMagic);
            Guard.Build(typeof(ZNet).Assembly, ExpectedBuilds.ValheimAllRoles);
            Type ice = Guard.Type(rune, "ValheimMod.Monobehaviours.IceTimedDestruction");
            MethodInfo destroy = Guard.Method(ice, "DestroyNow", typeof(void));
            Type map = typeof(Dictionary<,>).MakeGenericType(typeof(string), ice);

            Group.State = new Members
            {
                DestroyNow = destroy,
                Has = Guard.Method(map, "ContainsKey", typeof(bool), typeof(string)),
                Pieces = AccessTools.StaticFieldRefAccess<object>(Guard.Field(ice, "cellMapping", map, isStatic: true)),
                Get = ModAccess.Call<Func<object, string, MonoBehaviour>>(Guard.Getter(map, "Item", ice)),
                Set = ModAccess.Call<Action<object, string, object>>(AccessTools.PropertySetter(map, "Item")),
                View = AccessTools.FieldRefAccess<MonoBehaviour, ZNetView>(
                    Guard.Field(ice, "m_nview", typeof(ZNetView), isStatic: false)
                ),
                Size = AccessTools.FieldRefAccess<MonoBehaviour, float>(
                    Guard.Field(ice, "currentScaleFactor", typeof(float), isStatic: false)
                ),
            };

            Group.Transpiler(Guard.Method(ice, "ensureUniqueness", typeof(void)), Rewrite);
        }

        internal static void Verify() =>
            Group.Confirm("portals next to another player's water-walking ice finish loading.");

        private static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "RuneMagic's check for ice in the same spot changed",
                code =>
                {
                    if (Group.State is not { } m)
                        return false;

                    int place = Unique(code, i => code[i].Calls(m.Has)) - 1;
                    int site = Site(code, i => code[i].Calls(m.DestroyNow));
                    if (place < 0 || !code[place].IsLdloc() || site < 0)
                        return false;

                    code.InsertRange(
                        site,
                        [
                            new CodeInstruction(code[place].opcode, code[place].operand),
                            new CodeInstruction(OpCodes.Call, copy),
                            new CodeInstruction(OpCodes.Castclass, m.DestroyNow.DeclaringType),
                        ]
                    );
                    return true;
                }
            );

        private static MonoBehaviour Copy(MonoBehaviour arrived, string place)
        {
            if (!Group.Active(out Members? m))
                return arrived;

            MonoBehaviour standing = m.Get(m.Pieces(), place);
            MonoBehaviour gone = arrived;

            if (Stays(m.View(arrived).GetZDO(), m.View(standing).GetZDO()))
            {
                // Full size right away, somebody might be standing on it
                m.Size(arrived) = m.Size(standing);
                m.Set(m.Pieces(), place, arrived);
                gone = standing;
            }

            // Only the owner can delete it for everybody
            if (m.View(gone).IsValid())
                m.View(gone).ClaimOwnership();

            return gone;
        }

        // ZDOID.CompareTo goes by the order in which this PC met the players, which is different on every PC
        private static bool Stays(ZDO? arrived, ZDO? standing)
        {
            if (arrived == null || standing == null)
                return standing == null;

            ZDOID a = arrived.m_uid;
            ZDOID b = standing.m_uid;
            return a.UserID != b.UserID ? a.UserID < b.UserID : a.ID < b.ID;
        }
    }
}
