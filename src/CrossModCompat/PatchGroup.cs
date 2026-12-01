using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MonoMod.Cil;

namespace CrossModCompat
{
    // Hooks for one feature that either all stick or all roll back together.
    // Prepare registers them in Awake, then Confirm verifies them in Start once other mods are done.
    //
    // Harmony records a patch BEFORE actually rebuilding the target,
    // and startup optimizers can just skip the rebuild.
    // So Add attaches Built (an ILManipulator, NOT a transpiler).
    // Transpilers force HarmonyX to round-trip the whole method through CodeInstruction
    // and choke to death on stuff like FarLands' TerrainCompData.Parse exception filter.
    //
    // Also, HarmonyX reruns transpilers whenever anyone else patches the same method. If a rerun
    // stops matching, this group dies while its other hooks stay attached, so every hook has to check Enabled.
    internal class PatchGroup
    {
        internal const string OriginalRetained = "original behavior retained";

        private enum Stage
        {
            Idle,
            Pending,
            Enabled,

            // Died after Confirm or rollback blew up. Hooks might still be attached, so they have to no-op.
            Lost,
        }

        private readonly List<(MethodBase Target, MethodInfo Hook, HarmonyPatchType Kind)> hooks = [];
        private readonly List<(MethodBase Target, Patch Patch, HarmonyPatchType Kind)> removed = [];

        // Starts false so a transpiler that never ran still fails Confirm
        private readonly Dictionary<MethodBase, bool> rewrites = [];

        // Lose doesn't log before Confirm, so stash the reason here
        private readonly Dictionary<MethodBase, string> rejections = [];
        private readonly Dictionary<MethodBase, bool> builds = [];

        // Built is static and only gets MethodBase, so we map targets back to groups here
        private static readonly Dictionary<MethodBase, List<PatchGroup>> watchers = [];
        private static readonly MethodInfo built = AccessTools.DeclaredMethod(typeof(PatchGroup), nameof(Built));

        // Transpilers rerun on every re-patch, don't spam the log
        private readonly HashSet<MethodBase> threw = [];
        private readonly string retained;
        private readonly Action? clearState;
        private readonly PatchGroup? requires;
        private readonly List<PatchGroup> dependents = [];
        private Stage stage;

        internal PatchGroup(
            string name,
            string retained = OriginalRetained,
            Action? clearState = null,
            PatchGroup? requires = null
        )
        {
            Name = name;
            Owner = Plugin.Guid + "." + name;
            this.retained = retained;
            this.clearState = clearState;
            this.requires = requires;
            requires?.dependents.Add(this);
        }

        internal string Name { get; }
        internal string Owner { get; }
        internal bool Pending => stage == Stage.Pending;
        internal bool Enabled => stage == Stage.Enabled;
        internal bool Installed => stage != Stage.Idle;

        // Transpile might match again later, doesn't matter. Once it's lost, hooks stay off.
        internal bool Lost => stage == Stage.Lost;

        internal void Inactive(string reason) => CompatibilityInstaller.Info($"{Name}: {reason}; inactive.");

        // Display name, not the assembly name
        internal bool Absent([NotNullWhen(false)] Assembly? mod, string name)
        {
            if (mod != null)
                return false;

            Inactive(name + " absent");
            return true;
        }

        internal bool OnServer()
        {
            if (!Guard.KnownServerBuild())
                return false;

            CompatibilityInstaller.Info($"{Name}: client-only; inactive on dedicated server.");
            return true;
        }

        // For groups that can't register until Start (waiting on another mod's hooks)
        internal void Await()
        {
            if (stage == Stage.Idle)
                stage = Stage.Pending;
        }

        private void Register()
        {
            if (requires is { Pending: false, Enabled: false })
                throw new InvalidOperationException($"{requires.Name} is not applied.");

            Await();
        }

        internal void Prefix(MethodBase target, Delegate hook, int priority = Priority.Normal) =>
            Add(target, new HarmonyMethod(hook.Method) { priority = priority }, HarmonyPatchType.Prefix);

        internal void Prefix(MethodBase target, HarmonyMethod hook) => Add(target, hook, HarmonyPatchType.Prefix);

        internal void Postfix(MethodBase target, Delegate hook, int priority = Priority.Normal) =>
            Add(target, new HarmonyMethod(hook.Method) { priority = priority }, HarmonyPatchType.Postfix);

        internal void Postfix(MethodBase target, HarmonyMethod hook) => Add(target, hook, HarmonyPatchType.Postfix);

        internal void Finalizer(MethodBase target, Delegate hook, int priority = Priority.Normal) =>
            Add(target, new HarmonyMethod(hook.Method) { priority = priority }, HarmonyPatchType.Finalizer);

        internal void Transpiler(MethodBase target, Delegate hook) =>
            Add(target, new HarmonyMethod(hook.Method), HarmonyPatchType.Transpiler);

        internal void Transpiler(MethodBase target, HarmonyMethod hook) =>
            Add(target, hook, HarmonyPatchType.Transpiler);

        internal void ILManipulator(MethodBase target, Delegate hook) =>
            Add(target, new HarmonyMethod(hook.Method), HarmonyPatchType.ILManipulator);

        private void Add(MethodBase target, HarmonyMethod hook, HarmonyPatchType kind)
        {
            Register();
            var harmony = new Harmony(Owner);
            HarmonyMethod? manipulator = null;

            if (kind is HarmonyPatchType.Transpiler or HarmonyPatchType.ILManipulator)
            {
                if (rewrites.ContainsKey(target))
                    throw new InvalidOperationException($"{Name} already rewrites {Guard.Name(target)}.");

                rewrites[target] = false;
            }

            // Transpilers need Built too, because GetCurrentInstructions reruns them without actually rebuilding
            if (!builds.ContainsKey(target))
            {
                Watch(target);
                hooks.Add((target, built, HarmonyPatchType.ILManipulator));
                manipulator = new HarmonyMethod(built);
            }

            if (kind == HarmonyPatchType.ILManipulator && manipulator != null)
            {
                harmony.Patch(target, ilmanipulator: manipulator);
                manipulator = null;
            }

            // An older build doesn't count for this new hook
            builds[target] = false;
            // Record before Patch() since transpilers and manipulators run inside it
            hooks.Add((target, hook.method, kind));
            harmony.Patch(
                target,
                prefix: kind == HarmonyPatchType.Prefix ? hook : null,
                postfix: kind == HarmonyPatchType.Postfix ? hook : null,
                transpiler: kind == HarmonyPatchType.Transpiler ? hook : null,
                finalizer: kind == HarmonyPatchType.Finalizer ? hook : null,
                ilmanipulator: kind == HarmonyPatchType.ILManipulator ? hook : manipulator
            );
        }

        private void Watch(MethodBase target)
        {
            if (!watchers.TryGetValue(target, out List<PatchGroup> groups))
                watchers[target] = groups = [];

            groups.Add(this);
        }

        private void Unwatch(MethodBase target)
        {
            if (watchers.TryGetValue(target, out List<PatchGroup> groups) && groups.Remove(this) && groups.Count == 0)
                watchers.Remove(target);
        }

        // ILManipulators only run during an actual rebuild, leave the IL untouched
        private static void Built(MethodBase original)
        {
            if (watchers.TryGetValue(original, out List<PatchGroup> groups))
            {
                foreach (PatchGroup group in groups)
                    group.builds[original] = true;
            }
        }

        // Pulls another mod's prefix/postfix so Fail can put it back.
        // Harmony Unpatch nukes all registrations of that method, so it has to be the only one.
        internal void Remove(MethodBase target, MethodInfo hook, string owner, HarmonyPatchType kind)
        {
            // Guard.Restore only handles prefix/postfix
            if (kind is not HarmonyPatchType.Prefix and not HarmonyPatchType.Postfix)
                throw new ArgumentOutOfRangeException(
                    nameof(kind),
                    kind,
                    "Only prefixes and postfixes can be restored."
                );

            Register();
            removed.Add((target, Guard.Sole(target, hook, owner, kind), kind));
            new Harmony(Owner).Unpatch(target, hook);

            if (Guard.Registrations(target, hook) != 0)
                throw new InvalidOperationException($"{Guard.Name(hook)} remained registered on {Guard.Name(target)}.");
        }

        // Run on a deep copy so a failed edit doesn't leak half-changed IL back out
        internal IEnumerable<CodeInstruction> Transpile(
            MethodBase target,
            IEnumerable<CodeInstruction> instructions,
            string lost,
            Func<List<CodeInstruction>, bool> edit
        ) => Transpile(target, instructions, (List<CodeInstruction> code) => edit(code) ? null : lost);

        internal IEnumerable<CodeInstruction> Transpile(
            MethodBase target,
            IEnumerable<CodeInstruction> instructions,
            Func<List<CodeInstruction>, string?> rejection
        )
        {
            var original = instructions.ToList();
            var code = original.Select(i => new CodeInstruction(i)).ToList();
            return Report(target, () => rejection(code)) ? code : original;
        }

        // CodeMatcher already copies the instructions
        internal IEnumerable<CodeInstruction> Transpile(
            MethodBase target,
            IEnumerable<CodeInstruction> instructions,
            Func<CodeMatcher, string?> rejection
        )
        {
            var original = instructions.ToList();
            var matcher = new CodeMatcher(original);
            return Report(target, () => rejection(matcher)) ? matcher.InstructionEnumeration() : original;
        }

        // Manipulators edit the Cecil body in place, so the caller has to validate everything before mutating il
        internal void Manipulate(MethodBase target, ILContext il, string lost, Func<ILContext, bool> edit) =>
            _ = Report(target, () => edit(il) ? null : lost);

        private bool Report(MethodBase target, Func<string?> edit)
        {
            string? rejection;
            try
            {
                rejection = edit();
            }
            catch (Exception exception)
            {
                // Throwing out of a transpiler can nuke another mod's entire deferred patch batch
                if (threw.Add(target))
                    CompatibilityInstaller.Error($"{Name}: the rewrite of {Guard.Name(target)} threw. {exception}");

                rejection = $"the rewrite of {Guard.Name(target)} threw";
            }

            if (rewrites.ContainsKey(target))
                rewrites[target] = rejection == null;

            if (rejection == null)
            {
                rejections.Remove(target);
                return true;
            }

            rejections[target] = rejection;
            Lose(rejection);
            return false;
        }

        internal void Lose(string reason)
        {
            if (stage != Stage.Enabled)
                return;

            stage = Stage.Lost;
            CompatibilityInstaller.Error($"{Name}: NO LONGER APPLIED; {reason}; {retained}.");
            CompatibilityInstaller.Outcome(Name, applied: false);
            EndDependents();
        }

        private void EndDependents()
        {
            foreach (PatchGroup dependent in dependents)
                dependent.Lose($"{Name} is no longer applied");
        }

        // check is for anything that has to wait for Start (like inspecting other mods' hooks)
        internal bool Confirm(string applied, Action? check = null)
        {
            if (stage != Stage.Pending)
                return false;

            if (requires is { Enabled: false })
            {
                Fail($"{requires.Name} is not applied");
                return false;
            }

            try
            {
                check?.Invoke();
            }
            catch (Exception exception)
            {
                Fail(exception);
                return false;
            }

            // check might have called Fail directly
            if (stage != Stage.Pending)
                return false;

            string? failure = Failure();
            if (failure != null)
            {
                Fail(failure);
                return false;
            }

            stage = Stage.Enabled;
            CompatibilityInstaller.Info($"{Name}: APPLIED; {applied}");
            CompatibilityInstaller.Outcome(Name, applied: true);
            return true;
        }

        private string? Failure()
        {
            foreach (KeyValuePair<MethodBase, bool> rewrite in rewrites)
            {
                if (!rewrite.Value)
                {
                    return rejections.TryGetValue(rewrite.Key, out string reason)
                        ? reason
                        : $"the rewrite of {Guard.Name(rewrite.Key)} did not run";
                }
            }

            foreach (KeyValuePair<MethodBase, bool> build in builds)
            {
                if (!build.Value)
                    return $"HarmonyX did not build {Guard.Name(build.Key)} with this group's hooks";
            }

            foreach ((MethodBase target, MethodInfo hook, HarmonyPatchType kind) in hooks)
            {
                if (
                    Guard.Of(Harmony.GetPatchInfo(target), kind).Count(p => p.owner == Owner && p.PatchMethod == hook)
                    != 1
                )
                    return $"{Guard.Name(hook)} is not registered exactly once on {Guard.Name(target)}";
            }

            foreach (IGrouping<MethodBase, MethodBase> target in hooks.Select(h => h.Target).GroupBy(t => t))
            {
                if (Guard.All(Harmony.GetPatchInfo(target.Key)).Count(p => p.owner == Owner) != target.Count())
                    return $"unexpected {Owner} registrations on {Guard.Name(target.Key)}";
            }

            return null;
        }

        // If another mod patched target before we patched its hook, Mono may have inlined that tiny hook into
        // target's wrapper. Rebuilding target now re-JITs the wrapper after the hook has been marked no-inline.
        internal void Rebuild(MethodBase target, string mod)
        {
            if (!Pending)
                return;

            if (new Harmony(Owner).CreateProcessor(target).Patch() == null)
                Fail($"HarmonyX did not rebuild {Guard.Name(target)} after hooking {mod}");
        }

        internal void Fail(string reason) => Stop($"{reason}; {retained}.");

        internal void Fail(Exception exception) => Stop($"{retained}. {exception}");

        private void Stop(string cause)
        {
            CompatibilityInstaller.Outcome(Name, applied: false);

            try
            {
                Rollback(restore: true);
            }
            catch (Exception rollback)
            {
                CompatibilityInstaller.Error(
                    $"{Name}: NOT APPLIED; rollback failed and some hooks may remain, inspect Harmony state; "
                        + $"{cause} {rollback}"
                );
                return;
            }

            CompatibilityInstaller.Error($"{Name}: NOT APPLIED; {cause}");
        }

        // Drops our hooks without restoring other mods' removed hooks (used by tests / quiet shutdown)
        internal void Reset() => Rollback(restore: false);

        private void Rollback(bool restore)
        {
            // Keep it Lost if anything throws so another Reset can retry
            stage = Stage.Lost;
            EndDependents();

            // Unpatching rebuilds targets, don't let Built flip them back to true
            foreach (MethodBase target in builds.Keys)
                Unwatch(target);

            // Not UnpatchSelf, it strips each patch method from every owner, so it'd rip the other
            // groups' Built off any target we share with them
            var harmony = new Harmony(Owner);
            foreach (MethodBase target in hooks.Select(hook => hook.Target).Distinct())
                harmony.Unpatch(target, HarmonyPatchType.All, Owner);

            hooks.Clear();
            rewrites.Clear();
            rejections.Clear();
            threw.Clear();
            builds.Clear();

            if (restore)
                RestoreRemoved();

            removed.Clear();
            // Don't clear on Lose or failed rollback, surviving hooks still need this to fall back to the other mod
            clearState?.Invoke();
            Forget();
            stage = Stage.Idle;
        }

        // Only run after our hooks are gone, otherwise both run and double everything up
        private void RestoreRemoved()
        {
            Exception? failure = null;
            foreach ((MethodBase target, Patch patch, HarmonyPatchType kind) in removed.ToArray())
            {
                try
                {
                    Guard.Restore(target, patch, kind);
                    removed.Remove((target, patch, kind));
                }
                catch (Exception exception)
                {
                    failure ??= exception;
                }
            }

            if (failure != null)
                throw failure;
        }

        private protected virtual void Forget() { }
    }

    // Holds members resolved in Prepare. Only cleared on a clean rollback so lost hooks can still delegate back.
    internal sealed class PatchGroup<T> : PatchGroup
        where T : class
    {
        private T? state;

        internal PatchGroup(
            string name,
            string retained = OriginalRetained,
            Action? clearState = null,
            PatchGroup? requires = null
        )
            : base(name, retained, clearState, requires) { }

        internal T State
        {
            get => state ?? throw new InvalidOperationException($"{Name} has no resolved members.");
            set => state = value;
        }

        internal bool Active([NotNullWhen(true)] out T? members)
        {
            members = Enabled ? state : null;
            return members != null;
        }

        private protected override void Forget() => state = null;
    }
}
