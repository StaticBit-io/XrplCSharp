using System;
using System.Collections.Generic;
using System.Linq;

using Xahau.Models.Common;
using Xahau.Models.Transactions;

namespace Xahau.Quotes;

/// <summary>What the quote of every type is made of. A member that is not set is not known.</summary>
internal sealed record QuoteValues
{
    internal required uint ForLedger { get; init; }
    internal string? EngineResult { get; init; }
    internal XahauAmount? Spent { get; init; }
    internal XahauAmount? Received { get; init; }
    internal IReadOnlyList<XahauQuotedOffer> Offers { get; init; } = [];
    internal IReadOnlyList<XahauQuotedAccount> Accounts { get; init; } = [];
    internal IReadOnlyList<XahauQuotedLine> Lines { get; init; } = [];
    internal IReadOnlyList<XahauReservation> Reservations { get; init; } = [];
    internal IReadOnlyList<string> UncertainAccounts { get; init; } = [];
    internal IReadOnlyList<string> AcceptedAmendments { get; init; } = [];
    internal XahauLoadedPart? LoadedPart { get; init; }
    internal XahauMarket? After { get; init; }
    internal required IReadOnlyList<XahauTransaction> RestsOn { get; init; }
}

/// <summary>What a transaction would do in <see cref="ForLedger"/>.</summary>
public abstract class XahauQuote
{
    private readonly XahauMarket? _after;

    private protected XahauQuote(QuoteValues values)
    {
        ForLedger = values.ForLedger;
        EngineResult = values.EngineResult;
        Spent = values.Spent;
        Received = values.Received;
        Offers = values.Offers.ToList().AsReadOnly();
        Accounts = values.Accounts.ToList().AsReadOnly();
        Lines = values.Lines.ToList().AsReadOnly();
        Reservations = values.Reservations.ToList().AsReadOnly();
        UncertainAccounts = values.UncertainAccounts.ToList().AsReadOnly();
        AcceptedAmendments = values.AcceptedAmendments.ToList().AsReadOnly();
        LoadedPart = values.LoadedPart;
        _after = values.After;
        CheckValues();
    }

    /// <summary>The transaction that was quoted: send exactly this one.</summary>
    public abstract XahauTransaction Transaction { get; }

    /// <summary>
    /// The transactions before this one that the quote rests on: those that the market had in
    /// <see cref="XahauMarket.Applied"/>. <b>The quote holds only if all of them are applied.</b> Empty for a quote on a
    /// market that was loaded.
    /// </summary>
    public IReadOnlyList<XahauTransaction> RestsOn => throw new NotImplementedException();

    /// <summary>The ledger that the quote is about.</summary>
    public uint ForLedger { get; }

    /// <summary>The code of the node; null when not enough was loaded.</summary>
    public string? EngineResult { get; }

    /// <summary>
    /// Whether a ledger takes it (<c>tes</c>, <c>tec</c>) and charges the fee; null when <see cref="EngineResult"/> is.
    /// </summary>
    public bool? IsApplied => EngineResult is null
        ? null
        : EngineResult.StartsWith("tes", StringComparison.Ordinal)
            || EngineResult.StartsWith("tec", StringComparison.Ordinal);

    /// <summary>
    /// What leaves the sender's balance, transfer fees included, without <c>Fee</c>; null unless the result is
    /// <c>tesSUCCESS</c>.
    /// </summary>
    public XahauAmount? Spent { get; }

    /// <summary>
    /// What the sender of an offer, or the destination of a payment, receives; null unless <c>tesSUCCESS</c>.
    /// </summary>
    public XahauAmount? Received { get; }

    /// <summary>Offers that were taken, changed or removed, in the order of the ledger object id.</summary>
    public IReadOnlyList<XahauQuotedOffer> Offers { get; }

    /// <summary>Accounts whose XAH, owner count or number changes, with the final values.</summary>
    public IReadOnlyList<XahauQuotedAccount> Accounts { get; }

    /// <summary>Lines that change, are made or deleted, with the final balances.</summary>
    public IReadOnlyList<XahauQuotedLine> Lines { get; }

    /// <summary>Every reason why the ledger may differ; empty when there is none.</summary>
    public IReadOnlyList<XahauReservation> Reservations { get; }

    /// <summary>Accounts whose XAH and owner count can end differently because of hooks. No reservation.</summary>
    public IReadOnlyList<string> UncertainAccounts { get; }

    /// <summary>Amendments that were accepted by id and are enabled. No reservation.</summary>
    public IReadOnlyList<string> AcceptedAmendments { get; }

    /// <summary>
    /// What the loaded part gives, only with <see cref="XahauReservationKind.NotEnoughLoaded"/>: to show to a person,
    /// never to act on.
    /// </summary>
    public XahauLoadedPart? LoadedPart { get; }

    /// <summary>
    /// This quote, or <see cref="XahauQuoteNotExactException"/> when a reservation is left that is not accepted here.
    /// </summary>
    /// <param name="accepted">What the caller takes on himself, for one account each.</param>
    public abstract XahauQuote RequireExact(params XahauAccepted[] accepted);

    /// <summary>
    /// <see cref="RequireExact"/>, and <see cref="XahauQuoteNotSuccessfulException"/> when the result is not
    /// <c>tesSUCCESS</c>. A partial success passes: see <see cref="XahauOfferQuote.IsFilled"/> and
    /// <see cref="XahauPaymentQuote.IsDeliveredInFull"/>.
    /// </summary>
    /// <param name="accepted">What the caller takes on himself, for one account each.</param>
    public abstract XahauQuote RequireSuccess(params XahauAccepted[] accepted);

    /// <summary>The market for the next transaction of the same ledger.</summary>
    /// <exception cref="InvalidOperationException">The result is not known.</exception>
    public XahauMarket After => EngineResult is null
        ? throw new InvalidOperationException(
            "Not enough was loaded to say what the transaction does, so there is no state after it.")
        : _after ?? throw new NotImplementedException();

    /// <summary>Whether the result is <c>tesSUCCESS</c>, the only one with amounts.</summary>
    private protected bool IsSuccess => EngineResult == "tesSUCCESS";

    private protected void CheckExact(XahauAccepted[] accepted)
    {
        ArgumentNullException.ThrowIfNull(accepted);
        foreach (XahauAccepted one in accepted)
            ArgumentNullException.ThrowIfNull(one, nameof(accepted));

        List<XahauReservation> left = [];
        foreach (XahauReservation reservation in Reservations)
        {
            // No XahauAccepted is of another kind than the two about hooks, so the others stay whatever is given.
            string[] others = reservation.Accounts
                .Where(account => !accepted.Any(one => one.Kind == reservation.Kind && one.Account == account))
                .ToArray();
            bool isAccepted = others.Length == 0
                && reservation.Accounts.Count > 0
                && reservation.Kind is XahauReservationKind.HookCanRefuse or XahauReservationKind.HookCanChangeReserve;
            if (!isAccepted)
                left.Add(new XahauReservation(reservation.Kind, others, reservation.Detail));
        }
        if (left.Count > 0)
            throw new XahauQuoteNotExactException(this, left.AsReadOnly());
    }

    private protected void CheckSuccess(XahauAccepted[] accepted)
    {
        CheckExact(accepted);
        // An exact quote has a result: one without has NotEnoughLoaded.
        if (!IsSuccess)
            throw new XahauQuoteNotSuccessfulException(this, EngineResult!);
    }

    // What a quote is built from must not let a value that is not known look like a known one.
    private void CheckValues()
    {
        bool isNotLoaded = Reservations.Any(r => r.Kind == XahauReservationKind.NotEnoughLoaded);
        if (isNotLoaded != (EngineResult is null))
            throw new ArgumentException("A quote has no result exactly when not enough was loaded.");
        if (isNotLoaded && (Reservations.Any(r => r.Kind != XahauReservationKind.NotEnoughLoaded)
            || Offers.Count > 0 || Accounts.Count > 0 || Lines.Count > 0 || UncertainAccounts.Count > 0
            || _after is not null))
        {
            throw new ArgumentException("A quote without a result says nothing about what would change.");
        }
        if (!isNotLoaded && LoadedPart is not null)
            throw new ArgumentException("A loaded part is given only when not enough was loaded.");
        if (!IsSuccess && (Spent is not null || Received is not null))
            throw new ArgumentException("Only a success has amounts.");
    }
}
