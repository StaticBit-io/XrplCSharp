using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Utils;

using Xrpl.Core;
using Xrpl.Tests;

namespace Xahau.Tests
{
    /// <summary>
    /// A scripted node with a chain of ledgers, and a client that is connected to it. Each question for the last validated
    /// ledger lets the network validate one more, so nothing here waits for time to pass.
    /// </summary>
    internal sealed class LedgerNode : IAsyncDisposable
    {
        internal const uint Before = 100;
        internal const uint NextSequence = 7;

        internal const string Metadata = "\"TransactionIndex\":0,\"AffectedNodes\":[]";

        private readonly ScriptedNode _node;
        private long _validated = Before;

        internal LedgerNode(XahauNetwork network, TransportOptions? options = null, uint validated = Before)
        {
            _validated = validated;
            _node = new ScriptedNode(AnswerAsync);
            options ??= new TransportOptions();
            options.UseCustomPing = false;
            options.ReconnectBaseDelay = TimeSpan.FromMilliseconds(5);
            options.ReconnectMaxDelay = TimeSpan.FromMilliseconds(20);
            Client = new XahauClient(_node.Url, network, options);
            Network = _ => network.Id;
        }

        internal XahauClient Client { get; }

        /// <summary>For a program that connects by itself.</summary>
        internal string Url => _node.Url;

        /// <summary>Whether the node answers no new connection, as one that is restarted does.</summary>
        internal volatile bool Away;

        /// <summary>The network of the node behind each connection, by the number of the connection.</summary>
        internal Func<int, uint> Network { get; set; }

        /// <summary>The next Sequence of the account in the validated ledger; null when there is no such account.</summary>
        internal uint? Sequence { get; set; } = NextSequence;

        /// <summary>The ledger in which another transaction uses that number; null for none.</summary>
        internal uint? UsedIn { get; set; }

        /// <summary>Whether the account has the ticket that is asked for.</summary>
        internal bool HasTicket { get; set; } = true;

        /// <summary>What <c>submit</c> answers, unless <see cref="OnSubmit"/> does it.</summary>
        internal string EngineResult { get; set; } = "tesSUCCESS";

        internal Func<NodeSession, NodeRequest, Task>? OnSubmit { get; set; }

        /// <summary>Called for every request but <c>server_info</c>. If it returns true, it has dealt with the request.</summary>
        internal Func<NodeSession, NodeRequest, Task<bool>>? Intercept { get; set; }

        /// <summary>The ledger in which the transaction is applied; null for none.</summary>
        internal uint? AppliedIn { get; set; }

        /// <summary>The result with which it is applied, and further members of the metadata.</summary>
        internal string FinalResult { get; set; } = "tesSUCCESS";
        internal string MoreMetadata { get; set; } = string.Empty;

        /// <summary>Whether <c>tx</c> finds what is applied. A node can lag behind its own ledgers.</summary>
        internal bool FindsTransactions { get; set; } = true;

        /// <summary>Whether <c>tx</c> answers with a transaction that is in no ledger, as the node that was given it does.</summary>
        internal bool HasItInTheCache { get; set; }

        /// <summary>What <c>ledger</c> answers for an index in place of the ledger; "" for lgrNotFound.</summary>
        internal Dictionary<uint, string> Ledgers { get; } = new();

        /// <summary>
        /// The further members of the error with which <c>transaction_entry</c> answers for the ledger with an index, in place of
        /// the usual ones; "" for lgrNotFound.
        /// </summary>
        internal Dictionary<uint, string> Entries { get; } = new();

        /// <summary>The network validates no ledger after this one.</summary>
        internal uint LastValidated { get; set; } = uint.MaxValue;

        internal string? Hash { get; set; }

        internal uint Validated => (uint)Interlocked.Read(ref _validated);

        /// <summary>Everything that arrived on any connection.</summary>
        internal IReadOnlyList<NodeRequest> Received
            => _node.Sessions.Items.SelectMany(session => session.Requests.Items).ToArray();

        internal IReadOnlyList<NodeSession> Sessions => _node.Sessions.Items;

        internal int Count(string command) => Received.Count(request => request.Command == command);

        internal JsonNode Sent(string command) => JsonNode.Parse(Received.Last(request => request.Command == command).Text)!;

        internal async Task<LedgerNode> ConnectAsync()
        {
            await Client.Connect().WaitAsync(Observed<int>.Limit);
            return this;
        }

        /// <summary>A later request on the same connection would have arrived after any other.</summary>
        internal async Task AssertNothingArrivedAsync(string? message = null)
        {
            await Client.Request<JsonNode>("ping").WaitAsync(Observed<int>.Limit);
            string[] commands = Received.Select(request => request.Command).Where(command => command != "ping").ToArray();
            Assert.AreEqual("server_info", string.Join(",", commands), message);
        }

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            _node.Dispose();
        }

        /// <summary>The hash of a ledger, which has its index in it.</summary>
        internal static string LedgerHash(uint index) => index.ToString("X8") + new string('A', 56);

        internal static string Ledger(uint index, params string[] transactions)
        {
            string list = string.Join(",", transactions.Select(hash => $"\"{hash}\""));
            string root = new(transactions.Length == 0 ? '0' : '1', 64);
            return $$"""
                {"ledger":{"closed":true,"ledger_index":{{index}},"ledger_hash":"{{LedgerHash(index)}}",
                 "parent_hash":"{{LedgerHash(index - 1)}}","transaction_hash":"{{root}}","transactions":[{{list}}]},
                 "ledger_hash":"{{LedgerHash(index)}}","ledger_index":{{index}},"validated":true}
                """;
        }

        /// <summary>What an answer says about the ledger it comes from.</summary>
        internal static string Source(uint index)
            => $"\"ledger_hash\":\"{LedgerHash(index)}\",\"ledger_index\":{index},\"validated\":true";

        /// <summary>The members with which the node answers for a ticket.</summary>
        internal static string Ticket(string account, uint number, string? id = null) => $$"""
            "index":"{{id ?? LedgerIds.Ticket(account, number)}}","node":{"LedgerEntryType":"Ticket","Account":"{{account}}",
            "TicketSequence":{{number}},"Flags":0,"OwnerNode":"0","PreviousTxnID":"{{new string('E', 64)}}","PreviousTxnLgrSeq":5}
            """;

        /// <summary>An error with further members beside it, as the node sends those of a ledger that it has found.</summary>
        internal static Task FailAsync(NodeSession session, NodeRequest request, string error, string members)
            => session.SendAsync($"{{\"id\":\"{request.Id}\",\"status\":\"error\",\"type\":\"response\",\"error\":\"{error}\",{members}}}");

        internal Task AnswerSubmitAsync(NodeSession session, NodeRequest request, string? hash = null) => session.AnswerAsync(
            request, $$$"""{"engine_result":"{{{EngineResult}}}","validated_ledger_index":{{{Validated}}},"tx_json":{"TransactionType":"Payment","hash":"{{{hash ?? Hash}}}"}}""");

        private async Task AnswerAsync(NodeSession session, NodeRequest request)
        {
            if (request.Command == "server_info")
            {
                if (Away)
                {
                    await session.FailAsync(request, "slowDown");
                    return;
                }
                await session.AnswerAsync(
                    request, $$"""{"info":{"network_id":{{Network(session.Index)}}},"native_currency_code":"XAH"}""");
                return;
            }
            if (Intercept is not null && await Intercept(session, request))
                return;

            JsonNode text = JsonNode.Parse(request.Text)!;
            switch (request.Command)
            {
                case "account_info" when text["ledger_index"]!.GetValue<string>() == "current":
                    await session.AnswerAsync(
                        request,
                        $$"""{"account_data":{"Account":"{{Asked(text)}}","Sequence":{{Sequence}}},"ledger_current_index":{{Validated + 2}},"queue_data":{"txn_count":0},"validated":false}""");
                    break;
                case "account_info" when Sequence is null:
                    await FailAsync(session, request, "actNotFound", $"\"account\":\"{Asked(text)}\",{Source(Validated)}");
                    break;
                case "account_info":
                    await session.AnswerAsync(
                        request,
                        $$"""{"account_data":{"Account":"{{Asked(text)}}","Sequence":{{Sequence + (UsedIn <= Validated ? 1 : 0)}}},{{Source(Validated)}}}""");
                    break;
                case "ledger_entry" when HasTicket:
                    await session.AnswerAsync(request, $"{{{Ticket(text["ticket"]!["account"]!.GetValue<string>(), text["ticket"]!["ticket_seq"]!.GetValue<uint>())},{Source(Validated)}}}");
                    break;
                case "ledger_entry":
                    await session.FailAsync(request, "entryNotFound");
                    break;
                case "transaction_entry":
                    await AnswerEntryAsync(session, request, text);
                    break;
                case "fee":
                    await session.AnswerAsync(request, """{"drops":{"base_fee":"10","open_ledger_fee":"10"},"fee_hooks_feeunits":"10"}""");
                    break;
                case "submit":
                    Hash ??= XahauBinary.TransactionHash(text["tx_blob"]!.GetValue<string>());
                    await (OnSubmit?.Invoke(session, request) ?? AnswerSubmitAsync(session, request));
                    break;
                case "tx":
                    await AnswerTransactionAsync(session, request, text["transaction"]!.GetValue<string>());
                    break;
                case "ledger" when text["ledger_index"] is JsonValue index && index.TryGetValue(out uint asked):
                    string answer = Ledgers.TryGetValue(asked, out string? given) ? given
                        : asked > Validated ? string.Empty
                        : AppliedIn == asked ? Ledger(asked, new string('B', 64), Hash!)
                        : asked % 2 == 0 ? Ledger(asked)
                        : Ledger(asked, new string('B', 64));
                    await (answer.Length == 0 ? session.FailAsync(request, "lgrNotFound") : session.AnswerAsync(request, answer));
                    break;
                case "ledger":
                    uint next = Validated < LastValidated ? Validated + 1 : Validated;
                    Interlocked.Exchange(ref _validated, next);
                    await session.AnswerAsync(request, Ledger(next));
                    break;
                default:
                    await session.AnswerAsync(request);
                    break;
            }
        }

        private static string Asked(JsonNode request) => request["account"]!.GetValue<string>();

        private Task AnswerEntryAsync(NodeSession session, NodeRequest request, JsonNode text)
        {
            // By the hash: an index can be another ledger on another node.
            uint index = Convert.ToUInt32(text["ledger_hash"]!.GetValue<string>()[..8], 16);
            if (Entries.TryGetValue(index, out string? members))
            {
                return members.Length == 0
                    ? session.FailAsync(request, "lgrNotFound")
                    : FailAsync(session, request, "transactionNotFound", members);
            }
            return AppliedIn == index
                ? session.AnswerAsync(
                    request, $$$"""
                    {"tx_json":{"TransactionType":"Payment","Fee":"12","Sequence":7},"hash":"{{{text["tx_hash"]!.GetValue<string>()}}}",{{{Source(index)}}},
                     "meta":{"TransactionResult":"{{{FinalResult}}}",{{{Metadata}}}{{{MoreMetadata}}}}}
                    """)
                : FailAsync(session, request, "transactionNotFound", Source(index));
        }

        private Task AnswerTransactionAsync(NodeSession session, NodeRequest request, string hash)
        {
            if (AppliedIn <= Validated && FindsTransactions)
            {
                return session.AnswerAsync(request, $$$"""
                    {"tx_json":{"TransactionType":"Payment","Fee":"12","Sequence":7},"hash":"{{{hash}}}","ledger_index":{{{AppliedIn}}},
                     "meta":{"TransactionResult":"{{{FinalResult}}}",{{{Metadata}}}{{{MoreMetadata}}}},"validated":true}
                    """);
            }
            return HasItInTheCache
                ? session.AnswerAsync(request, $$$"""{"tx_json":{"TransactionType":"Payment"},"hash":"{{{hash}}}","validated":false}""")
                : session.FailAsync(request, "txnNotFound");
        }
    }
}
