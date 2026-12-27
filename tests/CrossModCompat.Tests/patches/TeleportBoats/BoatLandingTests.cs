using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;

[TestFixture]
[ClientOnly]
public sealed class BoatLandingTests
{
    [TearDown]
    public void TearDown() => BoatLandingPatch.Group.Reset();

    [Test]
    public void AsksForTheRealWaves()
    {
        string? path = Directory
            .GetFiles(
                Path.Combine(Program.Profile, "BepInEx/plugins"),
                "TeleportBoats.dll",
                SearchOption.AllDirectories
            )
            .SingleOrDefault();

        if (path == null)
            Assert.Ignore("TeleportBoats is not installed");

        var boats = Assembly.LoadFrom(path);
        BoatLandingPatch.Prepare(boats);
        BoatLandingPatch.Verify();
        Assert.That(BoatLandingPatch.Group.Enabled, "the group did not install");

        MethodBase search = AccessTools
            .GetDeclaredMethods(boats.GetType("TeleportBoats.BoatTransport", true))
            .Single(method => method.Name == "TryGetWaterSurfaceHeight" && method.GetParameters().Length == 4);

        List<CodeInstruction> code = PatchProcessor.GetCurrentInstructions(search);
        int ask = code.FindIndex(c => c.operand is MethodInfo { Name: "GetWaterSurface" });
        Assert.That((code[ask - 1].opcode, code[ask - 1].operand), Is.EqualTo((OpCodes.Ldc_R4, (object)1f)));
    }
}
