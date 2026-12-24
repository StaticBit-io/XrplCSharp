using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Enums;
using Xrpl.BinaryCodec.Types;

// Arguments: the case, and the path of the Xahau definitions. The case decides what this process touches first.
// Every encoded fixture is printed as "<network>:<hex>"; the test that starts the process knows the expected bytes.
const string Account = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
const string XrplJson = "{\"TransactionType\":\"OfferCancel\",\"Account\":\"" + Account
    + "\",\"Sequence\":5,\"Flags\":1,\"OfferSequence\":3}";

string mode = args[0];
string xahauPath = args[1];

switch (mode)
{
    case "xrpl":
        Require(ProtocolDefinitions.Xrpl.TryGetField("Flags", out _), "Flags");
        PrintXrpl();
        break;
    case "xahau":
        PrintXahau(ParseXahau());
        PrintXrpl();
        break;
    case "flags":
        Field flags = Field.Flags;
        Require(ProtocolDefinitions.Xrpl.TryGetField("Flags", out Field wrapped) && ReferenceEquals(flags, wrapped), "Field.Flags");
        PrintXrpl();
        break;
    case "decode":
        JsonNode decoded = XrplBinaryCodec.Decode(
            "1200082200000001240000000520190000000381" + "14B5F762798A53D543A014CAF8B297CFF8F2F937E8");
        Require(ProtocolDefinitions.Xrpl.TryGetField("OfferSequence", out _), "OfferSequence");
        Console.WriteLine("xrpl:" + XrplBinaryCodec.Encode(decoded));
        break;
    case "parallel":
        Parallel();
        break;
    default:
        throw new ArgumentException($"Unknown case '{mode}'.");
}

return 0;

static void Require(bool condition, string what)
{
    if (!condition)
        throw new InvalidOperationException($"Lookup failed: {what}.");
}

ProtocolDefinitions ParseXahau()
    => ProtocolDefinitions.Parse(File.ReadAllText(xahauPath), new ProtocolRules("XAH", Array.Empty<string>(), namedPermissions: false));

static void PrintXrpl() => Console.WriteLine("xrpl:" + XrplBinaryCodec.Encode(JsonNode.Parse(XrplJson)));

// The codec has no entry point for a parsed set yet, so the object is assembled from its fields.
static void PrintXahau(ProtocolDefinitions xahau)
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

void Parallel()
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
                    PrintXahau(ParseXahau());
                else
                {
                    Require(ProtocolDefinitions.Xrpl.TryGetField("Flags", out _), "Flags");
                    PrintXrpl();
                }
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
