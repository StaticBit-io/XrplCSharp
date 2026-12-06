using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Models;
using Xrpl.Models.Common;
using Xrpl.Models.Ledger;
using Xrpl.Models.Methods;
using Xrpl.Models.Subscriptions;
using Xrpl.Models.Transactions;

using BookOffer = Xrpl.Models.Transactions.Offer;

namespace Xrpl.Examples.DexMarketData
{
    /// <summary>One price level of a book: what a taker gets, what they pay, and the price.</summary>
    /// <param name="Gets">Amount of the token the taker gets, counting only what the owner can fund.</param>
    /// <param name="PaysXrp">XRP the taker pays for it.</param>
    /// <param name="PriceXrp">XRP per one unit of the token.</param>
    public sealed record BookLevel(decimal Gets, decimal PaysXrp, decimal PriceXrp);

    /// <summary>
    /// Price arithmetic that stays inside <see cref="decimal"/>, whose range (about 7.9e28) is far
    /// smaller than what the ledger's amounts and rates can reach.
    /// </summary>
    public static class MarketMath
    {
        /// <summary>
        /// XRP per one unit of the token. False for an empty level, and for dust - a tiny token amount
        /// against XRP - whose price is beyond the range of <see cref="decimal"/>.
        /// </summary>
        public static bool TryPrice(decimal xrp, decimal tokenAmount, out decimal price)
        {
            price = 0;
            if (tokenAmount == 0)
                return false;

            try
            {
                price = xrp / tokenAmount;
                return true;
            }
            catch (OverflowException)
            {
                return false;
            }
        }

        /// <summary>
        /// A <c>book_changes</c> rate as XRP per token. The rate is currency A per one unit of currency B,
        /// and XRP is counted in drops: with XRP as A it is drops per token, with XRP as B tokens per drop.
        /// </summary>
        /// <remarks>
        /// Divided step by step, never multiplied: <c>value * 10^6</c> overflows for a rate above
        /// about 7.9e22, while <c>1 / value</c> stays in range for every non-zero decimal.
        /// </remarks>
        /// <exception cref="DivideByZeroException"><paramref name="rate"/> is zero.</exception>
        public static decimal XrpPerToken(decimal rate, bool xrpIsCurrencyA) =>
            xrpIsCurrencyA ? rate / 1_000_000m : 1m / rate / 1_000_000m;
    }

    /// <summary>
    /// Reads one XRP/token market: the order book, the last ledger's candle, and live candles.
    /// </summary>
    public sealed class DexMarketReader
    {
        private readonly IXrplClient _client;
        private readonly string _currency;
        private readonly string _issuer;
        private readonly string? _domainId;

        /// <param name="client">A connected client.</param>
        /// <param name="currency">The token's wire code (see <c>CurrencyCodec.Encode</c>).</param>
        /// <param name="issuer">The token's issuer.</param>
        /// <param name="domainId">A permissioned domain to read instead of the open DEX, or null.</param>
        public DexMarketReader(IXrplClient client, string currency, string issuer, string? domainId)
        {
            _client = client;
            _currency = currency;
            _issuer = issuer;
            _domainId = domainId;
        }

        /// <summary>
        /// The best offers that sell the token for XRP (the asks), at the last validated ledger.
        /// </summary>
        /// <remarks>
        /// <c>taker_gets_funded</c> / <c>taker_pays_funded</c> are present when the owner cannot fund
        /// the whole offer; the funded part is what a taker can actually get, so it is read first.
        /// </remarks>
        public async Task<IReadOnlyList<BookLevel>> ReadAsksAsync(uint limit, CancellationToken cancellationToken)
        {
            BookOffersRequest request = new BookOffersRequest
            {
                TakerGets = new TakerAmount { Currency = _currency, Issuer = _issuer },
                TakerPays = new TakerAmount { Currency = "XRP" },
                Limit = limit,
                LedgerIndex = new LedgerIndex(LedgerIndexType.Validated),
                Domain = _domainId,
            };

            BookOffers book = await _client.BookOffers(request, cancellationToken).Typed();

            List<BookLevel> levels = new List<BookLevel>();
            foreach (BookOffer offer in book.Offers)
            {
                Currency gets = offer.TakerGetsFunded ?? offer.TakerGets;
                Currency pays = offer.TakerPaysFunded ?? offer.TakerPays;

                // A token amount can exceed what decimal holds (up to 1e96); such an offer is skipped
                // here, and XrplAmount reads it exactly when it matters.
                decimal tokenAmount;
                try
                {
                    tokenAmount = gets.ValueAsNumber;
                }
                catch (AmountOutOfRangeException)
                {
                    continue;
                }

                if (pays.ValueAsXrp is not decimal xrp || !MarketMath.TryPrice(xrp, tokenAmount, out decimal price))
                    continue;

                levels.Add(new BookLevel(tokenAmount, xrp, price));
            }

            return levels;
        }

        /// <summary>
        /// The candle of this market in the last validated ledger, or null when nothing traded in it.
        /// </summary>
        public async Task<BookChange?> ReadLastCandleAsync(CancellationToken cancellationToken)
        {
            BookChangesRequest request = new BookChangesRequest
            {
                LedgerIndex = new LedgerIndex(LedgerIndexType.Validated),
            };

            BookChangesResponse changes = await _client.BookChanges(request, cancellationToken).Typed();
            return changes.Changes.FirstOrDefault(IsThisMarket);
        }

        /// <summary>
        /// Calls <paramref name="onCandle"/> with each validated ledger's candle of this market until
        /// <paramref name="ledgers"/> ledgers have closed, then unsubscribes.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="ledgers"/> is not positive, or <paramref name="timeout"/> is negative.</exception>
        public async Task WatchCandlesAsync(int ledgers, Action<uint, BookChange?> onCandle, TimeSpan timeout, CancellationToken cancellationToken)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ledgers);
            ArgumentNullException.ThrowIfNull(onCandle);
            ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);

            TaskCompletionSource done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int seen = 0;

            // The handler runs on the client's receive loop: it must not throw, and it does no I/O.
            // Ledgers keep arriving until the unsubscribe is acknowledged, so the count is taken
            // before the callback and the frames past the limit are dropped.
            Task OnBookChanges(BookChangesStream stream)
            {
                int number = Interlocked.Increment(ref seen);
                if (number > ledgers)
                    return Task.CompletedTask;

                onCandle(stream.LedgerIndex, stream.Changes.FirstOrDefault(IsThisMarket));
                if (number == ledgers)
                    done.TrySetResult();

                return Task.CompletedTask;
            }

            // Some public proxies refuse this stream with notSupported; then Subscribe throws and
            // there is nothing to unsubscribe from.
            List<StreamType> streams = new List<StreamType> { StreamType.BookChanges };
            _client.OnBookChanges += OnBookChanges;
            try
            {
                await _client.Subscribe(new SubscribeRequest { Streams = streams }, cancellationToken);
                try
                {
                    await done.Task.WaitAsync(timeout, cancellationToken);
                }
                finally
                {
                    await UnsubscribeQuietlyAsync(streams);
                }
            }
            finally
            {
                _client.OnBookChanges -= OnBookChanges;
            }
        }

        /// <summary>
        /// Unsubscribes without letting a failure, such as a dropped connection, hide the exception
        /// that ended the watch.
        /// </summary>
        private async Task UnsubscribeQuietlyAsync(List<StreamType> streams)
        {
            try
            {
                await _client.Unsubscribe(new UnsubscribeRequest { Streams = streams }, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"unsubscribe failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Whether a <c>book_changes</c> entry is this market, in this domain. The pair can be listed
        /// either way round, XRP as <c>XRP_drops</c> and the token as <c>issuer/currency</c>.
        /// </summary>
        private bool IsThisMarket(BookChange change)
        {
            if (!string.Equals(change.Domain, _domainId, StringComparison.OrdinalIgnoreCase))
                return false;

            return (change.IsXrpA && IsThisToken(change.AssetB)) || (change.IsXrpB && IsThisToken(change.AssetA));
        }

        private bool IsThisToken(Xrpl.Models.Common.Common.IssuedCurrency? asset) =>
            asset is not null && AssetIdentity.AssetEquals(asset.Currency, asset.Issuer, _currency, _issuer);
    }
}
