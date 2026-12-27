using System;
using System.IO;
using System.Linq;
using System.Reflection;
using CrossModCompat;
using HarmonyLib;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using NUnit.Framework;

[TestFixture]
[ClientOnly]
public sealed class VpoPlacementTests
{
    private const string Fixture = "CrossModCompat.Tests.VpoPlacement";
    private static readonly MethodInfo target = AccessTools.Method(typeof(Player), "UpdatePlacement");
    private static bool returns;

    [TearDown]
    public void TearDown()
    {
        VpoPlacementPatch.Group.Reset();
        new Harmony(Fixture).UnpatchSelf();
    }

    [Test]
    public void PlacementEndsAfterItsLastLoop()
    {
        string? path = Directory
            .GetFiles(
                Path.Combine(Program.Profile, "BepInEx/plugins"),
                "ValheimPerformanceOptimizations.dll",
                SearchOption.AllDirectories
            )
            .SingleOrDefault();

        if (path == null)
            Assert.Ignore("ValheimPerformanceOptimizations is not installed");

        var vpo = Assembly.LoadFrom(path);

        Type cache = AccessTools
            .GetTypesFromAssembly(vpo)
            .Single(type => type.Name == "CharacterTransformCacheTranspiler");

        new Harmony(Fixture).Patch(
            target,
            transpiler: new HarmonyMethod(AccessTools.Method(cache, "Transpiler")),
            ilmanipulator: new HarmonyMethod(typeof(VpoPlacementTests), nameof(Inspect))
        );
        VpoPlacementPatch.Prepare(vpo);
        VpoPlacementPatch.Verify();
        Assert.That(VpoPlacementPatch.Group.Enabled, "the group did not install");
        Assert.That(returns, "after its last loop the method runs on and hides the piece");
    }

    // Reads the finished method. The loop is over when MoveNext says no, and then it has to get to the return.
    private static void Inspect(ILContext il)
    {
        ExceptionHandler loop = il.Body.ExceptionHandlers.Single(handler =>
            handler.HandlerType == ExceptionHandlerType.Finally
        );

        Instruction next = loop.HandlerStart;
        while (!next.OpCode.Name.StartsWith("brtrue", StringComparison.Ordinal))
            next = next.Previous;

        next = next.Next;

        while (next.OpCode.FlowControl is FlowControl.Branch || next.OpCode == OpCodes.Nop)
            next = next.OpCode == OpCodes.Nop ? next.Next : Target(next);

        returns = next.OpCode == OpCodes.Ret;
    }

    private static Instruction Target(Instruction jump) =>
        jump.Operand is ILLabel label ? label.Target : (Instruction)jump.Operand;
}
