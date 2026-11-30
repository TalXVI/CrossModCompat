using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    internal static class CharacterPreviewPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "Preview.AzuEPI",
            "AzuEPI hooks retained"
        );

        private const string Namespace = "AzuEPI.Game.PlayerPreview.";

        private static readonly AccessTools.FieldRef<Character, Animator> characterAnimator =
            AccessTools.FieldRefAccess<Character, Animator>(
                Guard.Field(typeof(Character), "m_animator", typeof(Animator), isStatic: false)
            );

        internal sealed class Members
        {
            internal required Assembly AzuEpi { get; init; }
            internal required AccessTools.FieldRef<Player> PreviewPlayer { get; init; }
        }

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (Group.OnServer())
                return;

            if (Group.Absent(assembly, "AzuExtendedPlayerInventory"))
                return;

            Guard.Build(assembly, ExpectedBuilds.AzuEpi);
            Guard.Build(typeof(Humanoid).Assembly, ExpectedBuilds.ValheimClient);

            FieldInfo preview = Guard.Field(
                Guard.Type(assembly, Namespace + "AzuEPICharacterPanel"),
                "playerPreviewComp",
                typeof(Player),
                isStatic: true
            );

            Group.State = new Members
            {
                AzuEpi = assembly,
                PreviewPlayer = AccessTools.StaticFieldRefAccess<Player>(preview),
            };

            // Wait for Start in case StartupAccelerator deferred AzuEPI's patches
            Group.Await();
        }

        internal static void Verify()
        {
            if (!Group.Pending)
                return;

            Assembly assembly = Group.State.AzuEpi;
            Group.Confirm("character preview ignores other players' equipment changes.", () => Replace(assembly));
        }

        private static void Replace(Assembly assembly)
        {
            var broad = new List<(MethodInfo Target, MethodInfo Postfix)>();
            foreach ((string name, Type result) in new[] { ("EquipItem", typeof(bool)), ("UnequipItem", typeof(void)) })
            {
                MethodInfo target = Guard.Method(
                    typeof(Humanoid),
                    name,
                    result,
                    typeof(ItemDrop.ItemData),
                    typeof(bool)
                );

                MethodInfo postfix = Guard.Method(
                    Guard.Type(assembly, Namespace + "PreviewInstantRefresh_" + name),
                    "Postfix",
                    typeof(void)
                );

                RequirePostfix(target, postfix);
                broad.Add((target, postfix));
            }

            // Make sure AzuEPI's local-player hooks are actually there before we rip out the broad ones
            RequirePostfix(
                Guard.Method(typeof(VisEquipment), "UpdateEquipmentVisuals", typeof(void)),
                Guard.Method(
                    Guard.Type(assembly, Namespace + "PreviewInstantRefresh_VisEquipmentPatch"),
                    "Postfix",
                    typeof(void),
                    typeof(VisEquipment)
                )
            );
            RequirePostfix(
                Guard.Method(typeof(Humanoid), "SetupAnimationState", typeof(void)),
                Guard.Method(
                    Guard.Type(assembly, Namespace + "UpdatePlayerPreviewVisuals"),
                    "Postfix",
                    typeof(void),
                    typeof(Humanoid)
                )
            );

            MethodInfo refresh = Guard.Method(
                Guard.Type(assembly, Namespace + "PlayerPreviewManager"),
                "UpdatePlayerPreview",
                typeof(void),
                typeof(Humanoid)
            );

            // Keep weapon stance syncing without doing the full pose reset / re-render
            Group.Postfix(refresh, SyncStance, Priority.Last);

            foreach ((MethodInfo target, MethodInfo postfix) in broad)
                Group.Remove(target, postfix, Mods.AzuEpi, HarmonyPatchType.Postfix);
        }

        private static void RequirePostfix(MethodInfo target, MethodInfo expected) =>
            Guard.Sole(target, expected, Mods.AzuEpi, HarmonyPatchType.Postfix);

        private static void SyncStance(Humanoid __0)
        {
            if (!__0 || __0 != Player.m_localPlayer || !Group.Active(out Members? m))
                return;

            Player clone = m.PreviewPlayer();
            if (!clone)
                return;

            Animator source = characterAnimator(__0);
            Animator preview = characterAnimator(clone);
            if (!source || !preview)
                return;

            int state = source.GetInteger("statei");
            float blend = source.GetFloat("statef");

            if (preview.GetInteger("statei") != state)
                preview.SetInteger("statei", state);

            if (preview.GetFloat("statef") != blend)
                preview.SetFloat("statef", blend);
        }
    }
}
