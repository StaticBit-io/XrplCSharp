using System;
using System.Globalization;

using Xahau.Models.Common;

using Xrpl.Amounts;

using static Xrpl.Models.Common.Common;

namespace Xahau.Quotes.Loading;

/// <summary>What of a ledger a quote can need.</summary>
internal enum MarketNeedKind
{
    Account,
    Line,

    /// <summary>A book of which nothing was read.</summary>
    Book,

    /// <summary>A book read in part, past the part read.</summary>
    EndOfBook,
    Ticket,
    OfferToCancel,
    DepositPreauth,
    Hook,
    HookDefinition,
}

/// <summary>One thing of a ledger. Made by the methods here, which give one spelling to each.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Key">Which one: the parts that name it.</param>
internal sealed record MarketNeed(MarketNeedKind Kind, string Key)
{
    private const char Part = '|';
    private const char Side = '>';

    internal static MarketNeed Account(string address) => new(MarketNeedKind.Account, address);

    internal static MarketNeed Line(string account, string peer, string currency)
    {
        bool inOrder = string.CompareOrdinal(account, peer) <= 0;
        return new(
            MarketNeedKind.Line,
            string.Join(Part, inOrder ? account : peer, inOrder ? peer : account, LedgerText.CurrencyBytes(currency)));
    }

    /// <summary>The book of the offers that ask for <paramref name="takerPays"/> and give <paramref name="takerGets"/>.</summary>
    internal static MarketNeed Book(XahauIssue takerPays, XahauIssue takerGets)
        => new(MarketNeedKind.Book, Asset(takerPays) + Side + Asset(takerGets));

    internal static MarketNeed EndOfBook(XahauIssue takerPays, XahauIssue takerGets)
        => new(MarketNeedKind.EndOfBook, Asset(takerPays) + Side + Asset(takerGets));

    internal static MarketNeed Ticket(string account, uint number)
        => new(MarketNeedKind.Ticket, string.Join(Part, account, number.ToString(CultureInfo.InvariantCulture)));

    /// <summary>The object with this id, which <c>OfferID</c> names or <c>OfferSequence</c> gives.</summary>
    internal static MarketNeed OfferToCancel(string index) => new(MarketNeedKind.OfferToCancel, index.ToUpperInvariant());

    internal static MarketNeed DepositPreauth(string owner, string authorized)
        => new(MarketNeedKind.DepositPreauth, string.Join(Part, owner, authorized));

    internal static MarketNeed Hook(string account) => new(MarketNeedKind.Hook, account);

    internal static MarketNeed HookDefinition(string hash) => new(MarketNeedKind.HookDefinition, hash.ToUpperInvariant());

    /// <summary>What the recorder of the engine asked for, as a thing of the ledger.</summary>
    internal static MarketNeed From(DexNeed need) => need.Kind switch
    {
        DexNeedKind.Account => Account(need.First),
        DexNeedKind.Line => Line(need.First, need.Second, need.Currency),
        DexNeedKind.Offer => OfferToCancel(need.First),
        DexNeedKind.Book => Book(Issue(need.Book.TakerPays), Issue(need.Book.TakerGets)),
        _ => EndOfBook(Issue(need.Book.TakerPays), Issue(need.Book.TakerGets)),
    };

    private static XahauIssue Issue(IssuedCurrency asset)
        => asset.Issuer is null ? XahauIssue.Native : XahauIssue.Read(asset.Currency, asset.Issuer);

    /// <summary>The parts of <see cref="Key"/>: the accounts and currency of a line, for one.</summary>
    internal string[] Parts() => Key.Split(Part);

    /// <summary>The two assets of a book.</summary>
    internal (XahauIssue TakerPays, XahauIssue TakerGets) Assets()
    {
        string[] sides = Key.Split(Side);
        return (Issue(sides[0]), Issue(sides[1]));
    }

    private static string Asset(XahauIssue issue)
        => issue.IsNative ? LedgerText.NativeCode : LedgerText.CurrencyBytes(issue.Currency) + Part + issue.Issuer;

    private static XahauIssue Issue(string asset)
    {
        int at = asset.IndexOf(Part, StringComparison.Ordinal);
        return at < 0 ? XahauIssue.Native : XahauIssue.Read(asset[..at], asset[(at + 1)..]);
    }
}
