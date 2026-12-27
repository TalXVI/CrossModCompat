using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // MagicRevamp gives woodcutting and mining spells their tool tier and teaches the skill only when the caster's PC
    // owns whatever got hit. A tree some other player owns gets hit with tier 0 and teaches nothing.
    // The owner can't fix that, it has no idea which scroll was used. So do it here, right before the hit is sent.
    internal static class MagicRevampSpellPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup("MagicRevamp.Spells");

        private static readonly MethodInfo invoke = Guard.Method(
            typeof(ZNetView),
            nameof(ZNetView.InvokeRPC),
            typeof(void),
            typeof(string),
            typeof(object[])
        );

        private static readonly MethodInfo send = AccessTools.DeclaredMethod(
            typeof(MagicRevampSpellPatch),
            nameof(Send)
        );

        internal static void Prepare(Assembly? magic)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(magic, "MagicRevamp") || Group.OnServer())
                return;

            Guard.Build(magic, ExpectedBuilds.MagicRevamp);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);

            foreach (
                Type target in new[]
                {
                    typeof(TreeBase),
                    typeof(TreeLog),
                    typeof(Destructible),
                    typeof(MineRock),
                    typeof(MineRock5),
                }
            )
                Group.Transpiler(Guard.Method(target, "Damage", typeof(void), typeof(HitData)), Rewrite);

            Group.Prefix(Guard.Method(typeof(Character), "Damage", typeof(void), typeof(HitData)), SpareCreature);
        }

        internal static void Verify() =>
            Group.Confirm("woodcutting and mining spells work the same on things that other players own.");

        private static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "the way hits are sent to the owner changed",
                code =>
                {
                    int sites = 0;

                    for (int i = 0; i < code.Count; i++)
                    {
                        if (!code[i].Calls(invoke))
                            continue;

                        code[i].opcode = OpCodes.Call;
                        code[i].operand = send;

                        code.InsertRange(
                            i,
                            new[]
                            {
                                new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[i]),
                                new CodeInstruction(OpCodes.Ldarg_1),
                            }
                        );

                        i += 2;
                        sites++;
                    }

                    return sites > 0;
                }
            );

        private static void Send(ZNetView view, string rpc, object[] args, Component target, HitData hit)
        {
            if (Group.Enabled && view.IsValid() && !view.IsOwner())
                Cast(hit, target);

            view.InvokeRPC(rpc, args);
        }

        private static void Cast(HitData hit, Component target)
        {
            Player me = Player.m_localPlayer;
            if (Scroll(me, hit) is not { } scroll)
                return;

            if (scroll.m_name.Contains("scroll_woodcutting") && hit.m_damage.m_chop > 0f && IsWood(target))
            {
                hit.m_toolTier = (short)scroll.m_toolTier;
                me.RaiseSkill(Skills.SkillType.WoodCutting, 0.2f);
            }
            else if (scroll.m_name.Contains("scroll_mining") && hit.m_damage.m_pickaxe > 0f && IsRock(target))
            {
                hit.m_toolTier = (short)scroll.m_toolTier;
                me.RaiseSkill(Skills.SkillType.Pickaxes, 0.2f);

                // MagicRevamp counts each piece of a big rock twice
                if (target is MineRock5)
                    me.RaiseSkill(Skills.SkillType.Pickaxes, 0.2f);
            }
        }

        private static bool IsWood(Component target) =>
            target is TreeBase or TreeLog or Destructible { m_destructibleType: DestructibleType.Tree };

        private static bool IsRock(Component target) =>
            target is MineRock or MineRock5
            || (
                target is Destructible thing
                && thing.m_destructibleType != DestructibleType.Tree
                && thing.m_damages.m_pickaxe != HitData.DamageModifier.Immune
            );

        // These spells never hurt creatures, but MagicRevamp only stops them on the ones you own
        private static bool SpareCreature(HitData hit) =>
            !Group.Enabled
            || Scroll(Player.m_localPlayer, hit) is not { } scroll
            || !(scroll.m_name.Contains("scroll_woodcutting") || scroll.m_name.Contains("scroll_mining"));

        private static ItemDrop.ItemData.SharedData? Scroll(Player me, HitData hit) =>
            me != null
            && hit.GetAttacker() == me
            && me.GetCurrentWeapon()?.m_shared.m_ammoType.Contains("ammo_spells") == true
                ? me.GetAmmoItem()?.m_shared
                : null;
    }
}
