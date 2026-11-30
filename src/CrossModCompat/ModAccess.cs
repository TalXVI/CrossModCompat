using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace CrossModCompat
{
    // Dynamic delegates for touching other mods' private/internal types without paying reflection every call.
    // AccessTools.MethodDelegate wants exact parameter types, and FieldRefAccess<object, F> blows up on struct fields.
    // Everything validates up front and throws ArgumentException in Prepare instead of crashing mid-game.
    internal static class ModAccess
    {
        private enum Pass
        {
            Direct,
            Cast,
            Unbox,
            Box,
            OutUpcast,
        }

        internal static T Emit<T>(string name, Action<ILGenerator> body)
            where T : Delegate
        {
            MethodInfo invoke =
                typeof(T).GetMethod("Invoke")
                ?? throw new ArgumentException("T is a delegate without an Invoke method.", nameof(T));

            Type[] parameters = invoke.GetParameters().Select(p => p.ParameterType).ToArray();
            var method = new DynamicMethod(name, invoke.ReturnType, parameters, typeof(ModAccess), true);
            body(method.GetILGenerator());
            return (T)method.CreateDelegate(typeof(T));
        }

        // Delegate args match the method (receiver first for instance methods),
        // allowing object, enum, underlying, or subclass.
        // Returns and out params go the other way (supertype is fine, object boxes value types).
        internal static T Call<T>(MethodInfo method)
            where T : Delegate
        {
            Type declaring = method.DeclaringType ?? throw Mismatch(method, "has no declaring type");

            if (method.ContainsGenericParameters)
                throw Mismatch(method, "is an open generic method");

            if (!method.IsStatic && declaring.IsValueType)
                throw Mismatch(method, "is an instance method of a struct");

            MethodInfo invoke =
                typeof(T).GetMethod("Invoke")
                ?? throw new ArgumentException("T is a delegate without an Invoke method.", nameof(T));

            ParameterInfo[] parameters = method.GetParameters();
            Type[] sources = invoke.GetParameters().Select(p => p.ParameterType).ToArray();
            Type[] targets = parameters.Select(p => p.ParameterType).ToArray();
            bool[] outs = parameters.Select(p => p.IsOut).ToArray();
            if (!method.IsStatic)
            {
                targets = targets.Prepend(declaring).ToArray();
                outs = outs.Prepend(false).ToArray();
            }

            if (sources.Length != targets.Length)
                throw Mismatch(
                    method,
                    $"takes {targets.Length} arguments, but {typeof(T).Name} passes {sources.Length}"
                );

            Pass[] arguments = sources.Select((source, i) => Argument(method, source, targets[i], outs[i])).ToArray();
            Pass result = Result(method, method.ReturnType, invoke.ReturnType);

            return Emit<T>(
                "CMC_" + declaring.Name + "." + method.Name,
                il =>
                {
                    var widened = new List<(short Argument, LocalBuilder Value)>();
                    for (short i = 0; i < targets.Length; i++)
                    {
                        if (arguments[i] == Pass.OutUpcast)
                        {
                            LocalBuilder value = il.DeclareLocal(targets[i].GetElementType());
                            widened.Add((i, value));
                            il.Emit(OpCodes.Ldloca, value);
                            continue;
                        }

                        il.Emit(OpCodes.Ldarg, i);
                        Convert(il, arguments[i], targets[i]);
                    }

                    il.Emit(method.IsStatic ? OpCodes.Call : OpCodes.Callvirt, method);
                    Convert(il, result, method.ReturnType);

                    // Return value is still sitting on the stack
                    // while we copy the widened out locals back to the caller
                    foreach ((short argument, LocalBuilder value) in widened)
                    {
                        il.Emit(OpCodes.Ldarg, argument);
                        il.Emit(OpCodes.Ldloc, value);
                        il.Emit(OpCodes.Stind_Ref);
                    }

                    il.Emit(OpCodes.Ret);
                }
            );
        }

        // Same rules as Call for ctor args, just no by-ref params
        internal static T New<T>(ConstructorInfo constructor)
            where T : Delegate
        {
            Type declaring = constructor.DeclaringType ?? throw Mismatch(constructor, "has no declaring type");
            if (constructor.IsStatic || declaring.IsAbstract || declaring.ContainsGenericParameters)
                throw Mismatch(constructor, "can't create an instance");

            MethodInfo invoke =
                typeof(T).GetMethod("Invoke")
                ?? throw new ArgumentException("T is a delegate without an Invoke method.", nameof(T));

            Type[] sources = invoke.GetParameters().Select(p => p.ParameterType).ToArray();
            Type[] targets = constructor.GetParameters().Select(p => p.ParameterType).ToArray();
            if (sources.Length != targets.Length)
                throw Mismatch(
                    constructor,
                    $"takes {targets.Length} arguments, but {typeof(T).Name} passes {sources.Length}"
                );

            if (Array.Exists(targets, target => target.IsByRef))
                throw Mismatch(constructor, "has a by-ref parameter");

            Pass[] arguments = sources
                .Select((source, i) => Argument(constructor, source, targets[i], isOut: false))
                .ToArray();

            Pass result = Result(constructor, declaring, invoke.ReturnType);

            return Emit<T>(
                "CMC_new_" + declaring.Name,
                il =>
                {
                    for (short i = 0; i < targets.Length; i++)
                    {
                        il.Emit(OpCodes.Ldarg, i);
                        Convert(il, arguments[i], targets[i]);
                    }

                    il.Emit(OpCodes.Newobj, constructor);
                    Convert(il, result, declaring);
                    il.Emit(OpCodes.Ret);
                }
            );
        }

        // FieldRefAccess<object, F> blows up on struct fields,
        // and Unity's ancient Mono can't emit by-ref returns anyway.
        // Fuck it, just work on the boxed struct directly.
        internal static Func<object, F> BoxedGetter<F>(FieldInfo field)
        {
            Type declaring = StructField<F>(field);

            return Emit<Func<object, F>>(
                "CMC_get_" + declaring.Name + "." + field.Name,
                il =>
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Unbox, declaring);
                    il.Emit(OpCodes.Ldfld, field);
                    il.Emit(OpCodes.Ret);
                }
            );
        }

        internal static Action<object, F> BoxedSetter<F>(FieldInfo field)
        {
            Type declaring = StructField<F>(field);

            return Emit<Action<object, F>>(
                "CMC_set_" + declaring.Name + "." + field.Name,
                il =>
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Unbox, declaring);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Stfld, field);
                    il.Emit(OpCodes.Ret);
                }
            );
        }

        private static Type StructField<F>(FieldInfo field)
        {
            if (
                field.IsStatic
                || field.DeclaringType is not { IsValueType: true } declaring
                || field.FieldType != typeof(F)
            )
                throw new ArgumentException(
                    $"{field.DeclaringType?.FullName}.{field.Name} is not an instance {typeof(F).Name} field of a struct.",
                    nameof(field)
                );

            return declaring;
        }

        private static Pass Argument(MethodBase member, Type source, Type target, bool isOut)
        {
            Pass? pass = (source.IsByRef, target.IsByRef) switch
            {
                (true, true) => ByRefArgument(source.GetElementType(), target.GetElementType(), isOut),
                (false, false) => ValueArgument(source, target),
                _ => null,
            };

            return pass ?? throw Mismatch(member, $"takes {target.Name} where the delegate passes {source.Name}");
        }

        // Out flows back to the caller, so a supertype is fine
        private static Pass? ByRefArgument(Type source, Type target, bool isOut)
        {
            if (SameStorage(source, target))
                return Pass.Direct;

            return isOut && IsUpcast(target, source) ? Pass.OutUpcast : null;
        }

        private static Pass? ValueArgument(Type source, Type target)
        {
            if (SameStorage(source, target) || IsUpcast(source, target))
                return Pass.Direct;

            if (source != typeof(object))
                return null;

            if (IsReference(target))
                return Pass.Cast;

            return target.IsValueType ? Pass.Unbox : null;
        }

        private static Pass Result(MethodBase member, Type actual, Type returns)
        {
            if (SameStorage(actual, returns) || IsUpcast(actual, returns))
                return Pass.Direct;

            if (returns == typeof(object) && actual.IsValueType && actual != typeof(void))
                return Pass.Box;

            throw Mismatch(member, $"returns {actual.Name} where the delegate returns {returns.Name}");
        }

        // Enums have the exact same layout as their underlying type, no cast needed
        private static bool SameStorage(Type a, Type b) =>
            a == b || (a.IsEnum && Enum.GetUnderlyingType(a) == b) || (b.IsEnum && Enum.GetUnderlyingType(b) == a);

        private static bool IsUpcast(Type from, Type to) =>
            IsReference(from) && IsReference(to) && to.IsAssignableFrom(from);

        private static bool IsReference(Type type) => type.IsClass || type.IsInterface;

        private static void Convert(ILGenerator il, Pass pass, Type type)
        {
            switch (pass)
            {
                case Pass.Cast:
                    il.Emit(OpCodes.Castclass, type);
                    break;
                case Pass.Unbox:
                    il.Emit(OpCodes.Unbox_Any, type);
                    break;
                case Pass.Box:
                    il.Emit(OpCodes.Box, type);
                    break;
                case Pass.Direct:
                    break;
                case Pass.OutUpcast:
                    throw new InvalidOperationException("OutUpcast is handled directly by Call.");
            }
        }

        private static ArgumentException Mismatch(MethodBase member, string problem) =>
            new ArgumentException($"{member.DeclaringType?.FullName}.{member.Name} {problem}.", nameof(member));
    }
}
