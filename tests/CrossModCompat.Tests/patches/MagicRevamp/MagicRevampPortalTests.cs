using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using BepInEx;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

[TestFixture]
public sealed class MagicRevampPortalTests
{
    private const string Fixture = "CrossModCompat.Tests.MagicRevampPortal";
    private const string Foreign = "CrossModCompat.Tests.MagicRevampPortal.Foreign";
    private static readonly List<IntPtr> pointers = [];

    private static readonly MethodInfo teleport = AccessTools.Method(
        typeof(Character),
        nameof(Character.TeleportTo),
        [typeof(Vector3), typeof(Quaternion), typeof(bool)]
    );

    private static Type portalType = null!;
    private static MethodInfo enter = null!;
    private static Player player = null!;
    private static Transform transform = null!;
    private static bool owner;
    private static bool teleportResult;
    private static int calls;
    private static int routed;
    private static int claims;
    private static int destroys;
    private static string? path;

    private Assembly? magicRevamp;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        path = Directory
            .GetFiles(Path.Combine(Program.Profile, "BepInEx/plugins"), "MagicRevamp.dll", SearchOption.AllDirectories)
            .SingleOrDefault();

        if (Program.IsServer || path == null)
            return;

        magicRevamp = Assembly.LoadFrom(path);
        portalType = magicRevamp.GetType("MagicRevamp.Functions.TeleportMagic", true)!;
        enter = AccessTools.Method(portalType, "OnTriggerEnter");
    }

    [SetUp]
    public void SetUp() => CleanState();

    [TearDown]
    public void TearDown() => CleanState();

    [Test]
    public void AbsentModStaysInactive()
    {
        MagicRevampPortalPatch.Prepare(null);
        MagicRevampPortalPatch.Verify();
        Assert.That(!MagicRevampPortalPatch.Group.Installed, "absent mod installed a hook");
    }

    [Test]
    [ServerOnly]
    public void ServerKeepsPortalInactive()
    {
        MagicRevampPortalPatch.Prepare(path == null ? null : Assembly.LoadFrom(path));
        MagicRevampPortalPatch.Verify();
        Assert.That(!MagicRevampPortalPatch.Group.Installed, "client portal hook installed on server");
    }

    [Test]
    [ClientOnly]
    public void RejectsUnsupportedMagicRevampBuild()
    {
        bool rejected = false;
        try
        {
            MagicRevampPortalPatch.Prepare(typeof(MagicRevampPortalTests).Assembly);
        }
        catch (NotSupportedException)
        {
            rejected = true;
        }

        Assert.That(rejected && !MagicRevampPortalPatch.Group.Installed, "unknown build was accepted");
    }

    [Test]
    [ClientOnly]
    public void PreservesAcceptedAndForwardedCalls()
    {
        if (magicRevamp == null)
            Assert.Ignore("MagicRevamp.dll is not installed in PROFILE_PATH.");

        using var scene = new Scene(magicRevamp);
        scene.Enter(true, 1f, false);
        Assert.That(
            calls == 1 && !teleportResult && scene.Marked,
            "MagicRevamp baseline did not mark a rejected owner call"
        );
        scene.Exit();
        Assert.That(claims == 1 && destroys == 1, "MagicRevamp baseline did not remove the portal");
        MagicRevampPortalPatch.Prepare(magicRevamp);
        MagicRevampPortalPatch.Verify();
        Assert.That(MagicRevampPortalPatch.Group.Installed, "audited trigger was not patched");
        scene.Enter(true, 1f, false);
        Assert.That(calls == 1 && !teleportResult && !scene.Marked, "rejected owner call marked the portal");
        scene.Exit();
        Assert.That(claims == 0 && destroys == 0, "rejected owner call removed the portal");
        scene.Enter(true, 3f, false, alreadyTeleporting: true);
        Assert.That(calls == 1 && !teleportResult && !scene.Marked, "already-teleporting owner marked the portal");
        scene.Enter(true, 3f, false);
        Assert.That(calls == 1 && teleportResult && scene.Marked, "accepted owner call was changed");
        scene.Exit();
        Assert.That(claims == 1 && destroys == 1, "accepted teleport no longer removes the portal");
        scene.Enter(false, 1f, false);
        Assert.That(
            calls == 1 && !teleportResult && routed == 1 && scene.Marked,
            "forwarded non-owner call was changed"
        );
        scene.Exit();
        Assert.That(claims == 1 && destroys == 1, "forwarded call changed MagicRevamp exit behavior");
        scene.Enter(true, 1f, true);
        Assert.That(!teleportResult && scene.Marked, "a later rejected call cleared an earlier accepted flag");
    }

    [Test]
    [ClientOnly]
    public void RejectsUnexpectedTriggerSignature()
    {
        if (magicRevamp == null)
            Assert.Ignore("MagicRevamp.dll is not installed in PROFILE_PATH.");

        var errors = new List<string>();
        using var _ = LogScope.Capture(error: errors.Add);
        new Harmony(Fixture).Patch(enter, prefix: Hook(nameof(Noop)));
        MagicRevampPortalPatch.Prepare(magicRevamp);
        List<CodeInstruction> source = PatchProcessor.GetOriginalInstructions(enter);
        int call = source.FindIndex(i => i.Calls(teleport));
        Assert.That(call >= 0, "fixture could not find teleport call");
        source[call + 1] = new CodeInstruction(OpCodes.Nop);
        var before = source.Select(i => new CodeInstruction(i)).ToList();
        ILGenerator generator = new DynamicMethod("portal_rejection", typeof(void), Type.EmptyTypes).GetILGenerator();
        var after = MagicRevampPortalPatch.Rewrite(source, generator, enter).ToList();
        Assert.That(Same(before, after), "rejected rewrite changed incoming IL");
        MagicRevampPortalPatch.Verify();
        Assert.That(
            !MagicRevampPortalPatch.Group.Installed && errors.Count == 1 && errors[0].Contains("NOT APPLIED"),
            "shape mismatch did not roll back"
        );
        Assert.That(
            Harmony.GetPatchInfo(enter)!.Prefixes.Any(p => p.owner == Fixture),
            "rollback removed another owner"
        );
    }

    [Test]
    [ClientOnly]
    public void StaysInactiveAfterConflictingTranspilerRemoved()
    {
        if (magicRevamp == null)
            Assert.Ignore("MagicRevamp.dll is not installed in PROFILE_PATH.");

        var errors = new List<string>();
        using var _ = LogScope.Capture(error: errors.Add);
        using var scene = new Scene(magicRevamp);
        MagicRevampPortalPatch.Prepare(magicRevamp);
        MagicRevampPortalPatch.Verify();
        new Harmony(Foreign).Patch(enter, transpiler: Hook(nameof(InsertNop), Priority.First));
        Assert.That(errors.Count == 1 && errors[0].Contains("NO LONGER APPLIED"), "later mismatch was not reported");
        scene.Enter(true, 1f, false);
        Assert.That(scene.Marked, "lost rewrite did not retain MagicRevamp behavior");
        new Harmony(Foreign).UnpatchSelf();
        scene.Enter(true, 1f, false);
        Assert.That(scene.Marked && errors.Count == 1, "recovered IL silently re-enabled the lost rewrite");
    }

    private static void CleanState()
    {
        MagicRevampPortalPatch.Group.Reset();
        new Harmony(Foreign).UnpatchSelf();
        new Harmony(Fixture).UnpatchSelf();

        foreach (IntPtr pointer in pointers)
            Marshal.FreeHGlobal(pointer);

        pointers.Clear();
    }

    private sealed class Scene : IDisposable
    {
        private readonly Harmony hooks = new Harmony(Fixture);
        private readonly Player? previousPlayer = Player.m_localPlayer;

        private readonly object? previousGame = AccessTools
            .Field(typeof(Game), "<instance>k__BackingField")
            .GetValue(null);

        private readonly object? previousHelper = AccessTools
            .Field(typeof(ThreadingHelper), "<Instance>k__BackingField")
            .GetValue(null);

        private readonly object?[] previousSettings = new object?[2];
        private readonly FieldInfo[] settings;
        private readonly object portal;
        private readonly Collider collider;

        internal Scene(Assembly magicRevamp)
        {
            Type plugin = magicRevamp.GetType("MagicRevamp.Plugin", true)!;
            Type toggle = magicRevamp.GetType("MagicRevamp.Functions.Toggle", true)!;
            AccessTools
                .Field(typeof(ThreadingHelper), "<Instance>k__BackingField")
                .SetValue(null, Fake<ThreadingHelper>());
            Patch(typeof(ThreadingHelper), "StartSyncInvoke", nameof(Skip));

            var config = new ConfigFile(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/magic-portal.cfg"),
                false
            )
            {
                SaveOnConfigSet = false,
            };

            MethodInfo bind = typeof(ConfigFile)
                .GetMethods()
                .Single(m =>
                    m.Name == "Bind"
                    && m.IsGenericMethodDefinition
                    && m.GetParameters().Length == 3
                    && m.GetParameters()[0].ParameterType == typeof(ConfigDefinition)
                );

            settings =
            [
                AccessTools.Field(plugin, "_enableWeightCheck"),
                AccessTools.Field(plugin, "_enableRestrictedItemCheck"),
            ];

            for (int i = 0; i < settings.Length; i++)
            {
                previousSettings[i] = settings[i].GetValue(null);
                settings[i]
                    .SetValue(
                        null,
                        bind.MakeGenericMethod(toggle)
                            .Invoke(
                                config,
                                [
                                    new ConfigDefinition("test", settings[i].Name),
                                    Enum.ToObject(toggle, 0),
                                    new ConfigDescription("fixture"),
                                ]
                            )
                    );
            }

            MethodInfo getPlayer = typeof(Component)
                .GetMethods()
                .Single(m => m.Name == "GetComponent" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0)
                .MakeGenericMethod(typeof(Player));

            hooks.Patch(getPlayer, prefix: Hook(nameof(GetPlayer)));
            Patch(typeof(Component), "get_transform", nameof(GetTransform));
            Patch(typeof(Transform), "get_rotation", nameof(GetRotation));
            Patch(typeof(Transform), "get_position", nameof(GetPosition));
            Patch(typeof(PlayerProfile), "GetCustomSpawnPoint", nameof(GetSpawn));
            Patch(typeof(ZNetView), "IsValid", nameof(IsValid));
            Patch(typeof(ZNetView), "IsOwner", nameof(IsOwner));
            Patch(typeof(ZNetView), "ClaimOwnership", nameof(Claim));
            Patch(typeof(ZNetView), "Destroy", nameof(Destroy));
            hooks.Patch(
                AccessTools.Method(typeof(ZNetView), "InvokeRPC", [typeof(string), typeof(object[])]),
                prefix: Hook(nameof(Route))
            );
            hooks.Patch(AccessTools.Method(typeof(Player), nameof(Player.TeleportTo)), postfix: Hook(nameof(Observe)));
            player = Fake<Player>();
            Player.m_localPlayer = player;
            AccessTools.Field(typeof(Character), "m_nview").SetValue(player, Fake<ZNetView>());
            transform = Fake<Transform>();
            Game game = Fake<Game>();
            AccessTools.Field(typeof(Game), "<instance>k__BackingField").SetValue(null, game);
            AccessTools
                .Field(typeof(Game), "m_playerProfile")
                .SetValue(game, FormatterServices.GetUninitializedObject(typeof(PlayerProfile)));
            portal = Fake(portalType);
            AccessTools.Field(portalType, "m_portalInstance").SetValue(portal, Fake<GameObject>());
            AccessTools.Field(portalType, "m_nview").SetValue(portal, Fake<ZNetView>());
            collider = Fake<Collider>();
        }

        internal bool Marked => (bool)AccessTools.Field(portalType, "m_teleported").GetValue(portal);

        internal void Enter(bool isOwner, float cooldown, bool marked, bool alreadyTeleporting = false)
        {
            owner = isOwner;
            calls = routed = claims = destroys = 0;
            teleportResult = false;
            AccessTools.Field(typeof(Player), "m_teleportCooldown").SetValue(player, cooldown);
            AccessTools.Field(typeof(Player), "m_teleporting").SetValue(player, alreadyTeleporting);
            AccessTools.Field(portalType, "m_teleported").SetValue(portal, marked);
            enter.Invoke(portal, [collider]);
        }

        internal void Exit() => AccessTools.Method(portalType, "OnTriggerExit").Invoke(portal, [collider]);

        private void Patch(Type type, string method, string prefix) =>
            hooks.Patch(AccessTools.Method(type, method), prefix: Hook(prefix));

        public void Dispose()
        {
            hooks.UnpatchSelf();

            for (int i = 0; i < settings.Length; i++)
                settings[i].SetValue(null, previousSettings[i]);

            Player.m_localPlayer = previousPlayer!;
            AccessTools.Field(typeof(Game), "<instance>k__BackingField").SetValue(null, previousGame);
            AccessTools.Field(typeof(ThreadingHelper), "<Instance>k__BackingField").SetValue(null, previousHelper);
        }
    }

    private static T Fake<T>()
        where T : Object => (T)Fake(typeof(T));

    private static Object Fake(Type type)
    {
        var value = (Object)FormatterServices.GetUninitializedObject(type);
        IntPtr pointer = Marshal.AllocHGlobal(sizeof(long));
        pointers.Add(pointer);
        Marshal.WriteInt32(pointer, pointers.Count);
        AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(value, pointer);
        return value;
    }

    private static HarmonyMethod Hook(string name, int priority = Priority.Normal) =>
        new HarmonyMethod(AccessTools.Method(typeof(MagicRevampPortalTests), name)) { priority = priority };

    private static bool Same(IList<CodeInstruction> a, IList<CodeInstruction> b) =>
        a.Count == b.Count
        && a.Zip(
                b,
                (x, y) =>
                    x.opcode == y.opcode
                    && Equals(x.operand, y.operand)
                    && x.labels.SequenceEqual(y.labels)
                    && x.blocks.SequenceEqual(y.blocks)
            )
            .All(v => v);

    private static bool Skip() => false;

    private static bool GetPlayer(ref Player __result)
    {
        __result = player;
        return false;
    }

    private static bool GetTransform(ref Transform __result)
    {
        __result = transform;
        return false;
    }

    private static bool GetRotation(ref Quaternion __result)
    {
        __result = Quaternion.identity;
        return false;
    }

    private static bool GetPosition(ref Vector3 __result)
    {
        __result = Vector3.zero;
        return false;
    }

    private static bool GetSpawn(ref Vector3 __result)
    {
        __result = new Vector3(10, 0, 10);
        return false;
    }

    private static bool IsValid(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool IsOwner(ref bool __result)
    {
        __result = owner;
        return false;
    }

    private static bool Claim()
    {
        claims++;
        return false;
    }

    private static bool Destroy()
    {
        destroys++;
        return false;
    }

    private static bool Route()
    {
        routed++;
        return false;
    }

    private static void Observe(bool __result)
    {
        calls++;
        teleportResult = __result;
    }

    private static void Noop() { }

    private static IEnumerable<CodeInstruction> InsertNop(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int call = code.FindIndex(i => i.Calls(teleport));
        if (call < 0)
            throw new InvalidOperationException("fixture teleport call missing");

        code.Insert(call + 1, new CodeInstruction(OpCodes.Nop));
        return code;
    }
}
