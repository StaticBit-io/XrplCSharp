using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Enums;
using Xrpl.BinaryCodec.Types;

// Arguments: the case, and the path of the Xahau definitions. The case decides what this process touches first.
// Every encoded fixture is printed as "<network>:<hex>" and the sizes of the static tables as "sizes:<counts>"; the
// test that starts the process knows both.
//
// Each case is a method of its own that the JIT may not inline: compiling Main must not initialize a codec type.
internal static class Program
{
    private const string Account = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

    private const string XrplJson = "{\"TransactionType\":\"OfferCancel\",\"Account\":\"" + Account
        + "\",\"Sequence\":5,\"Flags\":1,\"OfferSequence\":3}";

    private static int Main(string[] args)
    {
        string mode = args[0];
        string xahauPath = args[1];

        switch (mode)
        {
            case "xrpl":
                XrplFirst();
                break;
            case "xahau":
                XahauFirst(xahauPath);
                break;
            case "flags":
                StaticFieldFirst();
                break;
            case "decode":
                DecodeFirst();
                break;
            case "parallel":
                ParallelFirst(xahauPath);
                break;
            case "caller":
                // Changes the tables, so their sizes say nothing.
                CallerFields.Run();
                return 0;
            default:
                throw new ArgumentException($"Unknown case '{mode}'.");
        }

        CheckTables();
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void XrplFirst()
    {
        Require(ProtocolDefinitions.Xrpl.TryGetField("Flags", out _), "Flags");
        PrintXrpl();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void XahauFirst(string xahauPath)
    {
        PrintXahau(ParseXahau(xahauPath));
        PrintXrpl();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StaticFieldFirst()
    {
        Field flags = Field.Flags;
        CheckWrapped(flags);
        PrintXrpl();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckWrapped(Field flags)
        => Require(ProtocolDefinitions.Xrpl.TryGetField("Flags", out Field wrapped) && ReferenceEquals(flags, wrapped), "Field.Flags");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DecodeFirst()
    {
        JsonNode decoded = XrplBinaryCodec.Decode(
            "1200082200000001240000000520190000000381" + "14B5F762798A53D543A014CAF8B297CFF8F2F937E8");
        Console.WriteLine("xrpl:" + XrplBinaryCodec.Encode(decoded));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ParallelFirst(string xahauPath)
    {
        const int Threads = 16;
        var errors = new List<Exception>();
        var workers = new Thread[Threads];
        using var barrier = new Barrier(Threads);
        for (int i = 0; i < Threads; i++)
        {
            bool isXahau = i % 2 == 0;
            workers[i] = new Thread(() =>
            {
                try
                {
                    barrier.SignalAndWait();
                    if (isXahau)
                        PrintXahau(ParseXahau(xahauPath));
                    else
                        XrplFirst();
                }
                catch (Exception e)
                {
                    lock (errors)
                        errors.Add(e);
                }
            });
            workers[i].Start();
        }

        foreach (Thread worker in workers)
            worker.Join();
        if (errors.Count > 0)
            throw new AggregateException(errors);
    }

    // One known entry of each table, and the sizes, so that a table seen before its initializer finished fails.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckTables()
    {
        ProtocolDefinitions xrpl = ProtocolDefinitions.Xrpl;
        Require(xrpl.TryGetField("OfferSequence", out _), "OfferSequence");
        Require(xrpl.TryGetTransactionType("Payment", out int _), "Payment");
        Require(xrpl.TryGetLedgerEntryType("AccountRoot", out int _), "AccountRoot");
        Require(xrpl.TryGetTransactionResult("tesSUCCESS", out int _), "tesSUCCESS");
        Console.WriteLine($"sizes:{Field.Values.Count()},{TransactionType.Values.Count()},"
            + $"{LedgerEntryType.Values.Count()},{EngineResult.Values.Count()}");
    }

    private static void Require(bool condition, string what)
    {
        if (!condition)
            throw new InvalidOperationException($"Lookup failed: {what}.");
    }

    private static ProtocolDefinitions ParseXahau(string path)
        => ProtocolDefinitions.Parse(File.ReadAllText(path), new ProtocolRules("XAH", Array.Empty<string>(), namedPermissions: false));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PrintXrpl() => Console.WriteLine("xrpl:" + XrplBinaryCodec.Encode(JsonNode.Parse(XrplJson)));

    // The codec has no entry point for a parsed set yet, so the object is assembled from its fields.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PrintXahau(ProtocolDefinitions xahau)
    {
        Require(xahau.TryGetTransactionType("URITokenMint", out int type), "URITokenMint");
        var transaction = new StObject();
        Add("TransactionType", new Uint16((ushort)type));
        Add("Flags", new Uint32(1u));
        Add("Sequence", new Uint32(5u));
        Add("URI", Blob.FromJson(JsonValue.Create("AABBCC")));
        Add("Account", AccountId.FromJson(JsonValue.Create(Account)));
        Console.WriteLine("xahau:" + Convert.ToHexString(transaction.ToBytes()));

        void Add(string name, ISerializedType value)
        {
            Require(xahau.TryGetField(name, out Field field), name);
            transaction.Fields[field] = value;
        }
    }
}
