using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace XrplTests.BinaryCodecLib
{
    /// <summary>
    /// Reads the IL of the codec and lists every place that uses something meaning the XRP Ledger: a member with
    /// <c>[XrplFacade]</c>, a static entry of the XRPL tables, the static native currency or its code.
    /// </summary>
    internal sealed class XrplStaticUses : IDisposable
    {
        private const string AttributeName = "XrplFacadeAttribute";

        /// <summary>Types whose static fields are the XRP Ledger's tables and their entries.</summary>
        private static readonly HashSet<string> TableTypes = new HashSet<string>
        {
            "Field", "TransactionType", "LedgerEntryType", "EngineResult",
        };

        private static readonly HashSet<string> OtherStatics = new HashSet<string>
        {
            "Currency.Xrp", "StObject.BaseTenUint64Fields",
        };

        private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (OpCode)field.GetValue(null)!)
            .ToDictionary(code => code.Value);

        private readonly PEReader _file;
        private readonly MetadataReader _metadata;

        public XrplStaticUses(Assembly assembly)
        {
            _file = new PEReader(File.OpenRead(assembly.Location));
            _metadata = _file.GetMetadataReader();
        }

        /// <summary>One use: the method it is in, whether that method may, and what it uses.</summary>
        public sealed record Use(string Method, bool IsFacade, string Used);

        public void Dispose() => _file.Dispose();

        public IEnumerable<Use> Read()
        {
            foreach (MethodDefinitionHandle handle in _metadata.MethodDefinitions)
            {
                MethodDefinition method = _metadata.GetMethodDefinition(handle);
                if (method.RelativeVirtualAddress == 0)
                    continue;

                foreach (string used in UsesIn(method))
                    yield return new Use(NameOf(handle), IsFacade(handle), used);
            }
        }

        /// <summary>The names of all members that carry the attribute, themselves or through their type.</summary>
        public ISet<string> Facades()
            => _metadata.MethodDefinitions.Where(IsFacade).Select(NameOf).ToHashSet();

        /// <summary>
        /// Facades in generic types: a call of one is a reference this reader does not follow, so there may be none.
        /// </summary>
        public IEnumerable<string> FacadesInGenericTypes()
            => _metadata.MethodDefinitions
                .Where(handle => IsFacade(handle)
                    && TypeOf(_metadata.GetMethodDefinition(handle)).GetGenericParameters().Count > 0)
                .Select(NameOf);

        private IEnumerable<string> UsesIn(MethodDefinition method)
        {
            var uses = new List<string>();
            BlobReader il = _file.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
            while (il.RemainingBytes > 0)
            {
                byte first = il.ReadByte();
                OpCode code = OpCodesByValue[first == 0xFE ? (short)(0xFE00 | il.ReadByte()) : first];
                switch (code.OperandType)
                {
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar:
                        il.ReadByte();
                        break;
                    case OperandType.InlineVar:
                        il.ReadInt16();
                        break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR:
                        il.ReadInt64();
                        break;
                    case OperandType.InlineSwitch:
                        int targets = il.ReadInt32();
                        il.Offset += targets * sizeof(int);
                        break;
                    case OperandType.InlineString:
                        string text = _metadata.GetUserString(MetadataTokens.UserStringHandle(il.ReadInt32() & 0xFFFFFF));
                        if (text == "XRP")
                            uses.Add("\"XRP\"");
                        break;
                    // InlineMethod covers calls, constructors and ldftn, which is how a delegate is made.
                    case OperandType.InlineMethod:
                    case OperandType.InlineField:
                    case OperandType.InlineTok:
                        if (UsedBy(code, MetadataTokens.EntityHandle(il.ReadInt32())) is string used)
                            uses.Add(used);
                        break;
                    default:
                        il.ReadInt32();
                        break;
                }
            }

            return uses;
        }

        private string UsedBy(OpCode code, EntityHandle operand)
        {
            if (operand.Kind == HandleKind.MethodSpecification)
                operand = _metadata.GetMethodSpecification((MethodSpecificationHandle)operand).Method;

            if (operand.Kind == HandleKind.MethodDefinition)
            {
                var method = (MethodDefinitionHandle)operand;
                return IsFacade(method) ? NameOf(method) : null;
            }

            // Storing is how the tables are filled; what matters is who reads them.
            if (operand.Kind != HandleKind.FieldDefinition || code == OpCodes.Stsfld)
                return null;

            FieldDefinition field = _metadata.GetFieldDefinition((FieldDefinitionHandle)operand);
            if ((field.Attributes & FieldAttributes.Static) == 0)
                return null;

            string type = _metadata.GetString(_metadata.GetTypeDefinition(field.GetDeclaringType()).Name);
            string name = type + "." + _metadata.GetString(field.Name);
            return TableTypes.Contains(type) || OtherStatics.Contains(name) ? name : null;
        }

        private TypeDefinition TypeOf(MethodDefinition method) => _metadata.GetTypeDefinition(method.GetDeclaringType());

        private string NameOf(MethodDefinitionHandle handle)
        {
            MethodDefinition method = _metadata.GetMethodDefinition(handle);
            return _metadata.GetString(TypeOf(method).Name) + "." + _metadata.GetString(method.Name);
        }

        private bool IsFacade(MethodDefinitionHandle handle)
        {
            MethodDefinition method = _metadata.GetMethodDefinition(handle);
            return HasAttribute(method.GetCustomAttributes())
                || IsFacadeType(method.GetDeclaringType())
                || IsMadeFromFacade(method);
        }

        private bool IsFacadeType(TypeDefinitionHandle handle)
        {
            for (; !handle.IsNil; handle = _metadata.GetTypeDefinition(handle).GetDeclaringType())
            {
                if (HasAttribute(_metadata.GetTypeDefinition(handle).GetCustomAttributes()))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Whether the compiler made this method, a lambda or a state machine, from a facade. Its name keeps only the
        /// name of the source method, so every overload of that name has to be a facade.
        /// </summary>
        private bool IsMadeFromFacade(MethodDefinition method)
        {
            string source = SourceName(_metadata.GetString(method.Name));
            TypeDefinition type = TypeOf(method);
            while (_metadata.GetString(type.Name).StartsWith('<') && !type.GetDeclaringType().IsNil)
            {
                source ??= SourceName(_metadata.GetString(type.Name));
                type = _metadata.GetTypeDefinition(type.GetDeclaringType());
            }

            if (source == null)
                return false;

            List<MethodDefinition> overloads = type.GetMethods()
                .Select(_metadata.GetMethodDefinition)
                .Where(candidate => _metadata.GetString(candidate.Name) == source)
                .ToList();
            return overloads.Count > 0 && overloads.All(candidate => HasAttribute(candidate.GetCustomAttributes()));
        }

        // "<FromJson>b__0" and "<FromJson>d__1" come from FromJson; "<>c" says nothing.
        private static string SourceName(string name)
        {
            int end = name.StartsWith('<') ? name.IndexOf('>') : -1;
            return end > 1 ? name.Substring(1, end - 1) : null;
        }

        private bool HasAttribute(CustomAttributeHandleCollection attributes)
            => attributes.Any(handle =>
            {
                EntityHandle constructor = _metadata.GetCustomAttribute(handle).Constructor;
                return constructor.Kind == HandleKind.MethodDefinition
                    && _metadata.GetString(TypeOf(_metadata.GetMethodDefinition((MethodDefinitionHandle)constructor)).Name) == AttributeName;
            });
    }
}
