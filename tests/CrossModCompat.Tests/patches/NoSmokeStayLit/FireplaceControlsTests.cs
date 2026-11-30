using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

[TestFixture, ClientOnly]
public sealed class FireplaceControlsTests
{
    private const string Fixture = "CrossModCompat.Tests.NoSmokeStayLit";
    private static readonly List<IntPtr> pointers = [];
    private static ZNetView view = null!;
    private static GameObject gameObject = null!;

    private Assembly noSmoke = null!;
    private MethodInfo toggle = null!;
    private ZDOMan man = null!;
    private Fireplace fireplace = null!;
    private ZDO zdo = null!;
    private object previousMan = null!;
    private object previousNet = null!;
    private Player previousPlayer = null!;
    private FieldInfo helper = null!;
    private object previousHelper = null!;

    [SetUp]
    public void SetUp()
    {
        noSmoke = Assembly.LoadFrom(
            Directory
                .GetFiles(
                    Path.Combine(Program.Profile, "BepInEx/plugins"),
                    "NoSmokeStayLit.dll",
                    SearchOption.AllDirectories
                )
                .Single()
        );

        Type utils = noSmoke.GetType("NoSmokeStayLit.TastyUtils", true)!;
        toggle = AccessTools.Method(utils, "ToggleFireplaceMode");
        var fixture = new Harmony(Fixture);
        previousMan = AccessTools.Field(typeof(ZDOMan), "s_instance").GetValue(null);
        previousNet = AccessTools.Field(typeof(ZNet), "m_instance").GetValue(null);
        previousPlayer = Player.m_localPlayer;
        helper = AccessTools.Field(typeof(BepInEx.ThreadingHelper), "<Instance>k__BackingField");
        previousHelper = helper.GetValue(null);
        helper.SetValue(null, Fake<BepInEx.ThreadingHelper>());
        fixture.Patch(
            AccessTools.Method(typeof(BepInEx.ThreadingHelper), "StartSyncInvoke"),
            prefix: Hook(nameof(Skip))
        );
        fixture.Patch(toggle, transpiler: Hook(nameof(ComponentLookup)));
        fixture.Patch(AccessTools.Method(typeof(Component), "get_gameObject"), prefix: Hook(nameof(GameObject)));
        fixture.Patch(AccessTools.Method(typeof(Object), "get_name"), prefix: Hook(nameof(Name)));
        fixture.Patch(AccessTools.Method(utils, "StationName"), prefix: Hook(nameof(Name)));
        fixture.Patch(AccessTools.Method(utils, "Notify"), prefix: Hook(nameof(Skip)));
        fixture.Patch(AccessTools.Method(typeof(ZDOMan), "SetDirtySector"), prefix: Hook(nameof(Skip)));
        fixture.Patch(AccessTools.Method(typeof(ZNet), "IsServer"), prefix: Hook(nameof(Client)));
        man = (ZDOMan)FormatterServices.GetUninitializedObject(typeof(ZDOMan));
        AccessTools.Field(typeof(ZDOMan), "s_instance").SetValue(null, man);
        AccessTools.Field(typeof(ZDOMan), "m_sessionID").SetValue(man, 100L);
        AccessTools.Field(typeof(ZDOMan), "m_clientChangeQueue").SetValue(man, new HashSet<ZDOID>());
        AccessTools.Field(typeof(ZNet), "m_instance").SetValue(null, Fake<ZNet>());
        AccessTools.Field(typeof(Player), "m_localPlayer").SetValue(null, null);

        var config = new ConfigFile(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/nosmoke-unsaved.cfg"),
            false
        )
        {
            SaveOnConfigSet = false,
        };

        AccessTools
            .Field(noSmoke.GetType("NoSmokeStayLit.Patches.Configs", true), "fe_piece_groundtorch_timer")
            .SetValue(null, config.Bind("Timed Torches", "Iron Torch On Timer", true));
        AccessTools
            .Field(noSmoke.GetType("NoSmokeStayLit.Patches.Configs", true), "fe_custom_instance_timer")
            .SetValue(null, config.Bind("Custom", "Custom Items on Timer", ""));
        gameObject = Fake<GameObject>();
        view = Fake<ZNetView>();
        fireplace = Fake<Fireplace>();
        zdo = (ZDO)FormatterServices.GetUninitializedObject(typeof(ZDO));
        zdo.m_uid = new ZDOID(100, 982001);
        AccessTools.Field(typeof(ZNetView), "m_zdo").SetValue(view, zdo);
        AccessTools.Field(typeof(Fireplace), "m_nview").SetValue(fireplace, view);
    }

    [TearDown]
    public void TearDown()
    {
        new Harmony(Fixture).UnpatchSelf();
        Program.ResetGroups();
        AccessTools.Field(typeof(ZDOMan), "s_instance").SetValue(null, previousMan);
        AccessTools.Field(typeof(ZNet), "m_instance").SetValue(null, previousNet);
        AccessTools.Field(typeof(Player), "m_localPlayer").SetValue(null, previousPlayer);
        helper?.SetValue(null, previousHelper);

        foreach (IntPtr pointer in pointers)
            Marshal.FreeHGlobal(pointer);

        pointers.Clear();
    }

    [Test]
    public void CyclesRemoteOwnedFireplaceAndPublishesMode()
    {
        using var _ = LogScope.Capture();

        CompatibilityInstaller.Install(
            guid => guid == "TastyChickenLegs.NoSmokeStayLit" ? noSmoke : null,
            _ => { },
            _ => { },
            _ => { }
        );

        CompatibilityInstaller.Verify();
        // ON -> TIMER -> OFF -> ON, losing ownership between each press
        zdo.Set("TT_toggleOn", 1);

        foreach (int expected in new[] { 2, 0, 1 })
        {
            zdo.SetOwner(200);
            uint revision = zdo.DataRevision;
            toggle.Invoke(null, [fireplace]);
            Assert.That(zdo.GetInt("TT_toggleOn") == expected, "remote-owned fireplace did not cycle to " + expected);
            Assert.That(
                zdo.GetOwner() == 100
                    && zdo.DataRevision > revision
                    && (
                        (HashSet<ZDOID>)AccessTools.Field(typeof(ZDOMan), "m_clientChangeQueue").GetValue(man)
                    ).Contains(zdo.m_uid),
                $"mode write must belong to the client and enter the game's outgoing change queue; "
                    + $"owner={zdo.GetOwner()}, revision={zdo.DataRevision}, previous={revision}, "
                    + $"server={ZNet.instance.IsServer()}"
            );
        }

        uint ownerRevision = zdo.OwnerRevision;
        toggle.Invoke(null, [fireplace]);
        Assert.That(
            zdo.GetInt("TT_toggleOn") == 2 && zdo.OwnerRevision == ownerRevision,
            "an already-owned fireplace cycles once without another ownership change"
        );
    }

    private static IEnumerable<CodeInstruction> ComponentLookup(IEnumerable<CodeInstruction> instructions)
    {
        foreach (CodeInstruction instruction in instructions)
        {
            if (
                instruction.operand is MethodInfo method
                && method.Name == "GetComponent"
                && method.IsGenericMethod
                && method.GetGenericArguments().Single() == typeof(ZNetView)
            )
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(FireplaceControlsTests), nameof(View));
            }

            yield return instruction;
        }
    }

    private static ZNetView View(Component _) => view;

    private static bool GameObject(ref GameObject __result)
    {
        __result = gameObject;
        return false;
    }

    private static bool Name(ref string __result)
    {
        __result = "piece_groundtorch(Clone)";
        return false;
    }

    private static bool Skip() => false;

    private static bool Client(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(FireplaceControlsTests), name));

    private static T Fake<T>()
        where T : Object
    {
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        IntPtr pointer = Marshal.AllocHGlobal(sizeof(long));
        pointers.Add(pointer);
        Marshal.WriteInt64(pointer, pointers.Count);
        AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(value, pointer);
        return value;
    }
}
