using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xahau.Models.Metadata;
using Xahau.Models.Transactions;

using Xrpl.AddressCodec;

namespace Xahau.Tests.Integration
{
    /// <summary>What a case reads of the ledger itself, beside what <see cref="QuoteStand"/> compares.</summary>
    internal static class QuoteLedger
    {
        /// <summary>
        /// The root of an account before and after a transaction that touched it. A field that did not change is in both.
        /// </summary>
        internal static (JsonElement Before, JsonElement After) Root(XahauTransactionResponse transaction, Party party)
        {
            AffectedNode node = transaction.Meta!.AffectedNodes!.Single(one => one.LedgerEntryTypeName == "AccountRoot"
                && one.FinalFields!.Json.GetProperty("Account").GetString() == party.Address);
            JsonElement after = node.FinalFields!.Json;
            JsonObject before = JsonNode.Parse(after.GetRawText())!.AsObject();
            if (node.PreviousFields is { } previous)
            {
                foreach (JsonProperty changed in previous.Json.EnumerateObject())
                    before[changed.Name] = JsonNode.Parse(changed.Value.GetRawText());
            }
            return (JsonSerializer.SerializeToElement(before), after);
        }

        /// <summary>The XAH of a root, in drops.</summary>
        internal static long BalanceIn(JsonElement root) => long.Parse(root.GetProperty("Balance").GetString()!);

        /// <summary>The number of objects that a root says its account owns.</summary>
        internal static uint OwnerCountIn(JsonElement root)
            => root.TryGetProperty("OwnerCount", out JsonElement count) ? count.GetUInt32() : 0;

        /// <summary>
        /// The name that the comparison gives a line: the low account first, which is the one with the smaller id.
        /// </summary>
        internal static string LineName(Party one, Party two, string currency = "USD")
        {
            string code = new string('0', 24) + RpcStand.Hex(currency) + new string('0', 10);
            Party[] ordered = new[] { one, two }
                .OrderBy(party => Convert.ToHexString(XrplCodec.DecodeAccountID(party.Address)), StringComparer.Ordinal)
                .ToArray();
            return $"line {ordered[0].Address} {ordered[1].Address} {code}";
        }
    }
}
