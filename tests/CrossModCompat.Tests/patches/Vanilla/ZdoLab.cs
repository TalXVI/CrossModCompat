using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

// The part of the game's network that runs without a scene. Every fixture brings its own players
internal sealed class ZdoLab(string fixture) : IDisposable
{
    internal static readonly List<long> ToldToDrop = [];

    // What the game looked at to see if it's a portal, and where it was by then
    internal static readonly List<(ZDO What, Vector3 Where)> Listed = [];
    private static readonly int itemsVersion = "itemsVersion".GetStableHashCode();
    private static readonly MethodInfo receive = AccessTools.Method(typeof(ZDOMan), "RPC_ZDOData");

    private readonly Harmony harmony = new Harmony(fixture);
    private readonly SavedStatics statics = new();

    // What Now answers
    internal static float Clock { get; set; } = 1f;

    internal void Hook(MethodBase target, Delegate prefix) =>
        harmony.Patch(target, prefix: new HarmonyMethod(prefix.Method));

    internal void Replace(Type type, string name, object? value) => statics.Replace(type, name, value);

    public void Dispose()
    {
        harmony.UnpatchSelf();
        statics.Dispose();
    }

    internal static void Set(object target, string name, object? value) =>
        (
            AccessTools.Field(target.GetType(), name) ?? throw new MissingFieldException(target.GetType().Name, name)
        ).SetValue(target, value);

    internal static ZDO Known(
        ZDOMan man,
        ZDOID id,
        long owner,
        int ownerRevision,
        uint dataRevision,
        Vector3 position = default
    )
    {
        ZDO zdo = Fakes.Fake<ZDO>();
        zdo.m_uid = id;
        ZDOExtraData.Release(zdo, id);
        zdo.SetOwnerInternal(owner);
        Set(zdo, "m_position", position);
        zdo.OwnerRevision = (ushort)ownerRevision;
        zdo.DataRevision = dataRevision;
        ((Dictionary<ZDOID, ZDO>)AccessTools.Field(typeof(ZDOMan), "m_objectsByID").GetValue(man))[id] = zdo;
        return zdo;
    }

    // Written like ZDOMan.SendZDOs does it
    internal static void Receive(
        ZDOMan man,
        ZRpc sender,
        ZDO zdo,
        long owner,
        int ownerRevision,
        uint dataRevision,
        Vector3 position,
        ZPackage? contents = null
    )
    {
        var update = new ZPackage();
        update.Write(0);
        update.Write(zdo.m_uid);
        update.Write((ushort)ownerRevision);
        update.Write(dataRevision);
        update.Write(owner);
        update.Write(position);
        update.Write(contents ?? Nothing());
        update.Write(ZDOID.None);
        update.SetPos(0);
        receive.Invoke(man, [sender, update]);
    }

    internal static ZPackage Hold(long number, params byte[] items)
    {
        const int longs = 1 << 5;
        const int byteArrays = 1 << 7;
        var contents = new ZPackage();
        contents.Write((ushort)(longs | byteArrays));
        contents.Write(0);
        contents.WriteNumItems(1);
        contents.Write(itemsVersion);
        contents.Write(number);
        contents.WriteNumItems(1);
        contents.Write(ZDOVars.s_items);
        contents.Write(items);
        return contents;
    }

    private static ZPackage Nothing()
    {
        var contents = new ZPackage();
        contents.Write((ushort)0);
        contents.Write(0);
        return contents;
    }

    internal static bool Now(ref float __result)
    {
        __result = Clock;
        return false;
    }

    internal static bool Yes(ref bool __result)
    {
        __result = true;
        return false;
    }

    internal static bool No(ref bool __result)
    {
        __result = false;
        return false;
    }

    internal static bool Near(Vector3 point, Vector3 centerPosition, ref bool __result)
    {
        __result = Vector3.Distance(point, centerPosition) < 100f;
        return false;
    }

    internal static bool Tell(long targetPeerID, string methodName)
    {
        if (methodName == "DestroyZDO")
            ToldToDrop.Add(targetPeerID);

        return false;
    }

    internal static bool List(ZDO zdo)
    {
        Listed.Add((zdo, zdo.GetPosition()));
        return false;
    }

    internal static bool Skip() => false;
}
