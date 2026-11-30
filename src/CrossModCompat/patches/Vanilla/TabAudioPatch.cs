using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using static CrossModCompat.ILMatch;
using Object = UnityEngine.Object;

namespace CrossModCompat
{
    internal static class TabAudioPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup("UI.TabAudio", "original UI behavior retained");

        private static readonly FieldInfo timer = Guard.Field(
            typeof(ButtonSfx),
            "m_sfxTimer",
            typeof(SfxTimer),
            isStatic: true
        );

        private static readonly MethodInfo play = Guard.Method(
            typeof(ButtonSfx),
            "PlaySfx",
            typeof(void),
            typeof(GameObject),
            typeof(GameObject)
        );

        private static readonly MethodInfo buttonSound = AccessTools.DeclaredMethod(
            typeof(TabAudioPatch),
            nameof(CreateButtonSound)
        );

        internal static Scope? scope;

        internal static TabAudioTicket? ticket;

        internal static void Prepare()
        {
            if (Group.Installed)
                return;

            if (Group.OnServer())
                return;

            Guard.Build(typeof(InventoryGui).Assembly, ExpectedBuilds.ValheimClient);
            Guard.Build(typeof(ButtonSfx).Assembly, ExpectedBuilds.GuiUtilsClient);
            Tab("OnTabCraftPressed", BeginCraft);
            Tab("OnTabUpgradePressed", BeginUpgrade);
            Group.Postfix(
                Guard.Method(
                    typeof(EffectList),
                    "Create",
                    typeof(GameObject[]),
                    typeof(Vector3),
                    typeof(Quaternion),
                    typeof(Transform),
                    typeof(float),
                    typeof(int),
                    typeof(ZDOID)
                ),
                Created,
                Priority.Last
            );
            Group.Transpiler(
                Guard.Method(typeof(ButtonSfx), "PlaySfx", typeof(void), typeof(GameObject), typeof(GameObject)),
                Rewrite
            );
        }

        internal static void Verify() => Group.Confirm("fixed double click sound on Craft/Upgrade tabs.", InstallVcp);

        private static void InstallVcp()
        {
            Patch[] matches =
                Harmony
                    .GetPatchInfo(play)
                    ?.Prefixes.Where(p =>
                        p.owner == Mods.Vcp
                        && p.PatchMethod.DeclaringType?.FullName
                            == "ValheimCommunityPatch.Patches.Correctness.DoubleClickSoundPatch"
                        && p.PatchMethod.Name == "PlaySfxPrefix"
                    )
                    .ToArray()
                ?? [];

            if (matches.Length == 0)
                return;

            if (matches.Length != 1)
                throw new InvalidOperationException("VCP registered the click prefix more than once.");

            MethodInfo hook = matches[0].PatchMethod;
            if (hook.DeclaringType is not { } hookType)
                throw new NotSupportedException("VCP click prefix has no declaring type.");

            Guard.Build(hookType.Assembly, ExpectedBuilds.Vcp);
            Guard.Method(
                hookType,
                hook.Name,
                typeof(void),
                typeof(ButtonSfx),
                typeof(GameObject).MakeByRefType(),
                typeof(GameObject).MakeByRefType(),
                typeof(bool)
            );
            // VCP nulls out both audio AND vibration.
            // Suppress VCP when we have a ticket so only the dupe audio gets skipped.
            Group.Prefix(hook, SkipVcpDuplicate);
        }

        private static bool SkipVcpDuplicate(ButtonSfx __0, ref GameObject __1) =>
            !Group.Enabled || ticket == null || !ticket.Matches(__0, __1, Time.frameCount);

        private delegate void BeginHook(InventoryGui __instance, out Scope? __state);

        private static void Tab(string pressed, BeginHook begin)
        {
            MethodInfo target = Guard.Method(typeof(InventoryGui), pressed, typeof(void));
            Group.Prefix(target, begin, Priority.First);
            Group.Finalizer(target, End);
        }

        internal static void BeginCraft(InventoryGui __instance, out Scope? __state) =>
            Begin(__instance, __instance.m_tabCraft, out __state);

        internal static void BeginUpgrade(InventoryGui __instance, out Scope? __state) =>
            Begin(__instance, __instance.m_tabUpgrade, out __state);

        private static void Begin(InventoryGui gui, Button button, out Scope? previous)
        {
            previous = scope;
            scope = Group.Enabled ? new Scope(gui, button) : null;
            ticket = null;
        }

        internal static Exception? End(Exception? __exception, Scope? __state)
        {
            if (__exception != null)
                ticket = null;

            scope = __state;
            return __exception;
        }

        private static void Created(EffectList __instance, GameObject[] __result)
        {
            Scope? current = scope;
            if (!Group.Enabled || current == null || !current.Button || __result == null)
                return;

            if (!ReferenceEquals(__instance, current.Gui.m_setActiveGroupEffects))
                return;

            ButtonSfx[] components = current.Button.GetComponents<ButtonSfx>();
            if (components.Length != 1)
                return;

            ButtonSfx button = components[0];
            if (!button)
                return;

            GameObject prefab = button.m_sfxPrefab;
            if (!ClickPrefab(prefab, button))
                return;

            EffectList.EffectData[] entries = __instance.m_effectPrefabs;
            if (
                entries == null
                || entries.Count(e => e != null && e.m_enabled && ReferenceEquals(e.m_prefab, prefab)) != 1
            )
                return;

            ZSFX[] sounds = prefab.GetComponents<ZSFX>();
            AudioSource original = prefab.GetComponent<AudioSource>();
            if (!ClickSound(sounds, original))
                return;

            // Make sure Create actually spawned the sound instead of assuming it did
            int created = __result.Count(go => CreatedSound(go, prefab, sounds[0]));
            if (created == 1)
                ticket = new TabAudioTicket(button, prefab, Time.frameCount);
        }

        // Only match click sfx, never hover/select
        private static bool ClickPrefab(GameObject prefab, ButtonSfx button) =>
            prefab
            && prefab.name == "sfx_gui_button"
            && !ReferenceEquals(prefab, button.m_selectSfxPrefab)
            && !ReferenceEquals(prefab, button.m_enterSfxPrefab);

        private static bool ClickSound(ZSFX[] sounds, AudioSource original)
        {
            if (sounds.Length != 1 || !original || original.mute || original.loop)
                return false;

            ZSFX sound = sounds[0];

            bool clip =
                sound.m_audioClips != null
                && sound.m_audioClips.Length == 1
                && sound.m_audioClips[0]
                && sound.m_audioClips[0].name == "Ui_Click_01";

            bool timing =
                sound.m_playOnAwake
                && sound.m_maxConcurrentSources == 0
                && sound.m_minDelay == 0f
                && sound.m_maxDelay == 0f;

            return clip && timing;
        }

        private static bool CreatedSound(GameObject go, GameObject prefab, ZSFX expected)
        {
            if (!go || go.name != prefab.name + "(Clone)")
                return false;

            ZSFX sound = go.GetComponent<ZSFX>();
            AudioSource audio = go.GetComponent<AudioSource>();
            bool playing = audio && audio.enabled && !audio.mute && !audio.loop;
            return sound && playing && MatchingSound(expected, sound);
        }

        internal static bool MatchingSound(ZSFX expected, ZSFX actual)
        {
            bool clip =
                actual.m_audioClips != null
                && actual.m_audioClips.Length == 1
                && ReferenceEquals(actual.m_audioClips[0], expected.m_audioClips[0]);

            bool timing =
                actual.m_playOnAwake == expected.m_playOnAwake
                && actual.m_maxConcurrentSources == expected.m_maxConcurrentSources
                && actual.m_minDelay == expected.m_minDelay
                && actual.m_maxDelay == expected.m_maxDelay;

            bool envelope =
                actual.m_minPitch == expected.m_minPitch
                && actual.m_maxPitch == expected.m_maxPitch
                && actual.m_minVol == expected.m_minVol
                && actual.m_maxVol == expected.m_maxVol
                && actual.m_fadeInDuration == expected.m_fadeInDuration;

            return clip && timing && envelope;
        }

        internal static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        )
        {
            return Group.Transpile(original, instructions, "the button sound instantiation no longer matches", Edit);
        }

        private static bool Edit(List<CodeInstruction> code)
        {
            int[] creates = Enumerable.Range(0, code.Count).Where(i => Instantiate(code[i])).ToArray();

            // First Instantiate is audio, second is vibration. Leave vibration alone.
            bool match =
                creates.Length == 2
                && Sequence(code, creates[0] - 1, Is(OpCodes.Ldarg_1), Instantiate, Is(OpCodes.Pop), Loads(timer))
                && Sequence(code, creates[1] - 1, Is(OpCodes.Ldarg_2), Instantiate);

            if (!match)
                return false;

            int index = creates[0];

            // Move labels/blocks onto the pushed `this` arg so jumps don't skip it and blow up the stack
            CodeInstruction instance = new CodeInstruction(OpCodes.Ldarg_0)
                .MoveLabelsFrom(code[index])
                .MoveBlocksFrom(code[index]);

            code[index].opcode = OpCodes.Call;
            code[index].operand = buttonSound;
            code.Insert(index, instance);
            return true;
        }

        private static bool Instantiate(CodeInstruction code)
        {
            if (code.operand is not MethodInfo method)
                return false;

            bool generic =
                method.IsGenericMethod && method.GetGenericArguments().SequenceEqual(new[] { typeof(GameObject) });

            return method.DeclaringType == typeof(Object)
                && method.Name == "Instantiate"
                && generic
                && method.GetParameters().Length == 1;
        }

        private static GameObject? CreateButtonSound(GameObject prefab, ButtonSfx button)
        {
            if (Group.Enabled && ticket != null && ticket.Consume(button, prefab, Time.frameCount))
                return null; // caller pops this and still resets m_sfxTimer

            return Object.Instantiate(prefab);
        }

        internal sealed class Scope
        {
            internal readonly InventoryGui Gui;
            internal readonly Button Button;

            internal Scope(InventoryGui gui, Button button)
            {
                Gui = gui;
                Button = button;
            }
        }
    }

    internal sealed class TabAudioTicket
    {
        private readonly ButtonSfx button;
        private readonly GameObject prefab;
        private readonly int frame;
        private bool consumed;

        internal TabAudioTicket(ButtonSfx button, GameObject prefab, int frame)
        {
            this.button = button;
            this.prefab = prefab;
            this.frame = frame;
        }

        internal bool Matches(ButtonSfx source, GameObject effect, int currentFrame) =>
            !consumed && frame == currentFrame && ReferenceEquals(button, source) && ReferenceEquals(prefab, effect);

        internal bool Consume(ButtonSfx source, GameObject effect, int currentFrame)
        {
            if (!Matches(source, effect, currentFrame))
                return false;

            consumed = true;
            return true;
        }
    }
}
