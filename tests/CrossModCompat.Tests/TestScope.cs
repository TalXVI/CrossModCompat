using System;
using System.Collections.Generic;
using CrossModCompat;
using NUnit.Framework;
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

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ClientOnlyAttribute : CategoryAttribute
{
    public ClientOnlyAttribute()
        : base("ClientOnly") { }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ServerOnlyAttribute : CategoryAttribute
{
    public ServerOnlyAttribute()
        : base("ServerOnly") { }
}

internal sealed class LogScope : IDisposable
{
    private readonly Action<string> previousInfo;
    private readonly Action<string> previousWarning;
    private readonly Action<string> previousError;

    private LogScope(Action<string>? info, Action<string>? warning, Action<string>? error)
    {
        previousInfo = CompatibilityInstaller.Info;
        previousWarning = CompatibilityInstaller.Warning;
        previousError = CompatibilityInstaller.Error;

        if (info != null)
            CompatibilityInstaller.Info = info;

        if (warning != null)
            CompatibilityInstaller.Warning = warning;

        if (error != null)
            CompatibilityInstaller.Error = error;
    }

    internal static LogScope Capture(
        Action<string>? info = null,
        Action<string>? warning = null,
        Action<string>? error = null
    ) => new(info, warning, error);

    public void Dispose()
    {
        CompatibilityInstaller.Info = previousInfo;
        CompatibilityInstaller.Warning = previousWarning;
        CompatibilityInstaller.Error = previousError;
    }
}

internal sealed class ScopedOverride : IDisposable
{
    private readonly Action restore;

    private ScopedOverride(Action restore) => this.restore = restore;

    internal static IDisposable CompatEventHooks(
        Action<string, Container?, string, int, string>? onEvent = null,
        Func<string, Action?>? onOperationScope = null,
        Func<Player, string, IReadOnlyList<Inventory>, bool, Action<Exception?>?>? onCraft = null,
        OperationCallback? onOperation = null
    )
    {
        IDisposable? registration = CompatEvents.Register(
            onEvent ?? ((_, _, _, _, _) => { }),
            onOperationScope ?? (_ => null),
            onCraft ?? ((_, _, _, _) => null),
            onOperation ?? ((_, _, _) => null)
        );

        Assert.That(registration != null, "CompatEvents registration slot was unexpectedly occupied.");
        return registration!;
    }

    internal static ScopedOverride ResetIdleCounters()
    {
        long previousChecked = IdleSyncPatch.Checked;
        long previousSkipped = IdleSyncPatch.Skipped;
        IdleSyncPatch.Checked = 0;
        IdleSyncPatch.Skipped = 0;

        return new ScopedOverride(() =>
        {
            IdleSyncPatch.Checked = previousChecked;
            IdleSyncPatch.Skipped = previousSkipped;
        });
    }

    internal static ScopedOverride NoPendingCraft()
    {
        ChestCraftPatch.Pending? previous = ChestCraftPatch.pending;
        ChestCraftPatch.pending = null;
        return new ScopedOverride(() => ChestCraftPatch.pending = previous);
    }

    internal static ScopedOverride TabAudioTicket(TabAudioTicket? value)
    {
        TabAudioTicket? previous = TabAudioPatch.ticket;
        TabAudioPatch.ticket = value;
        return new ScopedOverride(() => TabAudioPatch.ticket = previous);
    }

    public void Dispose() => restore();
}
