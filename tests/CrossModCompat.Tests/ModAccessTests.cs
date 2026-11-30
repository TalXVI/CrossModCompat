using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;

[TestFixture]
public sealed class ModAccessTests
{
    private enum Mode
    {
        Off,
        On,
    }

    private enum Tiny : byte
    {
        Zero,
    }

    private sealed class Counter
    {
        internal int Total;

        internal int Add(int amount) => Total += amount;
    }

    internal sealed class Edit
    {
        internal readonly int Zone;
        internal readonly string Name;

        internal Edit(int zone, string name)
        {
            Zone = zone;
            Name = name;
        }

        internal Edit(ref int zone)
        {
            Zone = zone;
            Name = "";
        }
    }

    private struct Point
    {
        internal static readonly int Origin = 0;
        internal int X;

        internal readonly int Length() => X;
    }

    private delegate bool TryParseCall(string text, out int mode);

    private delegate void FillCall(int value);

    private delegate int FetchCall(out IList values);

    private delegate void SwapCall(ref IList values);

    [Test]
    public void EnumAsUnderlying()
    {
        Func<int, int> toggle = ModAccess.Call<Func<int, int>>(Method(nameof(Toggle)));
        Assert.That(
            toggle((int)Mode.Off) == (int)Mode.On && toggle((int)Mode.On) == (int)Mode.Off,
            "Toggle misread Mode."
        );
    }

    [Test]
    public void OutEnumAsUnderlying()
    {
        TryParseCall parse = ModAccess.Call<TryParseCall>(Method(nameof(TryParse)));
        Assert.That(
            parse("On", out int mode) && mode == (int)Mode.On,
            "TryParse did not write Mode through the out int."
        );
    }

    [Test]
    public void ObjectArguments()
    {
        Func<object, int> length = ModAccess.Call<Func<object, int>>(Method(nameof(Length)));
        Func<object, int> twice = ModAccess.Call<Func<object, int>>(Method(nameof(Twice)));
        Func<object> origin = ModAccess.Call<Func<object>>(Method(nameof(MakePoint)));

        Func<object, int, int> add = ModAccess.Call<Func<object, int, int>>(
            Method(typeof(Counter), nameof(Counter.Add))
        );

        var counter = new Counter();
        Assert.That(length("abc") == 3, "The object argument was not cast to string.");
        Assert.That(twice(4) == 8, "The object argument was not unboxed to int.");
        Assert.That(((Point)origin()).X == 1, "The Point result was not boxed.");
        Assert.That(add(counter, 2) == 2 && counter.Total == 2, "The receiver was not cast to Counter.");
    }

    [Test]
    public void OutUpcast()
    {
        FetchCall fetch = ModAccess.Call<FetchCall>(Method(nameof(Fetch)));
        Assert.That(fetch(out IList values) == 1 && values.Count == 1, "The List<int> did not reach the IList slot.");
    }

    [Test]
    public void NullReceiver()
    {
        Func<object?, int, int> add = ModAccess.Call<Func<object?, int, int>>(
            Method(typeof(Counter), nameof(Counter.Add))
        );

        try
        {
            add(null, 1);
        }
        catch (NullReferenceException)
        {
            return;
        }

        throw new InvalidOperationException("Counter.Add ran on a null receiver.");
    }

    [Test]
    public void CallRejectsMismatches()
    {
        Rejects<Func<int>>(Method(nameof(Twice)));
        Rejects<Func<string, int>>(Method(nameof(Twice)));
        Rejects<Func<int, string>>(Method(nameof(Twice)));
        Rejects<Func<int, int>>(Method(nameof(Shrink)));
        Rejects<FillCall>(Method(nameof(Fill)));
        Rejects<SwapCall>(Method(nameof(Swap)));
        Rejects<Func<object, int>>(Method(typeof(Point), nameof(Point.Length)));
        Rejects<Func<object, object>>(Method(nameof(Echo)));
    }

    [Test]
    public void NewBuildsInstance()
    {
        Func<int, string, object> create = ModAccess.New<Func<int, string, object>>(EditConstructor(typeof(string)));
        var edit = (Edit)create(3, "dust");
        Assert.That(edit.Zone == 3 && edit.Name == "dust", "The constructor arguments did not reach the new instance.");
    }

    [Test]
    public void NewRejectsMismatches()
    {
        RejectsConstructor<Func<int, object>>(EditConstructor(typeof(string)));
        RejectsConstructor<Func<int, int, object>>(EditConstructor(typeof(string)));
        RejectsConstructor<Func<int, string, string>>(EditConstructor(typeof(string)));
        RejectsConstructor<Func<object, object>>(EditConstructor());
    }

    private static ConstructorInfo EditConstructor(params Type[] after) =>
        AccessTools.DeclaredConstructor(
            typeof(Edit),
            after.Length == 0 ? [typeof(int).MakeByRefType()] : [typeof(int), .. after]
        );

    private static void RejectsConstructor<T>(ConstructorInfo constructor)
        where T : Delegate
    {
        try
        {
            ModAccess.New<T>(constructor);
        }
        catch (ArgumentException)
        {
            return;
        }

        throw new InvalidOperationException($"ModAccess.New bound {constructor} to {typeof(T).Name}.");
    }

    [Test]
    public void BoxedFieldReadsAndWrites()
    {
        FieldInfo x = Field(typeof(Point), nameof(Point.X));
        Func<object, int> get = ModAccess.BoxedGetter<int>(x);
        Action<object, int> set = ModAccess.BoxedSetter<int>(x);
        object boxed = Activator.CreateInstance(typeof(Point));
        set(boxed, 7);
        Assert.That(get(boxed) == 7 && ((Point)boxed).X == 7, "The write did not reach the boxed Point.");
    }

    [Test]
    public void BoxedFieldRejects()
    {
        RejectsField<int>(Field(typeof(Counter), nameof(Counter.Total)));
        RejectsField<int>(Field(typeof(Point), nameof(Point.Origin)));
        RejectsField<long>(Field(typeof(Point), nameof(Point.X)));
    }

    private static Mode Toggle(Mode mode) => mode == Mode.On ? Mode.Off : Mode.On;

    private static bool TryParse(string text, out Mode mode) => Enum.TryParse(text, out mode);

    private static Tiny Shrink(Tiny value) => value;

    private static int Length(string text) => text.Length;

    private static int Twice(int value) => value * 2;

    private static Point MakePoint() => new Point { X = 1 };

    private static void Fill(ref int value) => value = 1;

    private static int Fetch(out List<int> values)
    {
        values = [7];
        return values.Count;
    }

    private static void Swap(ref List<int> values) => values = [.. values];

    private static T Echo<T>(T value) => value;

    private static void Rejects<T>(MethodInfo method)
        where T : Delegate
    {
        try
        {
            ModAccess.Call<T>(method);
        }
        catch (ArgumentException)
        {
            return;
        }

        throw new InvalidOperationException($"ModAccess.Call bound {method.Name} to {typeof(T).Name}.");
    }

    private static void RejectsField<F>(FieldInfo field)
    {
        RejectsFieldBinding(() => ModAccess.BoxedGetter<F>(field), "BoxedGetter", field, typeof(F));
        RejectsFieldBinding(() => ModAccess.BoxedSetter<F>(field), "BoxedSetter", field, typeof(F));
    }

    private static void RejectsFieldBinding(Action bind, string api, FieldInfo field, Type type)
    {
        try
        {
            bind();
        }
        catch (ArgumentException)
        {
            return;
        }

        throw new InvalidOperationException($"ModAccess.{api} bound {field.Name} as {type.Name}.");
    }

    private static MethodInfo Method(string name) => Method(typeof(ModAccessTests), name);

    private static MethodInfo Method(Type type, string name) =>
        AccessTools.DeclaredMethod(type, name) ?? throw new MissingMethodException(type.Name, name);

    private static FieldInfo Field(Type type, string name) =>
        AccessTools.DeclaredField(type, name) ?? throw new MissingFieldException(type.Name, name);
}
