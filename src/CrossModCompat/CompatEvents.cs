using System;
using System.Collections.Generic;
using OperationCallback = System.Func<
    string,
    Player,
    float,
    (
        System.Action<
            System.Collections.Generic.IReadOnlyList<Container>,
            System.Collections.Generic.IReadOnlyList<(Container Chest, float Distance)>
        > TrackChests,
        System.Action<System.Exception?> End
    )?
>;

namespace CrossModCompat
{
    // Lets a diagnostics mod listen in on chest and crafting events.
    // If an observer throws, it gets logged once and swallowed so it can't break crafting.
    public static class CompatEvents
    {
        internal const int Info = 0;
        internal const int Warning = 1;
        internal const int Problem = 2;

        internal sealed class OperationHandle
        {
            private readonly Action<IReadOnlyList<Container>, IReadOnlyList<(Container Chest, float Distance)>>? track;
            private readonly Action<Exception?>? end;

            internal OperationHandle(
                Action<IReadOnlyList<Container>, IReadOnlyList<(Container Chest, float Distance)>>? track,
                Action<Exception?>? end
            )
            {
                this.track = track;
                this.end = end;
            }

            internal void TrackChests(
                IReadOnlyList<Container> refreshed,
                IReadOnlyList<(Container Chest, float Distance)> outside
            )
            {
                if (track != null)
                    Safe("CompatEvents.TrackChests", () => track(refreshed, outside));
            }

            internal void End(Exception? exception)
            {
                if (end != null)
                    Safe("CompatEvents.EndOperation", () => end(exception));
            }
        }

        private sealed class Observer
        {
            internal required Action<string, Container?, string, int, string> OnEvent { get; init; }
            internal required Func<string, Action?> OnOperationScope { get; init; }

            internal required Func<
                Player,
                string,
                IReadOnlyList<Inventory>,
                bool,
                Action<Exception?>?
            > OnCraft { get; init; }

            internal required OperationCallback OnOperation { get; init; }
        }

        private sealed class Registration : IDisposable
        {
            private readonly Observer owned;

            internal Registration(Observer owned) => this.owned = owned;

            public void Dispose()
            {
                lock (gate)
                {
                    if (ReferenceEquals(observer, owned))
                        observer = null;
                }
            }
        }

        private static readonly object gate = new object();
        private static readonly HashSet<string> reportedFaults = new HashSet<string>(StringComparer.Ordinal);
        private static Observer? observer;

        internal static bool HasObserver => observer != null;

        public static IDisposable? Register(
            Action<string, Container?, string, int, string> onEvent,
            Func<string, Action?> onOperationScope,
            Func<Player, string, IReadOnlyList<Inventory>, bool, Action<Exception?>?> onCraft,
            OperationCallback onOperation
        )
        {
            lock (gate)
            {
                if (observer != null)
                    return null;

                observer = new Observer
                {
                    OnEvent = onEvent,
                    OnOperationScope = onOperationScope,
                    OnCraft = onCraft,
                    OnOperation = onOperation,
                };

                return new Registration(observer);
            }
        }

        public static string PatchOutcomes() => CompatibilityInstaller.Outcomes();

        public static Func<string>? ChestSettingsSummary { get; internal set; }

        public static Func<ZSyncTransform, bool>? IsIdleSettled { get; internal set; }

        public static Func<(bool Active, int Settled, long Skipped, long Checked)>? IdleSyncStats { get; internal set; }

        internal static void Emit(
            string kind,
            Container? chest,
            string details = "",
            int severity = Info,
            string extra = ""
        )
        {
            Observer? current = observer;
            if (current == null)
                return;

            Safe("CompatEvents.OnEvent", () => current.OnEvent(kind, chest, details, severity, extra));
        }

        internal static Action? EnterScope(string operation)
        {
            Observer? current = observer;
            if (current == null)
                return null;

            Action? restore = Safe("CompatEvents.OnOperationScope", () => current.OnOperationScope(operation));
            return restore == null ? null : () => Safe("CompatEvents.EndScope", restore);
        }

        internal static Action<Exception?>? BeginCraft(
            Player player,
            string description,
            IReadOnlyList<Inventory> inventories,
            bool unmeasured
        )
        {
            Observer? current = observer;
            if (current == null)
                return null;

            Action<Exception?>? end = Safe(
                "CompatEvents.OnCraft",
                () => current.OnCraft(player, description, inventories, unmeasured)
            );

            return end == null ? null : exception => Safe("CompatEvents.EndCraft", () => end(exception));
        }

        internal static OperationHandle? BeginOperation(string operation, Player player, float range)
        {
            Observer? current = observer;
            if (current == null)
                return null;

            (
                Action<IReadOnlyList<Container>, IReadOnlyList<(Container Chest, float Distance)>> TrackChests,
                Action<Exception?> End
            )? result = Safe("CompatEvents.OnOperation", () => current.OnOperation(operation, player, range));

            return result == null ? null : new OperationHandle(result.Value.TrackChests, result.Value.End);
        }

        internal static string Short(string hash) => hash.Length > 12 ? hash.Substring(0, 12) : hash;

        private static void Safe(string site, Action call)
        {
            try
            {
                call();
            }
            catch (Exception error)
            {
                ReportFault(site, error);
            }
        }

        private static T? Safe<T>(string site, Func<T?> call)
        {
            try
            {
                return call();
            }
            catch (Exception error)
            {
                ReportFault(site, error);
                return default;
            }
        }

        private static void ReportFault(string site, Exception error)
        {
            bool first;
            lock (gate)
                first = reportedFaults.Add(site);

            if (first)
                CompatibilityInstaller.Error(
                    "CompatEvents observer fault in " + site + "; gameplay continues. " + error
                );
        }
    }
}
