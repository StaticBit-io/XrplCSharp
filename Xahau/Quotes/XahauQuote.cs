using System;
using System.Collections.Generic;
using System.Linq;

using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes.Loading;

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

    /// <summary>What was asked for and not had, only with NotEnoughLoaded.</summary>
    internal IReadOnlyList<MarketNeed> Missing { get; init; } = [];
}

/// <summary>What a transaction would do in <see cref="ForLedger"/>.</summary>
/// <remarks>
/// <para>
/// <b>Call <see cref="RequireSuccess"/> before you send.</b> A quote protects nothing: what protects the sender are the
/// limits in the transaction itself. Whether the <c>Fee</c> is high enough for a node to take the transaction is not
/// judged, nor who signs it.
/// </para>
/// <para>
/// <b>Hooks are not run.</b> The result is the one without them. A quote says that a hook of the sender or the
/// destination listens to the transaction (<see cref="XahauReservationKind.HookCanRefuse"/>,
/// <see cref="XahauReservationKind.HookCanChangeReserve"/>), that it follows one that a hook can change
/// (<see cref="XahauReservationKind.StateNotExact"/>), and whose XAH and owner count hooks can leave otherwise
/// (<see cref="UncertainAccounts"/>).
/// </para>
/// <para>
/// <b>A limit of the quote: grants of hooks are not looked at.</b> An account can grant a hook of another account the
/// right to write its state (<c>HookGrants</c>, <c>HookAPI.cpp:2160-2215</c>), and such a write can change the owner
/// count of the granting account, and with it what it can spend of its XAH. This holds for every hook that runs for a
/// transaction. Nobody can tell from the ledger whether a hook uses a grant. No quote names the granting account on
/// account of the grant:
/// </para>
/// <list type="bullet">
/// <item>
/// A hook of the sender or the destination runs before the engine. The quote has
/// <see cref="XahauReservationKind.HookCanRefuse"/> for the account of the hook, and the following steps of a plan have
/// <see cref="XahauReservationKind.StateNotExact"/>.
/// </item>
/// <item>
/// A hook of an account that collects runs after the engine. The quote has no reservation for it and names that account
/// in <see cref="UncertainAccounts"/>. <b>A following step of a plan that rests on the granting account can have no
/// reservation at all</b>, and <see cref="RequireSuccess"/> passes.
/// </item>
/// </list>
/// <para>
/// A grant is kept in the hooks of the account that gives it. The hooks of senders, destinations and accounts that
/// collect are loaded, their grants with them; those of other accounts are not loaded. A caller who has to rest on the
/// XAH of an account that may have given a grant sends one transaction for a ledger, and loads the market again once
/// that ledger has closed.
/// </para>
/// </remarks>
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
        Missing = values.Missing;
        _after = values.After;
        RestsOn = values.RestsOn.ToList().AsReadOnly();
        CheckValues();
    }

    /// <summary>What a quote without a result was missing: what a deeper load has to get.</summary>
    internal IReadOnlyList<MarketNeed> Missing { get; }

    /// <summary>The transaction that was quoted: send exactly this one.</summary>
    public abstract XahauTransaction Transaction { get; }

    /// <summary>
    /// The transactions before this one that the quote rests on: those that the market had in
    /// <see cref="XahauMarket.Applied"/>. <b>The quote holds only if all of them are applied.</b> Empty for a quote on a
    /// market that was loaded.
    /// </summary>
    public IReadOnlyList<XahauTransaction> RestsOn { get; }

    /// <summary>The ledger that the quote is about.</summary>
    public uint ForLedger { get; }

    /// <summary>
    /// The code of the node, as far as the library works it out: without hooks, see <see cref="Reservations"/>. Null
    /// when not enough was loaded.
    /// </summary>
    public string? EngineResult { get; }

    /// <summary>
    /// Whether a ledger takes it (<c>tes</c>, <c>tec</c>) and charges the fee; null when <see cref="EngineResult"/> is.
    /// <b>True is not success:</b> it is true for a <c>tec</c> too, such as <c>tecKILLED</c>.
    /// </summary>
    public bool? IsApplied => EngineResult is null
        ? null
        : EngineResult.StartsWith("tes", StringComparison.Ordinal)
            || EngineResult.StartsWith("tec", StringComparison.Ordinal);

    /// <summary>
    /// What leaves the sender's balance in this ledger, transfer fees included, without <c>Fee</c>; null unless the
    /// result is <c>tesSUCCESS</c>, and zero for an offer that is only placed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When the transaction takes an offer of the sender's own, this is what the transaction as a whole paid, as it
    /// would be if the offer were somebody else's: what came back to the sender through that offer is not taken off.
    /// That offer's part is in <see cref="Offers"/>, and <see cref="Accounts"/> and <see cref="Lines"/> have the
    /// balances that are left.
    /// </para>
    /// <para>
    /// The asset is that of <c>SendMax</c>, or of <c>Amount</c> in a payment without it, and of <c>TakerGets</c> in an
    /// offer; comparing it with another asset throws. A payment without <c>SendMax</c>, or with one that names the
    /// sender as issuer, pays with any of the sender's tokens of that code: the sum is over all of them, under that one
    /// issuer.
    /// </para>
    /// <para>
    /// It is no limit: a placed rest of an offer can be taken later and costs on top. Of two ways to pay, the smaller
    /// <c>Spent</c> is the better one only when both have the same <see cref="Received"/>.
    /// </para>
    /// </remarks>
    public XahauAmount? Spent { get; }

    /// <summary>
    /// What the sender of an offer, or the destination of a payment, receives; null unless <c>tesSUCCESS</c>, and zero
    /// for an offer that is only placed.
    /// </summary>
    /// <remarks>
    /// Where an offer of the sender's own is taken, this is what the transaction as a whole got, not what the balance of
    /// the sender gained: see <see cref="Spent"/>.
    /// </remarks>
    public XahauAmount? Received { get; }

    /// <summary>Offers that were taken, changed or removed, in the order of the ledger object id.</summary>
    public IReadOnlyList<XahauQuotedOffer> Offers { get; }

    /// <summary>
    /// Accounts whose XAH, owner count or number changes, with the values after the transaction, worked out without
    /// hooks: for <see cref="UncertainAccounts"/> XAH and owner count can end differently.
    /// </summary>
    public IReadOnlyList<XahauQuotedAccount> Accounts { get; }

    /// <summary>Lines that change, are made or deleted, with the final balances.</summary>
    public IReadOnlyList<XahauQuotedLine> Lines { get; }

    /// <summary>
    /// The reasons that the library knows of why the ledger may differ; empty when it knows none. That is no promise:
    /// another transaction can come first, and the market can be old.
    /// </summary>
    public IReadOnlyList<XahauReservation> Reservations { get; }

    /// <summary>
    /// Accounts whose XAH and owner count can end differently because of hooks, after this transaction and those before
    /// it in <see cref="RestsOn"/>. No reservation; a quote that rests on one of them has
    /// <see cref="XahauReservationKind.StateNotExact"/>. An account whose state a hook writes by a grant is not in it:
    /// see the remarks of <see cref="XahauQuote"/>.
    /// </summary>
    public IReadOnlyList<string> UncertainAccounts { get; }

    /// <summary>Amendments that were accepted by id and are enabled. No reservation.</summary>
    public IReadOnlyList<string> AcceptedAmendments { get; }

    /// <summary>
    /// What the loaded part gives, only with <see cref="XahauReservationKind.NotEnoughLoaded"/>: to show to a person,
    /// never to act on. Null also then, when the engine could not be run on that part, or a check before it could not be
    /// made.
    /// </summary>
    public XahauLoadedPart? LoadedPart { get; }

    /// <summary>
    /// This quote, or <see cref="XahauQuoteNotExactException"/> when a reservation is left that is not accepted here.
    /// </summary>
    /// <param name="accepted">What the caller takes on himself, for one account each.</param>
    /// <exception cref="ArgumentNullException">The list or one of its entries is null.</exception>
    /// <exception cref="XahauQuoteNotExactException">A reservation is left.</exception>
    public abstract XahauQuote RequireExact(params XahauAccepted[] accepted);

    /// <summary>
    /// <see cref="RequireExact"/>, and <see cref="XahauQuoteNotSuccessfulException"/> when the result is not
    /// <c>tesSUCCESS</c>. A partial success passes: see <see cref="XahauOfferQuote.IsFilled"/> and
    /// <see cref="XahauPaymentQuote.IsDeliveredInFull"/>. An offer passes also when nothing was taken and it was only
    /// placed: <see cref="Received"/> is then zero. It is not zero because the sender's own offers were taken: see
    /// <see cref="Spent"/>.
    /// </summary>
    /// <param name="accepted">What the caller takes on himself, for one account each.</param>
    /// <exception cref="ArgumentNullException">The list or one of its entries is null.</exception>
    /// <exception cref="XahauQuoteNotExactException">A reservation is left.</exception>
    /// <exception cref="XahauQuoteNotSuccessfulException">The result is not <c>tesSUCCESS</c>.</exception>
    public abstract XahauQuote RequireSuccess(params XahauAccepted[] accepted);

    /// <summary>
    /// The market for the next transaction of the same ledger. There is one also after a failure: call
    /// <see cref="RequireSuccess"/> on each step of a plan.
    /// </summary>
    /// <exception cref="InvalidOperationException">The result is not known.</exception>
    public XahauMarket After => _after ?? throw new InvalidOperationException(
        "Not enough was loaded to say what the transaction does, so there is no state after it.");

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
        Require(isNotLoaded == (EngineResult is null), "A quote has no result exactly when not enough was loaded.");
        Require(
            !isNotLoaded || (Reservations.All(r => r.Kind == XahauReservationKind.NotEnoughLoaded)
                && Offers.Count == 0 && Accounts.Count == 0 && Lines.Count == 0 && UncertainAccounts.Count == 0
                && _after is null),
            "A quote without a result says nothing about what would change.");
        Require(isNotLoaded || _after is not null, "A known result has the state after it.");
        Require(isNotLoaded || LoadedPart is null, "A loaded part is given only when not enough was loaded.");
        Require(
            IsSuccess == (Spent is not null) && IsSuccess == (Received is not null),
            "A success has its amounts, and nothing else has any.");
        Require(
            IsApplied != false || (Offers.Count == 0 && Accounts.Count == 0 && Lines.Count == 0),
            "What no ledger takes changes nothing.");
    }

    private protected static void Require(bool holds, string rule)
    {
        if (!holds)
            throw new InvalidOperationException(rule);
    }
}
