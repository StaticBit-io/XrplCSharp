using System;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;

namespace XahauXpopTool;

internal static class Program
{
    private const string Usage = """
        Makes proofs for Import (XPOPs) that only the local stand accepts. The keys are public test keys.

        Usage:
          create <transaction.json> <result> [--seed <seed>] [--expires <date>]
                          print a proof that the XRPL transaction is in a validated ledger with <result>, such
                          as tesSUCCESS. --seed signs the transaction first. --expires is the date of the
                          validator list, by default a year from now
          publisher-key   print the key for [import_vl_keys] in .ci-config/xahaud-validators.txt
        Use --seed only with throwaway seeds of the stand. The signed transaction is a real one of the XRP Ledger, and it
        is readable in the proof: if the account exists on XRPL mainnet, anybody can submit it there.
        Exit codes: 0 done, 2 error.
        """;

    private static int Main(string[] args)
    {
        try
        {
            if (args is ["publisher-key"])
            {
                Console.WriteLine(TestKeys.Publisher.Master.Id());
                return 0;
            }
            if (args is not ["create", string file, string result, .. string[] options] || options.Length % 2 != 0)
                return Fail(Usage);

            JsonObject transaction = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            DateTimeOffset expires = DateTimeOffset.UtcNow.AddYears(1);
            for (int i = 0; i < options.Length; i += 2)
            {
                if (options[i] == "--seed")
                    transaction = XpopBuilder.Sign(transaction, options[i + 1]);
                else if (options[i] == "--expires")
                    expires = DateTimeOffset.Parse(options[i + 1], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
                else
                    return Fail($"Unknown option '{options[i]}'.");
            }

            Console.WriteLine(XpopBuilder.Build(transaction, result, expires).ToJsonString());
            return 0;
        }
        catch (Exception exception)
        {
            return Fail($"failed: {exception.Message}");
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }
}
