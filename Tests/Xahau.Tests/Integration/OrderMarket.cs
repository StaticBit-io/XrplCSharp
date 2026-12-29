using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Methods;
using Xahau.Wallet;

using static Xahau.Tests.Integration.QuoteWorld;

namespace Xahau.Tests.Integration
{
    /// <summary>A maker that sells USD for XAH, and a taker without a line.</summary>
    internal sealed class OrderMarket : IAsyncDisposable
    {
        /// <summary>What one USD of the book costs, in drops of XAH.</summary>
        internal const long Price = 500_000;

        internal static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

        private readonly string _folder = Directory.CreateTempSubdirectory("xahau-open-order").FullName;

        internal XahauClient Client { get; private init; } = null!;

        internal QuoteWorld World { get; private init; } = null!;

        internal Party Issuer { get; private set; } = null!;

        internal Party Maker { get; private set; } = null!;

        internal Party Taker { get; private set; } = null!;

        internal static async Task<OrderMarket> OpenAsync(string offered)
        {
            XahauClient client = await RpcStand.ConnectAsync();
            OrderMarket market = new() { Client = client, World = new QuoteWorld(client) };
            market.Issuer = await market.World.IssuerAsync();
            Party[] parties = await market.World.AccountsAsync(2);
            (market.Maker, market.Taker) = (parties[0], parties[1]);
            await market.World.IssueAsync(market.Issuer, 0, "USD", (market.Maker, "1000"));
            await market.OfferAsync(offered);
            return market;
        }

        internal Task<uint[]> OfferAsync(string usd)
            => World.DoAsync((Maker, Offer(Maker, Drops((long)(Price * decimal.Parse(usd))), Usd(Issuer, usd))));

        /// <summary>Runs the sample for 10 USD at the price of the book.</summary>
        internal async Task BuyTenAsync(
            Func<XahauSignature, XahauSubmitOptions, CancellationToken, Task> send,
            CancellationToken? stop = null, IXahauClient? client = null, uint distance = 20)
        {
            using CancellationTokenSource limit = new(Limit);
            await QuoteSamples.OneOpenOrderAsync(
                client ?? Client, new XahauWallet(Taker.Key, Client.Network, Taker.Address), Usd(Issuer, "10"), Price,
                File("order.json"), send,
                AutofillOptions.SignedBy(Taker.Key) with { LastLedgerDistance = distance }, stop ?? limit.Token);
        }

        internal string File(string name) => Path.Combine(_folder, name);

        internal OpenOrder State()
            => JsonSerializer.Deserialize<OpenOrder>(System.IO.File.ReadAllText(File("order.json")))!;

        internal void AssertNothingLeft()
            => Assert.AreEqual(new OpenOrder("USD", Issuer.Address, 0, null), State());

        internal async Task<decimal> HeldAsync()
        {
            JsonObject answer = await XahauStand.CallAsync(
                "account_lines", new JsonObject { ["account"] = Taker.Address, ["ledger_index"] = "validated" });
            JsonNode? line = answer["lines"]!.AsArray().SingleOrDefault();
            return line is null
                ? 0
                : decimal.Parse(line["balance"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);
        }

        public async ValueTask DisposeAsync()
        {
            World.Dispose();
            await Client.DisposeAsync();
            Directory.Delete(_folder, recursive: true);
        }

        internal static async Task<uint> ValidatedAsync()
        {
            JsonObject answer = await XahauStand.CallAsync("ledger", new JsonObject { ["ledger_index"] = "validated" });
            return uint.Parse(answer["ledger_index"]!.ToString());
        }

        internal static async Task LedgerAsync(uint index)
        {
            DateTimeOffset deadline = DateTimeOffset.UtcNow + Limit;
            while (await ValidatedAsync() < index)
            {
                Assert.IsTrue(DateTimeOffset.UtcNow < deadline, $"ledger {index} was not validated");
                await Task.Delay(TimeSpan.FromMilliseconds(500));
            }
        }

        internal static Task<T> Later<T>(Func<Task<T>> action) => Task.Run(action);
    }

    /// <summary>A client whose submissions go through the function of a test. All else goes to the client behind.</summary>
    public class Faulty : DispatchProxy
    {
        private IXahauClient _client = null!;
        private Func<SubmitRequest, Func<Task<XahauResponse<SubmitResponse>>>, Task<XahauResponse<SubmitResponse>>> _submit = null!;
        private Func<bool>? _isDead;

        internal static IXahauClient Over(
            IXahauClient client,
            Func<SubmitRequest, Func<Task<XahauResponse<SubmitResponse>>>, Task<XahauResponse<SubmitResponse>>> submit,
            Func<bool>? isDead = null)
        {
            IXahauClient proxy = Create<IXahauClient, Faulty>();
            ((Faulty)proxy)._client = client;
            ((Faulty)proxy)._submit = submit;
            ((Faulty)proxy)._isDead = isDead;
            return proxy;
        }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            // After its end a program reads nothing either.
            if (targetMethod!.Name == "Request" && _isDead?.Invoke() == true)
                throw new ObjectDisposedException(nameof(Faulty));

            return args is [SubmitRequest request, CancellationToken]
                // Without the token of the caller: what is delivered later is not given up with the caller.
                ? _submit(request, () => _client.Request<SubmitResponse>(request, CancellationToken.None))
                : targetMethod.Invoke(_client, args);
        }
    }
}
