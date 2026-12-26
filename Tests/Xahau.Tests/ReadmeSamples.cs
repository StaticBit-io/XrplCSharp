// The C# blocks of the Xahau section of the README, so that CI compiles them. TestUReadme compares the two texts: change both.
using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Wallet;
using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary>Never run: the samples reach the public test network.</summary>
    internal static class ReadmeSamples
    {
        internal static async Task ReadAsync(string[] args)
        {
            await using XahauClient client = new("wss://xahau-test.net", XahauNetwork.Testnet);
            await client.Connect();

            string address = args[0];
            XahauResponse<AccountInfoResponse> info = await client.Request<AccountInfoResponse>(
                new AccountInfoRequest { Account = address, Ledger = XahauLedgerSpecifier.Validated });
            if (info.Result.AccountData!.Balance!.TryGetXah(out decimal xah))
                Console.WriteLine($"{xah} XAH");
        }

        internal static async Task PayAsync(string[] args)
        {
            const string record = "xahau-payment.pending.json";
            if (File.Exists(record))
            {
                Console.WriteLine($"An earlier payment is still open: {record}. Find out what became of it first.");
                return;
            }

            using LedgerKey key = LedgerKey.FromSeed(Environment.GetEnvironmentVariable("XAHAU_SEED")!);
            XahauWallet wallet = new(key, XahauNetwork.Testnet);
            await using XahauClient client = new("wss://xahau-test.net", XahauNetwork.Testnet);
            await client.Connect();

            Payment payment = new()
            {
                Account = wallet.Account,
                Destination = args[0],
                Amount = XahauAmount.Xah(1m),
            };

            bool recorded = false;
            XahauSubmitOptions options = XahauSubmitOptions.RecordWith(async (pending, stop) =>
            {
                // Nothing is sent before this step ends. CreateNew refuses to overwrite the record of an open payment.
                await using FileStream file = new(record, FileMode.CreateNew, FileAccess.Write);
                recorded = true;
                await JsonSerializer.SerializeAsync(file, pending, cancellationToken: stop);
                file.Flush(flushToDisk: true);
            });

            XahauTransactionOutcome outcome;
            try
            {
                outcome = await client.SubmitAndWait(payment, wallet, options);
            }
            catch (XahauSubmittedException error)
            {
                Console.WriteLine(error.Message);
                if (error is XahauOutcomeUnknownException unknown)
                {
                    // Unknown is not failed: it may still be applied. Store what the wait has learned, and do not pay again.
                    File.WriteAllText(record + ".new", JsonSerializer.Serialize(unknown.Pending));
                    File.Move(record + ".new", record, overwrite: true);
                }
                // A used Sequence can mean that a replacement has paid: the record stays until a person has looked.
                else if (error is not XahauTransactionExpiredException { SequenceWasUsed: true })
                    File.Delete(record);
                return;
            }
            catch (Exception error)
            {
                // Every other exception of SubmitAndWait says that this call submitted nothing.
                Console.WriteLine($"Nothing was sent: {error.Message}");
                if (recorded)
                    File.Delete(record);
                return;
            }

            Console.WriteLine($"{outcome.Outcome}: {outcome.Transaction.Result} in ledger {outcome.Transaction.LedgerIndex}");
            File.Delete(record);
        }

        internal static async Task ResumeAsync(XahauClient client, string record)
        {
            XahauPendingTransaction pending = JsonSerializer.Deserialize<XahauPendingTransaction>(File.ReadAllText(record))!;
            XahauTransactionOutcome later = await client.WaitForOutcome(pending);
        }
    }
}
