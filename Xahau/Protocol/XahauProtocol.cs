using System;
using System.IO;

using Xrpl.BinaryCodec;

namespace Xahau.Protocol;

/// <summary>
/// The protocol of Xahau: its definitions, read from the file embedded in this library, and the codec over them.
/// </summary>
/// <remarks>
/// The same numbers mean other things on the XRP Ledger, so bytes of one network must not be read or written with
/// the definitions of the other.
/// </remarks>
public static class XahauProtocol
{
    private static readonly Lazy<ProtocolDefinitions> LazyDefinitions =
        new(() => ProtocolDefinitions.Parse(DefinitionsJson, Rules));

    private static readonly Lazy<ProtocolCodec> LazyCodec = new(() => new ProtocolCodec(Definitions));

    /// <summary>The definitions of the <c>xahaud</c> release this version of the library was made for.</summary>
    public static ProtocolDefinitions Definitions => LazyDefinitions.Value;

    /// <summary>The binary format of Xahau.</summary>
    public static ProtocolCodec Codec => LazyCodec.Value;

    /// <summary>
    /// What no definitions file says: the native currency, and the UInt64 fields that <c>xahaud</c> marks
    /// <c>sMD_BaseTen</c> in <c>sfields.macro</c>. Xahau has no named permissions.
    /// </summary>
    internal static ProtocolRules Rules { get; } =
        new("XAH", new[] { "MaximumAmount", "OutstandingAmount", "MPTAmount" }, namedPermissions: false);

    internal static string DefinitionsJson => ReadResource("Xahau.Protocol.definitions.json");

    internal static string ReadResource(string name)
    {
        using Stream stream = typeof(XahauProtocol).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The resource '{name}' is not in the assembly.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
