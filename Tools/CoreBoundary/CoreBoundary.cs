// Checks the boundary of Xrpl.Core on compiled metadata: no type that moves there may mention one
// that stays in Xrpl, in a signature, a method body or an attribute.
//
//   dotnet run Tools/CoreBoundary/CoreBoundary.cs -- <Xrpl.dll> <core-types.txt> [<other.dll> ...]
//
// core-types.txt has one full type name per line; '#' starts a comment. Nested types follow their
// declaring type. "Type !A !B" is a type that is split: everything in it moves but the members (or
// nested types) named after '!'. The references that a split leaves behind are listed too; they are
// what the contracts of the base class replace.
//
// Also lists the non-public members of moving types that the rest of the assembly, or one of the
// other assemblies, uses: the core gives InternalsVisibleTo to test projects only.
//
// A help, not a proof. It does not see: constants, which the compiler copies; attributes on
// parameters, return values and events; typeof in an attribute for names that do not begin with
// "Xrpl."; that a protected internal member is closed to staying code that does not derive from its
// type. Overloads are one member, so a public one hides an internal one. Types with a '!' never fail,
// their references are only listed.
//
// Exit code 1 when a type that moves whole mentions one that stays, or a type that is not split uses
// something non-public that moves.

#nullable disable

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: CoreBoundary <Xrpl.dll> <core-types.txt> [<other.dll> ...]");
    return 2;
}

Dictionary<string, HashSet<string>> moving = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
foreach (string raw in File.ReadLines(args[1]))
{
    string line = raw.Split('#')[0].Trim();
    if (line.Length == 0)
    {
        continue;
    }

    string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    moving.Add(parts[0], parts.Skip(1).Select(p => p.TrimStart('!')).ToHashSet(StringComparer.Ordinal));
}

AssemblyUses library = new AssemblyUses(args[0]);
List<string> unknown = moving.Keys.Where(name => !library.TopLevelTypes.Contains(name)).ToList();
foreach (string name in unknown)
{
    Console.WriteLine($"UNKNOWN   {name} is in the list and not in the assembly");
}

bool Moves(string type, string member)
{
    // A nested type is asked about by the name of the member it is, within its top-level type.
    (string top, string nested) = AssemblyUses.SplitNested(type);
    return moving.TryGetValue(top, out HashSet<string> stays) && !stays.Contains(Owner(nested, member));
}

// A closure class holds the bodies of several members, so there the method decides.
string Owner(string nested, string member) => nested is null || nested.StartsWith('<') ? member : nested;

string Show(string type, string member)
{
    (string top, string nested) = AssemblyUses.SplitNested(type);
    string owner = Owner(nested, member);
    return owner.Length == 0 ? type : $"{top}::{owner}";
}

int errors = unknown.Count;
SortedSet<string> lines = new SortedSet<string>(StringComparer.Ordinal);
foreach (Use use in library.Uses.Where(use => use.InSameAssembly))
{
    // Data of array and string literals; the compiler makes it again wherever the code goes.
    if (use.ToType.StartsWith("<", StringComparison.Ordinal))
    {
        continue;
    }

    bool fromMoves = Moves(use.FromType, use.FromMember);
    bool toMoves = Moves(use.ToType, use.ToMember);
    (string fromTop, _) = AssemblyUses.SplitNested(use.FromType);
    bool split = moving.TryGetValue(fromTop, out HashSet<string> stays) && stays.Count > 0;

    if (fromMoves && !toMoves)
    {
        lines.Add($"{(split ? "SPLIT    " : "ERROR    ")} {Show(use.FromType, use.FromMember)} mentions {Show(use.ToType, use.ToMember)}");
    }
    else if (!fromMoves && toMoves && !use.ToIsPublic)
    {
        lines.Add($"{(split ? "INTERNAL " : "ERROR    ")} {Show(use.FromType, use.FromMember)} uses non-public {Show(use.ToType, use.ToMember)}");
    }
}

errors += lines.Count(line => line.StartsWith("ERROR", StringComparison.Ordinal));
foreach (string line in lines)
{
    Console.WriteLine(line);
}

foreach (string path in args.Skip(2))
{
    SortedSet<string> internals = new SortedSet<string>(StringComparer.Ordinal);
    foreach (Use use in new AssemblyUses(path).Uses.Where(use => !use.InSameAssembly && Moves(use.ToType, use.ToMember)))
    {
        if (library.IsNonPublic(use.ToType, use.ToMember))
        {
            internals.Add($"{use.ToType}::{use.ToMember}");
        }
    }

    foreach (string member in internals)
    {
        Console.WriteLine($"TESTS     {Path.GetFileNameWithoutExtension(path)} uses non-public {member}");
    }
}

Console.WriteLine($"{moving.Count} types in the list, {errors} error(s)");
return errors == 0 ? 0 : 1;

internal sealed record Use(string FromType, string FromMember, string ToType, string ToMember, bool ToIsPublic, bool InSameAssembly);

/// <summary>Every reference from a member of an assembly to a type or a member, read from metadata and IL.</summary>
internal sealed class AssemblyUses
{
    private static readonly Dictionary<int, OperandType> Operands = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null))
        .ToDictionary(code => (int)(ushort)code.Value, code => code.OperandType);

    // Closures, iterators and state machines are named after the method they were made from.
    private static readonly Regex Generated = new Regex(@"^<(?<name>[^>]+)>", RegexOptions.CultureInvariant);

    private readonly MetadataReader _reader;
    private readonly PEReader _file;
    private readonly HashSet<string> _public = new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<string> _nonPublic = new HashSet<string>(StringComparer.Ordinal);

    public AssemblyUses(string path)
    {
        _file = new PEReader(new MemoryStream(File.ReadAllBytes(path)));
        _reader = _file.GetMetadataReader();
        foreach (TypeDefinitionHandle handle in _reader.TypeDefinitions)
        {
            Read(handle);
        }
    }

    public HashSet<string> TopLevelTypes { get; } = new HashSet<string>(StringComparer.Ordinal);

    public List<Use> Uses { get; } = new List<Use>();

    /// <summary>Whether no overload of the member is visible outside its assembly.</summary>
    public bool IsNonPublic(string type, string member) =>
        _nonPublic.Contains(type + "::" + member) && !_public.Contains(type + "::" + member);

    /// <summary>"A.B+C+D" is "A.B" and "C".</summary>
    public static (string Top, string Nested) SplitNested(string type)
    {
        string[] parts = type.Split('+');
        return (parts[0], parts.Length > 1 ? Owner(parts[1]) : null);
    }

    private static string Owner(string name)
    {
        Match match = Generated.Match(name);
        return Logical(match.Success ? match.Groups["name"].Value : name);
    }

    // An accessor belongs to its property or event, a backing field to its property.
    private static string Logical(string name)
    {
        foreach (string prefix in new[] { "get_", "set_", "add_", "remove_" })
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return name.Substring(prefix.Length);
            }
        }

        return name;
    }

    private void Read(TypeDefinitionHandle handle)
    {
        TypeDefinition type = _reader.GetTypeDefinition(handle);
        string name = NameOf(handle);
        if (name == "<Module>" || name.StartsWith("<PrivateImplementationDetails>", StringComparison.Ordinal))
        {
            return;
        }

        if (!type.IsNested)
        {
            TopLevelTypes.Add(name);
        }

        Collector collector = new Collector(this);
        collector.Add(type.BaseType);
        foreach (InterfaceImplementationHandle item in type.GetInterfaceImplementations())
        {
            collector.Add(_reader.GetInterfaceImplementation(item).Interface);
        }

        ReadGenerics(type.GetGenericParameters(), collector);
        ReadAttributes(type.GetCustomAttributes(), collector);
        Flush(name, "", collector);

        foreach (FieldDefinitionHandle item in type.GetFields())
        {
            FieldDefinition field = _reader.GetFieldDefinition(item);
            string member = Owner(_reader.GetString(field.Name));
            FieldAttributes access = field.Attributes & FieldAttributes.FieldAccessMask;
            if (access is not (FieldAttributes.Public or FieldAttributes.Family or FieldAttributes.FamORAssem))
            {
                _nonPublic.Add($"{name}::{member}");
            }

            field.DecodeSignature(collector, null);
            ReadAttributes(field.GetCustomAttributes(), collector);
            Flush(name, member, collector);
        }

        foreach (PropertyDefinitionHandle item in type.GetProperties())
        {
            PropertyDefinition property = _reader.GetPropertyDefinition(item);
            ReadAttributes(property.GetCustomAttributes(), collector);
            Flush(name, _reader.GetString(property.Name), collector);
        }

        foreach (MethodDefinitionHandle item in type.GetMethods())
        {
            MethodDefinition method = _reader.GetMethodDefinition(item);
            string member = Owner(_reader.GetString(method.Name));
            (IsPublic(method.Attributes) ? _public : _nonPublic).Add($"{name}::{member}");

            MethodSignature<object> signature = method.DecodeSignature(collector, null);
            ReadGenerics(method.GetGenericParameters(), collector);
            ReadAttributes(method.GetCustomAttributes(), collector);
            if (method.RelativeVirtualAddress != 0)
            {
                ReadBody(_file.GetMethodBody(method.RelativeVirtualAddress), collector);
            }

            Flush(name, member, collector);
        }
    }

    private static bool IsPublic(MethodAttributes attributes) =>
        (attributes & MethodAttributes.MemberAccessMask) is MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem;

    private void Flush(string type, string member, Collector collector)
    {
        foreach ((string toType, string toMember, bool isPublic, bool same) in collector.Take())
        {
            // Closures of a member are part of it.
            if (toType.StartsWith(SplitNested(type).Top + "+<", StringComparison.Ordinal))
            {
                continue;
            }

            Uses.Add(new Use(type, member, toType, toMember, isPublic, same));
        }
    }

    private void ReadGenerics(GenericParameterHandleCollection parameters, Collector collector)
    {
        foreach (GenericParameterHandle item in parameters)
        {
            foreach (GenericParameterConstraintHandle constraint in _reader.GetGenericParameter(item).GetConstraints())
            {
                collector.Add(_reader.GetGenericParameterConstraint(constraint).Type);
            }
        }
    }

    private void ReadAttributes(CustomAttributeHandleCollection attributes, Collector collector)
    {
        foreach (CustomAttributeHandle item in attributes)
        {
            CustomAttribute attribute = _reader.GetCustomAttribute(item);
            collector.Add(attribute.Constructor);

            // typeof(X) in an attribute is stored as the name of X.
            string value = System.Text.Encoding.UTF8.GetString(_reader.GetBlobBytes(attribute.Value));
            foreach (Match match in Regex.Matches(value, @"Xrpl\.[A-Za-z0-9_.+`]+"))
            {
                collector.AddNamed(match.Value);
            }
        }
    }

    private void ReadBody(MethodBodyBlock body, Collector collector)
    {
        if (!body.LocalSignature.IsNil)
        {
            _reader.GetStandaloneSignature(body.LocalSignature).DecodeLocalSignature(collector, null);
        }

        foreach (ExceptionRegion region in body.ExceptionRegions)
        {
            collector.Add(region.CatchType);
        }

        BlobReader il = body.GetILReader();
        while (il.RemainingBytes > 0)
        {
            int code = il.ReadByte();
            if (code == 0xFE)
            {
                code = 0xFE00 | il.ReadByte();
            }

            switch (Operands[code])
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
                    il.Offset += targets * 4;
                    break;
                case OperandType.InlineField:
                case OperandType.InlineMethod:
                case OperandType.InlineTok:
                case OperandType.InlineType:
                    collector.Add(MetadataTokens.EntityHandle(il.ReadInt32()));
                    break;
                default:
                    il.ReadInt32();
                    break;
            }
        }
    }

    private string NameOf(TypeDefinitionHandle handle)
    {
        TypeDefinition type = _reader.GetTypeDefinition(handle);
        string name = _reader.GetString(type.Name);
        if (type.IsNested)
        {
            return NameOf(type.GetDeclaringType()) + "+" + name;
        }

        string space = _reader.GetString(type.Namespace);
        return space.Length == 0 ? name : space + "." + name;
    }

    private string NameOf(TypeReferenceHandle handle)
    {
        TypeReference type = _reader.GetTypeReference(handle);
        string name = _reader.GetString(type.Name);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
        {
            return NameOf((TypeReferenceHandle)type.ResolutionScope) + "+" + name;
        }

        string space = _reader.GetString(type.Namespace);
        return space.Length == 0 ? name : space + "." + name;
    }

    private sealed class Collector : ISignatureTypeProvider<object, object>
    {
        private readonly AssemblyUses _owner;
        private HashSet<(string, string, bool, bool)> _found = new HashSet<(string, string, bool, bool)>();

        public Collector(AssemblyUses owner) => _owner = owner;

        public HashSet<(string, string, bool, bool)> Take()
        {
            HashSet<(string, string, bool, bool)> found = _found;
            _found = new HashSet<(string, string, bool, bool)>();
            return found;
        }

        public void AddNamed(string type) => _found.Add((type, "", true, true));

        public void Add(EntityHandle handle)
        {
            MetadataReader reader = _owner._reader;
            if (handle.IsNil)
            {
                return;
            }

            switch (handle.Kind)
            {
                case HandleKind.TypeDefinition:
                    GetTypeFromDefinition(reader, (TypeDefinitionHandle)handle, 0);
                    break;
                case HandleKind.TypeReference:
                    GetTypeFromReference(reader, (TypeReferenceHandle)handle, 0);
                    break;
                case HandleKind.TypeSpecification:
                    reader.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(this, null);
                    break;
                case HandleKind.FieldDefinition:
                    FieldDefinition field = reader.GetFieldDefinition((FieldDefinitionHandle)handle);
                    FieldAttributes access = field.Attributes & FieldAttributes.FieldAccessMask;
                    _found.Add((_owner.NameOf(field.GetDeclaringType()), Owner(reader.GetString(field.Name)),
                        access is FieldAttributes.Public or FieldAttributes.Family or FieldAttributes.FamORAssem, true));
                    break;
                case HandleKind.MethodDefinition:
                    MethodDefinition method = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
                    _found.Add((_owner.NameOf(method.GetDeclaringType()), Owner(reader.GetString(method.Name)), IsPublic(method.Attributes), true));
                    break;
                case HandleKind.MethodSpecification:
                    MethodSpecification generic = reader.GetMethodSpecification((MethodSpecificationHandle)handle);
                    generic.DecodeSignature(this, null);
                    Add(generic.Method);
                    break;
                case HandleKind.MemberReference:
                    MemberReference member = reader.GetMemberReference((MemberReferenceHandle)handle);
                    if (member.GetKind() == MemberReferenceKind.Field)
                    {
                        member.DecodeFieldSignature(this, null);
                    }
                    else
                    {
                        member.DecodeMethodSignature(this, null);
                    }

                    if (member.Parent.Kind == HandleKind.TypeReference)
                    {
                        _found.Add((_owner.NameOf((TypeReferenceHandle)member.Parent), Owner(reader.GetString(member.Name)), true, false));
                    }
                    else
                    {
                        Add(member.Parent);
                    }

                    break;
            }
        }

        public object GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            TypeAttributes access = reader.GetTypeDefinition(handle).Attributes & TypeAttributes.VisibilityMask;
            bool isPublic = access is TypeAttributes.Public or TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem;
            _found.Add((_owner.NameOf(handle), "", isPublic, true));
            return null;
        }

        public object GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            _found.Add((_owner.NameOf(handle), "", true, false));
            return null;
        }

        public object GetTypeFromSpecification(MetadataReader reader, object context, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, context);

        public object GetSZArrayType(object elementType) => null;
        public object GetArrayType(object elementType, ArrayShape shape) => null;
        public object GetByReferenceType(object elementType) => null;
        public object GetGenericInstantiation(object genericType, ImmutableArray<object> typeArguments) => null;
        public object GetPointerType(object elementType) => null;
        public object GetPrimitiveType(PrimitiveTypeCode typeCode) => null;
        public object GetFunctionPointerType(MethodSignature<object> signature) => null;
        public object GetGenericMethodParameter(object genericContext, int index) => null;
        public object GetGenericTypeParameter(object genericContext, int index) => null;
        public object GetModifiedType(object modifier, object unmodifiedType, bool isRequired) => null;
        public object GetPinnedType(object elementType) => null;
    }
}
