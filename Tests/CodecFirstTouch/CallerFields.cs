using System;
using System.Text.Json.Nodes;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Enums;
using Xrpl.BinaryCodec.ShaMapTree;
using Xrpl.BinaryCodec.Types;

/// <summary>
/// What a caller does to the static tables: fields of its own, delegates of its own, and names or codes that take the
/// place of built-in ones. It stays that way until the process ends, so it needs a process of its own too.
/// </summary>
internal static class CallerFields
{
    private const string Id = "00000000000000000000000000000000000000000000000000000000000000AB";

    public static void Run()
    {
        // A field of one of the classes that read names keeps doing so under another name.
        var type = new TransactionTypeField("CallerType", 200);
        Print("type", () => BothWays("{\"CallerType\":\"OfferCreate\"}", tx => tx[type].Name));
        var entry = new LedgerEntryTypeField("CallerEntry", 201);
        Print("entry", () => BothWays("{\"CallerEntry\":\"AccountRoot\"}", tx => tx[entry].Name));
        var result = new EngineResultField("CallerResult", 200);
        Print("result", () => BothWays("{\"CallerResult\":\"tecCLAIM\"}", tx => tx[result].Name));

        // A reader that adds one and a writer that wants a letter show which delegate ran.
        FromJson fromJson = token => new Uint32(uint.Parse(token.GetValue<string>().Substring(1)));
        FromParser fromParser = (parser, _) => new Uint32(Uint32.FromParser(parser).Value + 1);
        new Uint32Field("CallerBoth", 200) { FromJson = fromJson, FromParser = fromParser };
        Print("both delegates", () => BothWays("{\"CallerBoth\":\"n5\"}"));

        // Reading the other property must not put the codec's own delegate back.
        var onlyJson = new Uint32Field("CallerJson", 201) { FromJson = fromJson };
        _ = onlyJson.FromParser;
        Print("only FromJson", () => BothWays("{\"CallerJson\":\"n5\"}"));
        var onlyParser = new Uint32Field("CallerParser", 202) { FromParser = fromParser };
        _ = onlyParser.FromJson;
        Print("only FromParser", () => BothWays("{\"CallerParser\":5}"));

        // The codec's own needs are met by the built-in fields, whatever took their names.
        _ = new Uint32Field("Flags", 203);
        Print("SetFlag", () => new StObject().SetFlag(1).SetFlag(4).ToHex());
        _ = new Hash256Field("hash", 200);
        Print("hash", () =>
        {
            TransactionResult read = StReader.FromHex(Id + "0522000000010522000000" + "02").ReadTransactionResult();
            return $"{read.Tx.ToHex()} {read.Hash()} {read.Tx.Has(Field.hash)}";
        });
        _ = new Hash256Field("index", 201);
        Print("index", () =>
        {
            LedgerEntry read = StReader.FromHex(Id + "052200000001").ReadLedgerEntry();
            return $"{read.Entry.ToHex()} {read.Index()} {read.Entry.Has(Field.index)}";
        });

        // Two fields with one code do not share what was chosen for the first of them.
        string first = Field.TransactionType.FromJson(JsonValue.Create("OfferCreate")).ToHex();
        var plain = new Uint16Field("CallerPlain", 2);
        Print("one code", () => $"{first} {plain.FromJson(JsonValue.Create(5)).GetType().Name} "
            + Field.TransactionType.FromJson(JsonValue.Create("OfferCreate")).GetType().Name);
    }

    private static string BothWays(string json, Func<StObject, string> read = null)
    {
        string hex = XrplBinaryCodec.Encode(JsonNode.Parse(json));
        string decoded = XrplBinaryCodec.Decode(hex).ToJsonString();
        return $"{hex} {decoded} {read?.Invoke(StObject.FromHex(hex))}".TrimEnd();
    }

    private static void Print(string name, Func<string> run)
    {
        string outcome;
        try
        {
            outcome = run();
        }
        catch (Exception e)
        {
            outcome = "throws " + e.GetType().Name;
        }
        Console.WriteLine($"{name}: {outcome}");
    }
}
