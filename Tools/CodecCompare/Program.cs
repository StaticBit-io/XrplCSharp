// Runs one build of the codec over a corpus and writes what came out, so that two builds can be compared as files.
//   CodecCompare run <corpus.jsonl> <results.tsv> <messages.tsv>
//   CodecCompare bench <corpus.jsonl> <times.tsv>
// corpus.py makes the corpus and compares the files. It is not part of the solution. Each build under test is made
// from its own copy of this folder outside the repository, so that the builds share no obj:
//   python3 corpus.py fetch network.jsonl
//   python3 corpus.py build <repository> network.jsonl out
//   dotnet build <copy> -c Release -o bin/published -p:PublishedXrpl=<version on nuget.org>
//   dotnet build <copy> -c Release -o bin/new -p:CodecRoot=<checkout>
//   dotnet bin/<build>/CodecCompare.dll run out/corpus.jsonl <build>.tsv <build>.messages.tsv
//   python3 corpus.py compare out/corpus.jsonl published.tsv new.tsv
// Times: run "bench out/bench.jsonl <file>" of each build in turns, several times, and give corpus.py times the files.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Types;
using Xrpl.Client.Json;
using Xrpl.Models.Transactions;
using Xrpl.Utils.Hashes;
using Xrpl.Wallet;

using CodecCurrency = Xrpl.BinaryCodec.Types.Currency;

internal static class Program
{
    private const string SigningAccount = "rJZdUusLDtY9NEsGea7ijqhVrXv98rYBYN";

    private static readonly XrplWallet Ed = XrplWallet.FromSeed("sEdVJXQmtqNy1pp8uMqsqgxMGL9QdzP");
    private static readonly XrplWallet Secp = XrplWallet.FromSeed("snoPBrXtMeMyMHUVTgbuqAfg1SUTb");

    private static StreamWriter _results;
    private static StreamWriter _messages;

    private static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        foreach (Type type in new[] { typeof(XrplBinaryCodec), typeof(XrplWallet) })
        {
            // Says which build is under test: the published assembly and one built here differ in size.
            Console.WriteLine($"{type.Assembly.Location}: {new FileInfo(type.Assembly.Location).Length} bytes");
        }

        if (args[0] == "bench")
        {
            Bench(args[1], args[2]);
            return 0;
        }

        using (_results = new StreamWriter(args[2]) { NewLine = "\n" })
        using (_messages = new StreamWriter(args[3]) { NewLine = "\n" })
        {
            foreach (string line in File.ReadLines(args[1]))
            {
                JsonObject item = JsonNode.Parse(line)!.AsObject();
                string id = item["id"]!.GetValue<string>();
                JsonNode value = item["v"];
                switch (item["kind"]!.GetValue<string>())
                {
                    case "json":
                        Json(id, value!);
                        break;
                    case "hex":
                        Hex(id, value!.GetValue<string>());
                        break;
                    case "text":
                        Text(id, value!.GetValue<string>());
                        break;
                }
            }
        }

        return 0;
    }

    private static void Op(string id, string operation, Func<string> run)
    {
        string result;
        try
        {
            result = run() ?? "<null>";
        }
        catch (Exception error)
        {
            result = "throws " + error.GetType().FullName;
            _messages.WriteLine($"{id}\t{operation}\t{Escape(error.Message)}");
        }

        _results.WriteLine($"{id}\t{operation}\t{Escape(result)}");
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n");

    private static string Signed(SignatureResult result) => result.TxBlob + " " + result.Hash;

    private static object Plain(JsonNode node)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonObject map:
                return map.ToDictionary(pair => pair.Key, pair => Plain(pair.Value));
            case JsonArray list:
                return list.Select(Plain).ToList();
            default:
                JsonElement element = node.GetValue<JsonElement>();
                return element.ValueKind switch
                {
                    JsonValueKind.String => element.GetString(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Number when element.TryGetUInt32(out uint small) => small,
                    JsonValueKind.Number when element.TryGetInt64(out long whole) => whole,
                    JsonValueKind.Number when element.TryGetDecimal(out decimal exact) => exact,
                    _ => element.GetDouble(),
                };
        }
    }

    private static void Json(string id, JsonNode json)
    {
        string text = json.ToJsonString();
        string encoded = null;
        Op(id, "encode", () => encoded = XrplBinaryCodec.Encode(json.DeepClone()));
        Op(id, "encodeObject", () => XrplBinaryCodec.Encode((object)JsonSerializer.Deserialize<Dictionary<string, object>>(text)));
        Op(id, "signing", () => XrplBinaryCodec.EncodeForSigning(json.DeepClone()));
        Op(id, "multiSigning", () => XrplBinaryCodec.EncodeForMultiSigning(json.DeepClone(), SigningAccount));
        Op(id, "claim", () => XrplBinaryCodec.EncodeForSigningClaim(json.DeepClone()));
        Op(id, "batch", () => Convert.ToHexString(XrplBinaryCodec.EncodeForSigningBatch(
            json["account"]?.GetValue<string>(),
            json["sequence"]?.GetValue<uint>() ?? 0,
            json["flags"]?.GetValue<uint>() ?? 0,
            json["txIDs"]?.AsArray().Select(txId => txId!.GetValue<string>()).ToList())));
        Op(id, "stObject", () => Convert.ToHexString(StObject.FromJson(json.DeepClone()).ToBytes()));
        Op(id, "stObjectStrict", () => Convert.ToHexString(StObject.FromJsonStrict(json.DeepClone()).ToBytes()));
        Op(id, "hashJson", () => HashLedger.HashSignedTx(json.DeepClone()));
        if (encoded != null)
        {
            Op(id, "decode", () => XrplBinaryCodec.Decode(encoded).ToJsonString());
            Op(id, "hashTx", () => encoded.HashTx());
        }

        if (json is not JsonObject tx || !tx.ContainsKey("TransactionType"))
        {
            return;
        }

        Dictionary<string, object> Copy() => (Dictionary<string, object>)Plain(JsonNode.Parse(text));
        string signed = null;
        Op(id, "signEd", () => Signed(Ed.Sign(Copy())));
        Op(id, "signSecp", () =>
        {
            SignatureResult result = Secp.Sign(Copy());
            signed = result.TxBlob;
            return Signed(result);
        });
        Op(id, "signElements", () => Signed(Ed.Sign(JsonSerializer.Deserialize<Dictionary<string, object>>(text))));
        Op(id, "multisignEd", () => Signed(Ed.Sign(Copy(), multisign: true)));
        Op(id, "multisignSecp", () => Signed(Secp.Sign(Copy(), multisign: false, signingFor: SigningAccount)));
        Op(id, "signTyped", () => Signed(Ed.Sign(JsonSerializer.Deserialize<ITransactionRequest>(text, XrplJsonOptions.Default))));
        if (signed != null)
        {
            Op(id, "verify", () => Secp.VerifyTransaction(signed).ToString());
            Op(id, "hashSigned", () => HashLedger.HashSignedTx(signed));
        }

        if (tx["TransactionType"] is JsonValue kind && kind.ToString() == "Batch")
        {
            Op(id, "batchPart", () => Signed(Ed.SignAsBatchPart(Copy(), multisign: false, signingFor: null)));
            Op(id, "batchPartMulti", () => Signed(Secp.SignAsBatchPart(Copy(), multisign: true, signingFor: SigningAccount)));
        }

        if (tx.ContainsKey("TxnSignature") || tx.ContainsKey("SigningPubKey"))
        {
            Op(id, "loanCounterparty", () => Signed(Secp.SignAsLoanCounterparty(Copy())));
            Op(id, "sponsor", () => Signed(Ed.SignAsSponsor(Copy())));
        }
    }

    private static void Hex(string id, string hex)
    {
        JsonNode decoded = null;
        Op(id, "decode", () => (decoded = XrplBinaryCodec.Decode(hex)).ToJsonString());
        if (decoded != null)
        {
            Op(id, "reencode", () => XrplBinaryCodec.Encode(decoded));
        }

        Op(id, "stObjectHex", () =>
        {
            StObject parsed = StObject.FromHex(hex);
            return Convert.ToHexString(parsed.ToBytes()) + " " + Convert.ToHexString(parsed.SigningData());
        });
        Op(id, "hashTx", () => hex.HashTx());
        Op(id, "hashSigned", () => HashLedger.HashSignedTx(hex));
        Op(id, "verifyEd", () => Ed.VerifyTransaction(hex).ToString());
    }

    private static string Keys(XrplWallet wallet) =>
        $"{wallet.ClassicAddress} {wallet.PublicKey} {wallet.PrivateKey} {wallet.Seed} {wallet.GetXAddress(7)} {wallet.GetXAddress(0, isTestnet: true)}";

    private static void Text(string id, string text)
    {
        Op(id, "currency", () =>
        {
            CodecCurrency currency = CodecCurrency.FromString(text);
            return $"{Convert.ToHexString(currency.Buffer)} {currency} {currency.IsoCode} {currency.IsNative}";
        });
        Op(id, "walletSeed", () => Keys(XrplWallet.FromSeed(text)));
        Op(id, "walletSecret", () => Keys(XrplWallet.FromSecretString(text)));
        Op(id, "walletMnemonic", () => Keys(XrplWallet.FromMnemonic(text)));
        Op(id, "walletNumbers", () => Keys(XrplWallet.FromXummNumbers(text.Split(' '))));
        Op(id, "walletEntropy", () => Keys(XrplWallet.FromEntropy(Convert.FromHexString(text))));
        Op(id, "walletEntropySecp", () => Keys(XrplWallet.FromEntropy(Convert.FromHexString(text), algorithm: "secp256k1")));
    }

    private static void Bench(string corpus, string output)
    {
        List<JsonObject> items = File.ReadLines(corpus).Select(line => JsonNode.Parse(line)!.AsObject()).ToList();
        List<JsonNode> json = items.Where(item => item["kind"]!.GetValue<string>() == "json" && Works(() =>
            {
                XrplBinaryCodec.Encode(item["v"]!.DeepClone());
                XrplBinaryCodec.EncodeForSigning(item["v"]!.DeepClone());
            }))
            .Select(item => item["v"]).ToList();
        List<string> hex = items.Where(item => item["kind"]!.GetValue<string>() == "hex" && Works(() => XrplBinaryCodec.Decode(item["v"]!.GetValue<string>())))
            .Select(item => item["v"]!.GetValue<string>()).ToList();
        List<Dictionary<string, object>> transactions = json.OfType<JsonObject>().Where(tx => tx.ContainsKey("TransactionType"))
            .Select(tx => (Dictionary<string, object>)Plain(tx))
            .Where(tx => Works(() => Ed.Sign(new Dictionary<string, object>(tx))))
            .Take(1000).ToList();

        using StreamWriter writer = new StreamWriter(output) { NewLine = "\n" };
        Measure(writer, "encode", json.Count, () => { foreach (JsonNode item in json) XrplBinaryCodec.Encode(item); });
        Measure(writer, "encodeForSigning", json.Count, () => { foreach (JsonNode item in json) XrplBinaryCodec.EncodeForSigning(item); });
        Measure(writer, "decode", hex.Count, () => { foreach (string item in hex) XrplBinaryCodec.Decode(item); });
        Measure(writer, "signEd25519", transactions.Count, () => { foreach (Dictionary<string, object> tx in transactions) Ed.Sign(new Dictionary<string, object>(tx)); });
    }

    private static bool Works(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void Measure(StreamWriter writer, string name, int count, Action pass)
    {
        // Tiered compilation replaces the first code of a method only after it has run for a while.
        Stopwatch warming = Stopwatch.StartNew();
        for (int i = 0; i < 5 || warming.Elapsed < TimeSpan.FromSeconds(3); i++)
        {
            pass();
        }

        List<double> times = new List<double>();
        List<long> allocations = new List<long>();
        for (int i = 0; i < 15; i++)
        {
            GC.Collect();
            long before = GC.GetAllocatedBytesForCurrentThread();
            Stopwatch watch = Stopwatch.StartNew();
            pass();
            watch.Stop();
            allocations.Add(GC.GetAllocatedBytesForCurrentThread() - before);
            times.Add(watch.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        allocations.Sort();
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name}\t{count}\t{times[times.Count / 2]:F3}\t{allocations[allocations.Count / 2]}"));
    }
}
