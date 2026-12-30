using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Xrpl.Amounts;
using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace Xahau.Engine.Tests;

/// <summary>A small ledger for the tests of the recorder, as the engine of this library gets it.</summary>
internal static class TraceWorld
{
    internal const string Gateway = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
    internal const string Maker = "rPT1Sjq2YGrBMTttX4GZHjKu9dyfzbpAYe";
    internal const string Taker = "rf1BiGeXwwQoi8Z2ueFYTEXSwuJYfV2Jpn";
    internal const string Other = "rBKPS4oLSaV2KVVuHH8EpQqMGgGefGFQs7";
    internal const string Fourth = "rDsbeomae4FXwgQTJp9Rs64Qg9vDiTCdBv";

    internal const string UsdCode = "0000000000000000000000005553440000000000";
    internal const string EurCode = "0000000000000000000000004555520000000000";

    internal static readonly LedgerRules Rules = TestULayeredDebits.XahauRules();

    internal static readonly IssuedCurrency Native = new IssuedCurrency { Currency = "XRP" };

    internal static IssuedCurrency Usd(string issuer = Gateway) => new IssuedCurrency { Currency = UsdCode, Issuer = issuer };

    internal static IssuedCurrency Eur(string issuer = Gateway) => new IssuedCurrency { Currency = EurCode, Issuer = issuer };

    /// <summary>XAH given in millionths of one.</summary>
    internal static XrplAmount Xah(long drops) =>
        XrplAmount.Parse(Native, drops.ToString(CultureInfo.InvariantCulture));

    internal static XrplAmount Amount(IssuedCurrency asset, string value) => XrplAmount.Parse(asset, value);

    internal static DexAccount Account(
        string address,
        ulong balance = 100_000_000,
        uint owners = 1,
        bool depositAuth = false,
        bool globalFreeze = false,
        bool requireAuth = false,
        bool noRipple = false,
        uint transferRate = 0,
        uint sequence = 5,
        string preauthorized = null) => new DexAccount
        {
            Address = address,
            Balance = balance,
            OwnerCount = owners,
            Sequence = sequence,
            DefaultRipple = !noRipple,
            DepositAuth = depositAuth,
            DepositPreauthorized = preauthorized == null ? Array.Empty<string>() : new[] { preauthorized },
            GlobalFreeze = globalFreeze,
            RequireAuth = requireAuth,
            TransferRate = transferRate,
        };

    /// <summary>A line that <paramref name="holder"/> opened to the issuer of <paramref name="asset"/>.</summary>
    internal static DexTrustLine Line(string holder, IssuedCurrency asset, string balance, string limit = "1000") => new DexTrustLine
    {
        Account = holder,
        Balance = Amount(asset, balance),
        Limit = Amount(asset, limit),
        Reserve = true,
    };

    internal static DexOffer Offer(string owner, uint sequence, XrplAmount pays, XrplAmount gets) => new DexOffer
    {
        Index = Xahau.Utils.LedgerIds.Offer(owner, sequence),
        Account = owner,
        TakerPays = pays,
        TakerGets = gets,
        Quality = XrplQuality.FromAmounts(pays, gets, Rules),
    };

    internal static DexBook Book(IssuedCurrency pays, IssuedCurrency gets) => new DexBook { TakerPays = pays, TakerGets = gets };

    /// <summary>Every book between XAH and the two currencies of the gateway.</summary>
    internal static DexBook[] AllBooks()
    {
        IssuedCurrency[] assets = { Native, Usd(), Eur() };
        return (from pays in assets from gets in assets where pays != gets select Book(pays, gets)).ToArray();
    }

    /// <summary>A snapshot that knows what it read: nothing is proven absent unless said.</summary>
    internal static DexSnapshot Snapshot(
        IReadOnlyList<DexAccount> accounts,
        IReadOnlyList<DexTrustLine> lines = null,
        IReadOnlyList<DexOffer> offers = null,
        IReadOnlyList<DexBook> books = null,
        DexKnowledge knowledge = null,
        IReadOnlyList<DexBook> partial = null,
        IReadOnlyDictionary<LineKey, XrplAmount> locks = null) => new DexSnapshot(locks, null, knowledge ?? new DexKnowledge())
        {
            ParentCloseTime = 800_000_000,
            LedgerSequence = 7,
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = accounts,
            TrustLines = lines,
            Offers = offers,
            ReadBooks = books ?? AllBooks(),
            PartialBooks = partial,
        };

    internal static OfferCreateCrossing.Order Order(
        string account,
        XrplAmount pays,
        XrplAmount gets,
        OfferOrderFlags flags = 0,
        uint? offerSequence = null,
        string offerId = null,
        uint sequence = 5) => new OfferCreateCrossing.Order
        {
            Account = account,
            TakerPays = pays,
            TakerGets = gets,
            Fee = 10,
            Sequence = sequence,
            Flags = flags,
            OfferSequence = offerSequence,
            OfferId = offerId,
        };

    internal static PaymentFlow.PaymentOrder Payment(
        string account,
        string destination,
        XrplAmount amount,
        XrplAmount? sendMax = null,
        IReadOnlyList<IReadOnlyList<PathElement>> paths = null,
        bool partialPayment = false) => new PaymentFlow.PaymentOrder
        {
            Account = account,
            Destination = destination,
            Amount = amount,
            SendMax = sendMax,
            Paths = paths?.ToList(),
            PartialPayment = partialPayment,
            Fee = 10,
            Sequence = 5,
        };

    internal static string[] Needs(DexTrace trace) => trace.Needs.Select(Text).Order(StringComparer.Ordinal).ToArray();

    internal static string Text(DexNeed need) => need.Kind switch
    {
        DexNeedKind.Account => "account " + need.First,
        DexNeedKind.Line => $"line {need.First} {need.Second} {need.Currency}",
        DexNeedKind.Offer => "offer " + need.First,
        _ => $"{need.Kind} {need.Book.TakerPays.Currency}/{need.Book.TakerPays.Issuer} {need.Book.TakerGets.Currency}/{need.Book.TakerGets.Issuer}",
    };

    internal static string LineNeed(string a, string b, string currency)
    {
        LineKey key = LineKey.Of(a, b, currency);
        return $"line {key.First} {key.Second} {key.Currency}";
    }

    internal static string Reads(DexTrace trace, string account) =>
        string.Join(",", trace.NativeReads.Where(r => r.Account == account).Select(r => r.Stage).Order());

    /// <summary>Everything a result says, without the balances the snapshot began with.</summary>
    internal static string Signature(OfferCrossingResult result) =>
        $"{result.EngineResult} paid {result.Paid} got {result.Received} placed {result.PlacedTakerPays} {result.PlacedTakerGets} " +
        Changes(result.Offers, result.BalanceChanges, result.TrustLines);

    internal static string Signature(PaymentFlowResult result) =>
        $"{result.EngineResult} paid {result.Paid} delivered {result.DeliveredAmount} " +
        Changes(result.Offers, result.BalanceChanges, result.TrustLines);

    private static string Changes(
        IReadOnlyList<OfferChange> offers,
        IReadOnlyList<BalanceChange> balances,
        IReadOnlyList<TrustLineChange> lines) =>
        string.Join("; ", offers.Select(o => $"{o.Index} {o.TakerPays} {o.TakerGets} {o.Reason}")) + " | " +
        string.Join("; ", balances.Select(b => $"{b.Account} {b.Change} {b.Change.Asset.Issuer}")) + " | " +
        string.Join("; ", lines.Select(l => $"{l.Account} {l.Peer} {l.Currency} {l.Created}"));
}
