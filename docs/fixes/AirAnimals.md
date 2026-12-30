# AirAnimals

Covers AirAnimals 0.3.2 with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Custom drop ranges ignore the maximum value

Fix group: `Drops.AirAnimals`. Runs on clients and the server.

**What you see.** When you set a custom creature drop amount to a range such as `1-3`, AirAnimals uses the minimum (`1`) as the maximum too.

**What AirAnimals does.** AirAnimals bundles CreatureManager. In `CreatureManager.Creature+DropList+SerializedDrops(string reqs)`, each drop entry splits its amount field on `'-'` with `parts[1].Split('-')`. It parses the minimum from index `0` with `int.TryParse`, then parses the maximum when more than one element is present. Because the second `int.TryParse` reads index `0` again instead of index `1`, `Amount` always gets the minimum for both bounds.

**What CrossModCompat changes.** A transpiler targets the compiler-generated drop parser lambda `CreatureManager.Creature+DropList+SerializedDrops+<>c.<.ctor>b__3_2`. It confirms that the method makes two `int.TryParse(string, out int)` calls and that both load index `0` (`ldc.i4.0`, `ldelem.ref`). The transpiler then changes the second load to `ldc.i4.1` so the second call reads index `1` instead of index `0`.

**A fix in AirAnimals.** In `CreatureManager.Creature+DropList+SerializedDrops(string reqs)`, change the second `int.TryParse` call to read index `1` instead of index `0`.
