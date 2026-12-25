using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Utils;

using Xrpl.Client;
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

        internal LedgerNode(XahauNetwork network, TransportOptions? options = null)
        {
            _node = new ScriptedNode(AnswerAsync);
            options ??= new TransportOptions();
            options.UseCustomPing = false;
            options.ReconnectBaseDelay = TimeSpan.FromMilliseconds(5);
            options.ReconnectMaxDelay = TimeSpan.FromMilliseconds(20);
            Client = new XahauClient(_node.Url, network, options);
            Network = _ => network.Id;
        }

        internal XahauClient Client { get; }

        /// <summary>The network of the node behind each connection, by the number of the connection.</summary>
        internal Func<int, uint> Network { get; set; }

        /// <summary>The next Sequence of the account in the validated ledger; null when there is no such account.</summary>
        internal uint? Sequence { get; set; } = NextSequence;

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

        internal Task AnswerSubmitAsync(NodeSession session, NodeRequest request, string? hash = null) => session.AnswerAsync(
            request, $$$"""{"engine_result":"{{{EngineResult}}}","tx_json":{"TransactionType":"Payment","hash":"{{{hash ?? Hash}}}"}}""");

        private async Task AnswerAsync(NodeSession session, NodeRequest request)
        {
            if (request.Command == "server_info")
            {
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
                        $$"""{"account_data":{"Sequence":{{Sequence}}},"ledger_current_index":{{Validated + 2}},"queue_data":{"txn_count":0},"validated":false}""");
                    break;
                case "account_info" when Sequence is null:
                    await session.FailAsync(request, "actNotFound");
                    break;
                case "account_info":
                    await session.AnswerAsync(
                        request,
                        $$"""{"account_data":{"Sequence":{{Sequence}}},"ledger_hash":"{{LedgerHash(Validated)}}","ledger_index":{{Validated}},"validated":true}""");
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
                    uint next = Math.Min(Validated + 1, Math.Max(LastValidated, Validated));
                    Interlocked.Exchange(ref _validated, next);
                    await session.AnswerAsync(request, Ledger(next));
                    break;
                default:
                    await session.AnswerAsync(request);
                    break;
            }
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
