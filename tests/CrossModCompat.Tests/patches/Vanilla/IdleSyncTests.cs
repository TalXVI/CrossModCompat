using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using SysConsole = System.Console;

[TestFixture]
public sealed class IdleSyncTests
{
    private static string Owner => IdleSyncPatch.Group.Owner;

    private static readonly MethodInfo ClientSync = AccessTools.Method(
        typeof(ZSyncTransform),
        "ClientSync",
        [typeof(float)]
    );

    private static readonly MethodInfo OnDisable = AccessTools.Method(typeof(ZSyncTransform), "OnDisable");

    [SetUp]
    public void SetUp() => Cleanup();

    [TearDown]
    public void TearDown() => Cleanup();

    [Test]
    [ClientOnly]
    public void InstallsAndVerifiesIdleSyncHooksOnce()
    {
        using var counters = ScopedOverride.ResetIdleCounters();
        var messages = new List<string>();
        var errors = new List<string>();
        using LogScope logs = Capture(messages, errors);
        Install();
        Assert.That(errors.Count == 0, string.Join(Environment.NewLine, errors));
        Assert.That(
            Harmony.GetPatchInfo(ClientSync)?.Prefixes.Count(patch => patch.owner == Owner) == 1,
            "one idle prefix on ClientSync"
        );
        Assert.That(
            Harmony.GetPatchInfo(ClientSync)?.Postfixes.Count(patch => patch.owner == Owner) == 1,
            "one settle postfix on ClientSync"
        );
        Assert.That(
            Harmony.GetPatchInfo(OnDisable)?.Postfixes.Count(patch => patch.owner == Owner) == 1,
            "one forget postfix on OnDisable"
        );
        Assert.That(
            messages.Count(message => message.StartsWith("Performance.IdleSync: APPLIED", StringComparison.Ordinal))
                == 1,
            "one APPLIED status"
        );
        Verify();
        Assert.That(
            messages.Count(message => message.StartsWith("Performance.IdleSync: APPLIED", StringComparison.Ordinal))
                == 1,
            "a second verification does not repeat the status"
        );
    }

    [Test]
    [ClientOnly]
    public void RollsBackAllIdleSyncHooksWhenOnDisableVerificationFails()
    {
        using var counters = ScopedOverride.ResetIdleCounters();
        var messages = new List<string>();
        var errors = new List<string>();
        using LogScope logs = Capture(messages, errors);
        Prepare();
        new Harmony(Owner).Unpatch(OnDisable, HarmonyPatchType.Postfix, Owner);
        Verify();
        Assert.That(
            errors.Count(error => error.StartsWith("Performance.IdleSync: NOT APPLIED", StringComparison.Ordinal)) == 1,
            "failed verification reports NOT APPLIED"
        );
        Assert.That(!OwnsHooks(), "failed verification removes every hook owned by the group");
    }

    [Test]
    [ClientOnly]
    public void ConvergedFollowsVanillaSyncThresholds()
    {
        using var counters = ScopedOverride.ResetIdleCounters();

        static bool Converged(
            bool syncPosition,
            Vector3 position,
            Vector3 target,
            Vector3 velocity,
            float timer,
            bool syncRotation,
            Quaternion rotation,
            Quaternion targetRotation
        ) =>
            IdleSyncPatch.Converged(
                syncPosition,
                position,
                target,
                velocity,
                timer,
                syncRotation,
                rotation,
                targetRotation
            );

        Assert.That(
            Converged(
                true,
                Vector3.zero,
                Vector3.zero,
                Vector3.zero,
                0f,
                true,
                Quaternion.identity,
                Quaternion.identity
            ),
            "resting zero-velocity pose converges"
        );
        Assert.That(
            !Converged(
                true,
                new Vector3(0.0011f, 0, 0),
                Vector3.zero,
                Vector3.zero,
                0f,
                true,
                Quaternion.identity,
                Quaternion.identity
            ),
            "position beyond 0.001 does not converge"
        );
        Assert.That(
            Converged(
                true,
                new Vector3(0.0009f, 0, 0),
                Vector3.zero,
                Vector3.zero,
                0f,
                true,
                Quaternion.identity,
                Quaternion.identity
            ),
            "position within 0.001 converges"
        );
        Assert.That(
            !Converged(
                true,
                Vector3.zero,
                Vector3.zero,
                Vector3.right,
                1.5f,
                true,
                Quaternion.identity,
                Quaternion.identity
            ),
            "pending extrapolation does not converge"
        );
        Assert.That(
            Converged(
                true,
                Vector3.right * 2f,
                Vector3.zero,
                Vector3.right,
                2f,
                true,
                Quaternion.identity,
                Quaternion.identity
            ),
            "capped extrapolation converges at its target"
        );
        Assert.That(
            Converged(
                false,
                Vector3.right * 10f,
                Vector3.zero,
                Vector3.right,
                1.5f,
                true,
                Quaternion.identity,
                Quaternion.identity
            ),
            "disabled position sync ignores position and velocity"
        );
        Assert.That(
            !Converged(
                true,
                Vector3.zero,
                Vector3.zero,
                Vector3.zero,
                0f,
                true,
                Quaternion.identity,
                new Quaternion(0f, 0f, 0.008726535f, 0.9999619f)
            ),
            "rotation beyond 0.001 degrees does not converge"
        );
    }

    [Test]
    [ServerOnly]
    public void StaysInactiveOnDedicatedServer()
    {
        using var counters = ScopedOverride.ResetIdleCounters();
        var messages = new List<string>();
        var errors = new List<string>();
        using LogScope logs = Capture(messages, errors);
        Prepare();
        Verify();
        Assert.That(
            errors.Count == 0 && messages.Exists(message => message.Contains("inactive on dedicated server")),
            "dedicated role logs its inactive status"
        );
        Assert.That(!OwnsHooks(), "dedicated role installs no idle sync hooks");
    }

    private static LogScope Capture(List<string> messages, List<string> errors) =>
        LogScope.Capture(
            info: message =>
            {
                messages.Add(message);

                if (message.StartsWith("Performance.IdleSync:", StringComparison.Ordinal))
                    SysConsole.WriteLine(message);
            },
            error: errors.Add
        );

    private static void Install()
    {
        Prepare();
        Verify();
    }

    private static void Prepare() => IdleSyncPatch.Prepare();

    private static void Verify() => IdleSyncPatch.Verify();

    private static bool OwnsHooks() =>
        Harmony.GetAllPatchedMethods().Any(method => Harmony.GetPatchInfo(method)!.Owners.Contains(Owner));

    private static void Cleanup() => IdleSyncPatch.Group.Reset();
}
