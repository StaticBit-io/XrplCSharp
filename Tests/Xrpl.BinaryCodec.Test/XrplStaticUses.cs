using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Enums;
using Xrpl.BinaryCodec.Types;

namespace XrplTests.BinaryCodecLib
{
    /// <summary>
    /// Reads the IL of the given types and lists every place that uses something meaning the XRP Ledger: a member with
    /// <c>[XrplFacade]</c>, a static entry of the XRPL tables, the static native currency or its code, and a generic
    /// activation that can run such a constructor.
    /// </summary>
    /// <remarks>
    /// Tokens are resolved by the runtime, so calls into generic types and from another assembly are followed too.
    /// Members are named with their parameter types: an exception for one overload is none for another.
    /// </remarks>
    internal sealed class XrplStaticUses
    {
        private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
            | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        /// <summary>Types whose static fields are the XRP Ledger's tables and their entries.</summary>
        private static readonly HashSet<Type> TableTypes = new HashSet<Type>
        {
            typeof(Field), typeof(TransactionType), typeof(LedgerEntryType), typeof(EngineResult),
        };

        private static readonly HashSet<string> OtherStatics = new HashSet<string>
        {
            "Currency.Xrp", "StObject.BaseTenUint64Fields",
        };

        private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (OpCode)field.GetValue(null)!)
            .ToDictionary(code => code.Value);

        private readonly IReadOnlyList<MethodBase> _methods;

        public XrplStaticUses(IEnumerable<Type> types)
        {
            _methods = types
                .SelectMany(type => type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared)))
                .ToList();
        }

        /// <summary>One use: the method it is in, whether that method may, and what it uses.</summary>
        public sealed record Use(string Method, bool IsFacade, string Used);

        public IEnumerable<Use> Read()
        {
            foreach (MethodBase method in _methods)
            {
                foreach (string used in UsesIn(method))
                    yield return new Use(NameOf(method), IsFacade(method), used);
            }
        }

        /// <summary>The names of all members that carry the attribute, themselves or through their type.</summary>
        public ISet<string> Facades() => _methods.Where(IsFacade).Select(NameOf).ToHashSet();

        private static List<string> UsesIn(MethodBase method)
        {
            var uses = new List<string>();
            byte[] il = method.GetMethodBody()?.GetILAsByteArray();
            if (il == null)
                return uses;

            Type[] typeArguments = method.DeclaringType!.IsGenericType ? method.DeclaringType.GetGenericArguments() : null;
            Type[] methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
            int position = 0;
            while (position < il.Length)
            {
                byte first = il[position++];
                OpCode code = OpCodesByValue[first == 0xFE ? (short)(0xFE00 | il[position++]) : first];
                int operand = position;
                switch (code.OperandType)
                {
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar:
                        position += 1;
                        break;
                    case OperandType.InlineVar:
                        position += 2;
                        break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR:
                        position += 8;
                        break;
                    case OperandType.InlineSwitch:
                        position += 4 + 4 * BitConverter.ToInt32(il, operand);
                        break;
                    case OperandType.InlineString:
                        position += 4;
                        if (method.Module.ResolveString(BitConverter.ToInt32(il, operand)) == "XRP")
                            uses.Add("\"XRP\"");
                        break;
                    // InlineMethod covers calls, constructors and ldftn, which is how a delegate is made.
                    case OperandType.InlineMethod:
                    case OperandType.InlineField:
                    case OperandType.InlineTok:
                        position += 4;
                        MemberInfo member = method.Module.ResolveMember(BitConverter.ToInt32(il, operand), typeArguments, methodArguments);
                        uses.AddRange(UsedBy(code, member));
                        break;
                    default:
                        position += 4;
                        break;
                }
            }

            return uses;
        }

        private static IEnumerable<string> UsedBy(OpCode code, MemberInfo member)
        {
            if (member is MethodBase method)
            {
                if (IsFacade(method))
                    yield return NameOf(method);

                // This is also what "new T()" compiles to. Which type it makes is not known here, so none is allowed.
                if (method.DeclaringType == typeof(Activator))
                    yield return "Activator." + method.Name;

                foreach (Type made in MadeByGenericCode(method))
                    yield return $"{method.Name}<{made.Name}>";
            }

            // Storing is how the tables are filled; what matters is who reads them.
            if (member is FieldInfo { IsStatic: true } field && code != OpCodes.Stsfld)
            {
                string name = field.DeclaringType!.Name + "." + field.Name;
                if (TableTypes.Contains(field.DeclaringType) || OtherStatics.Contains(name))
                    yield return name;
            }
        }

        /// <summary>
        /// The type arguments that generic code asks to be able to construct and whose constructor is a facade.
        /// </summary>
        private static IEnumerable<Type> MadeByGenericCode(MethodBase method)
        {
            var arguments = new List<(Type Parameter, Type Argument)>();
            if (method is MethodInfo { IsGenericMethod: true } generic)
                arguments.AddRange(generic.GetGenericMethodDefinition().GetGenericArguments().Zip(generic.GetGenericArguments()));
            if (method.DeclaringType is { IsGenericType: true } type)
                arguments.AddRange(type.GetGenericTypeDefinition().GetGenericArguments().Zip(type.GetGenericArguments()));

            return arguments
                .Where(pair => pair.Parameter.GenericParameterAttributes.HasFlag(GenericParameterAttributes.DefaultConstructorConstraint)
                    && !pair.Argument.IsGenericParameter
                    && pair.Argument.GetConstructor(Type.EmptyTypes) is ConstructorInfo constructor
                    && IsFacade(constructor))
                .Select(pair => pair.Argument);
        }

        private static string NameOf(MethodBase method)
            => $"{method.DeclaringType!.Name}.{method.Name}({string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name))})";

        private static bool IsFacade(MethodBase method)
        {
            if (IsMarked(method) || IsMadeFromFacade(method))
                return true;

            for (Type type = method.DeclaringType; type != null; type = type.DeclaringType)
            {
                if (IsMarked(type))
                    return true;
            }

            return false;
        }

        private static bool IsMarked(MemberInfo member) => member.IsDefined(typeof(XrplFacadeAttribute), inherit: false);

        /// <summary>
        /// Whether the compiler made this method, a lambda or a state machine, from a facade. Its name keeps only the
        /// name of the source method, so every overload of that name has to be a facade.
        /// </summary>
        private static bool IsMadeFromFacade(MethodBase method)
        {
            string source = SourceName(method.Name);
            Type type = method.DeclaringType;
            while (type!.Name.StartsWith('<') && type.DeclaringType != null)
            {
                source ??= SourceName(type.Name);
                type = type.DeclaringType;
            }

            if (source == null)
                return false;

            List<MethodBase> overloads = type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared))
                .Where(candidate => candidate.Name == source)
                .ToList();
            return overloads.Count > 0 && overloads.All(IsMarked);
        }

        // "<FromJson>b__0" and "<FromJson>d__1" come from FromJson; "<>c" says nothing.
        private static string SourceName(string name)
        {
            int end = name.StartsWith('<') ? name.IndexOf('>') : -1;
            return end > 1 ? name.Substring(1, end - 1) : null;
        }
    }

    /// <summary>Uses that <see cref="XrplStaticUses"/> has to find. They are read and never run.</summary>
    internal static class XrplStaticUseSamples
    {
        public static StObject Call() => StObject.FromHex("");

        public static Func<string, StObject> MakeDelegate() => StObject.FromHex;

        public static Func<StObject> Lambda() => () => new StObject();

        public static object ReadTable() => TransactionType.Values;

        public static Field ReadEntry() => Field.Flags;

        public static Currency Convert(string code) => code;

        public static StObject Activate() => Activator.CreateInstance<StObject>();

        public static object ActivateByType(Type type) => Activator.CreateInstance(type);

        public static T Make<T>() where T : new() => new T();

        public static StObject MakeThroughMethod() => Make<StObject>();

        public static object MakeThroughType() => new Factory<Issue>();

        public static StObject Allowed(ProtocolDefinitions definitions) => StObject.FromHex("", definitions);

        internal sealed class Factory<T> where T : new()
        {
        }
    }
}
