using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

using Xahau.Models.Metadata;
using Xahau.Models.Transactions;

namespace XahauReplayTool;

/// <summary>What a transaction of the history did, for choosing what to replay. It tells the replay nothing.</summary>
internal static class Classes
{
    internal const string Several = "several offers";
    internal const string Eight = "eight offers or more";
    internal const string PaymentThroughBook = "payment through a book";
    internal const string TokenForToken = "token against token";
    internal const string TwoBooks = "two books";
    internal const string XrpToken = "token XRP";
    internal const string Removed = "offer removed";
    internal const string Locked = "locked balance";
    internal const string Ticket = "ticket";
    internal const string Cancels = "cancels another";
    internal const string TwoPrices = "one owner at two prices";
    internal const string One = "one offer";
    internal const string Placed = "placed only";

    /// <summary>The class of a code that ends a transaction without success: <c>tec tecPATH_DRY</c>.</summary>
    internal const string Tec = "tec ";

    private const string XrpCode = "0000000000000000000000005852500000000000";

    /// <summary>
    /// The classes of an offer or a payment that crossed a book, was placed, or failed with a <c>tec</c>; empty for any
    /// other transaction.
    /// </summary>
    internal static IReadOnlyList<string> Of(XahauTransactionResponse transaction)
    {
        XahauTransactionMetadata? meta = transaction.Meta;
        if (meta is null || transaction is not (OfferCreateResponse or PaymentResponse)
            || transaction.Raw is not { } raw)
        {
            return [];
        }

        List<(string Owner, string Pays, string Gets, string Quality)> crossed = new();
        bool removed = false, locked = false, made = false;
        foreach (AffectedNode node in meta.AffectedNodes ?? [])
        {
            JsonElement? final = node.FinalFields?.Json;
            if (node.LedgerEntryTypeName == "RippleState" && final?.TryGetProperty("LockedBalance", out _) == true)
                locked = true;
            if (node.LedgerEntryTypeName != "Offer")
                continue;
            if (node.Kind == AffectedNodeKind.Created)
            {
                made = true;
                continue;
            }

            JsonElement? previous = node.PreviousFields?.Json;
            if (final is { } offer && previous is { } before
                && (before.TryGetProperty("TakerPays", out _) || before.TryGetProperty("TakerGets", out _)))
            {
                string directory = offer.GetProperty("BookDirectory").GetString()!;
                crossed.Add((
                    offer.GetProperty("Account").GetString()!, Asset(offer.GetProperty("TakerPays")),
                    Asset(offer.GetProperty("TakerGets")), directory[^16..]));
            }
            // An offer of the sender's own goes also because the transaction cancels it: that is no unfunded one.
            else if (final is not { } gone || gone.GetProperty("Account").GetString() != transaction.Account)
            {
                removed = true;
            }
        }

        string result = meta.TransactionResult ?? "";
        bool isPayment = transaction is PaymentResponse;
        bool isFailed = result.StartsWith("tec", StringComparison.Ordinal)
            && (!isPayment || raw.TryGetProperty("SendMax", out _) || raw.TryGetProperty("Paths", out _));
        if (crossed.Count == 0 && !isFailed)
            return made && !isPayment ? [Placed] : [];

        List<string> classes = new();
        if (isFailed)
            classes.Add(Tec + result);
        if (crossed.Count >= 2)
            classes.Add(Several);
        if (crossed.Count >= 8)
            classes.Add(Eight);
        if (isPayment && crossed.Count > 0)
            classes.Add(PaymentThroughBook);
        if (crossed.Count > 0 && IsTokenForToken(raw, isPayment))
            classes.Add(TokenForToken);
        if (crossed.Select(one => (one.Pays, one.Gets)).Distinct().Count() > 1)
            classes.Add(TwoBooks);
        if (crossed.Any(one => IsXrpToken(one.Pays) || IsXrpToken(one.Gets)))
            classes.Add(XrpToken);
        if (crossed.Count > 0 && removed)
            classes.Add(Removed);
        if (crossed.Count > 0 && locked)
            classes.Add(Locked);
        if (crossed.Count > 0 && transaction.TicketSequence is not null)
            classes.Add(Ticket);
        if (crossed.Count > 0 && raw.TryGetProperty("OfferSequence", out _))
            classes.Add(Cancels);
        if (crossed.GroupBy(one => (one.Owner, one.Pays, one.Gets)).Any(group => group.Select(one => one.Quality).Distinct().Count() > 1))
            classes.Add(TwoPrices);
        if (classes.Count == 0)
            classes.Add(One);
        return classes;
    }

    /// <summary>An asset as text: <c>XAH</c>, or the code and the issuer.</summary>
    internal static string Asset(JsonElement amount)
        => amount.ValueKind == JsonValueKind.Object
            ? $"{amount.GetProperty("currency").GetString()}.{amount.GetProperty("issuer").GetString()}"
            : "XAH";

    private static bool IsXrpToken(string asset)
        => asset.StartsWith("XRP.", StringComparison.Ordinal) || asset.StartsWith(XrpCode, StringComparison.OrdinalIgnoreCase);

    private static bool IsTokenForToken(JsonElement transaction, bool isPayment)
    {
        string? Of(string name) => transaction.TryGetProperty(name, out JsonElement amount) ? Asset(amount) : null;
        string? pays = isPayment ? Of("Amount") ?? Of("DeliverMax") : Of("TakerPays");
        string? gets = isPayment ? Of("SendMax") : Of("TakerGets");
        return pays is not null && gets is not null && pays != "XAH" && gets != "XAH" && pays != gets;
    }
}
