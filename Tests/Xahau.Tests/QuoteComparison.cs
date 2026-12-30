using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;

using Xahau.Models.Common;
using Xahau.Models.Metadata;
using Xahau.Models.Transactions;
using Xahau.Quotes;

namespace Xahau.Tests
{
    /// <summary>
    /// What a quote said, held against what the ledger did, as the metadata of the transaction show it. Both ways: a
    /// change that only one side has is a difference.
    /// </summary>
    /// <remarks>
    /// The values are worked out here, from the JSON of the metadata, with numbers of this class. Nothing of the code that
    /// makes a quote is called. Not compared, because the metadata do not have it: the reason of an offer's change,
    /// <c>IsFilled</c> and <c>ForecastTotal</c>. Where one line of the sender can carry both assets of an offer, or of a
    /// payment to oneself, the balances show only what left less what came back: that difference is compared, and the two
    /// numbers themselves are for the case to say. <see cref="ComparesSpentAndReceivedApart"/> tells a caller without
    /// such numbers that it has to count the transaction as compared in part.
    /// </remarks>
    internal static class QuoteComparison
    {
        /// <summary>The differences, one line each; empty when there are none.</summary>
        internal static IReadOnlyList<string> Differences(XahauQuote quote, XahauTransactionResponse transaction)
        {
            List<string> found = new();
            XahauTransactionMetadata meta = transaction.Meta
                ?? throw new ArgumentException("The transaction has no metadata.", nameof(transaction));
            Ledger ledger = Ledger.Of(meta);

            Same(found, "EngineResult", quote.EngineResult, meta.TransactionResult);
            Same(found, "IsApplied", quote.IsApplied, true);
            Accounts(found, quote, ledger);
            Lines(found, quote, ledger);
            Offers(found, quote, ledger);
            Placed(found, quote, ledger, transaction.Account!);
            Amounts(found, quote, ledger, transaction);
            return found;
        }

        /// <summary>
        /// Whether <see cref="Differences"/> holds <c>Spent</c> and <c>Received</c> each against the ledger. It does not for
        /// an offer whose two assets one line of the sender can carry: the balances show their difference, and what the
        /// offers in the book gave and got does not give the two numbers to the last digit. A payment to oneself has its
        /// <c>Received</c> in the delivered amount, so there the two are known.
        /// </summary>
        internal static bool ComparesSpentAndReceivedApart(XahauTransactionResponse transaction)
        {
            if (transaction is not OfferCreateResponse offer || offer.Meta?.TransactionResult != "tesSUCCESS")
                return true;

            Assets gets = Assets.Of(offer.TakerGets!);
            Assets pays = Assets.Of(offer.TakerPays!);
            return !(gets.Currency == pays.Currency && (gets.Issuer == offer.Account || pays.Issuer == offer.Account));
        }

        // ----- accounts -----

        private static void Accounts(List<string> found, XahauQuote quote, Ledger ledger)
        {
            Dictionary<string, XahauQuotedAccount> quoted = quote.Accounts.ToDictionary(account => account.Account);
            foreach (AccountChange change in ledger.Accounts)
            {
                bool isUncertain = quote.UncertainAccounts.Contains(change.Account);
                if (!quoted.Remove(change.Account, out XahauQuotedAccount? one))
                {
                    if (!isUncertain || change.SequenceChanged || change.IsNew || change.IsDeleted)
                        found.Add($"account {change.Account}: only the ledger changes it");
                    continue;
                }

                string name = $"account {change.Account}";
                if (change.IsDeleted)
                    found.Add($"{name}: the ledger deletes it");
                Same(found, $"{name} IsNew", one.IsNew, change.IsNew);
                Same(found, $"{name} Sequence", one.Sequence, change.Sequence);
                if (isUncertain)
                    continue;
                Same(found, $"{name} BalanceBefore", Drops(one.BalanceBefore), change.BalanceBefore);
                Same(found, $"{name} Balance", Drops(one.Balance), change.Balance);
                Same(found, $"{name} OwnerCount", one.OwnerCount, change.OwnerCount);
            }

            // For an uncertain account the quote may name a change of XAH or of the owner count that the ledger does not have.
            foreach (XahauQuotedAccount one in quoted.Values
                .Where(one => one.IsNew || !quote.UncertainAccounts.Contains(one.Account)))
            {
                found.Add($"account {one.Account}: only the quote changes it");
            }
        }

        // ----- lines -----

        private static void Lines(List<string> found, XahauQuote quote, Ledger ledger)
        {
            Dictionary<(string, string, string), XahauQuotedLine> quoted = quote.Lines
                .ToDictionary(line => (line.Account, line.Peer, Currency(line.Currency)));
            foreach (LineChange change in ledger.Lines)
            {
                string name = $"line {change.Low} {change.High} {change.Currency}";
                if (!quoted.Remove((change.Low, change.High, change.Currency), out XahauQuotedLine? one))
                {
                    found.Add($"{name}: only the ledger changes it");
                    continue;
                }

                Same(found, $"{name} BalanceBefore", Value(one.BalanceBefore), change.Before);
                Same(found, $"{name} Balance", Value(one.Balance), change.After);
                if (change.Before is not null && change.After is not null && change.OtherChange is { } other)
                    found.Add($"{name}: the ledger also changes {other}");
            }

            foreach ((string low, string high, string currency) in quoted.Keys)
                found.Add($"line {low} {high} {currency}: only the quote changes it");
        }

        // ----- offers -----

        private static void Offers(List<string> found, XahauQuote quote, Ledger ledger)
        {
            Dictionary<string, XahauQuotedOffer> quoted = quote.Offers
                .ToDictionary(offer => offer.OfferId.ToUpperInvariant());
            foreach (OfferChangeSeen change in ledger.Offers)
            {
                string name = $"offer {change.Id}";
                if (!quoted.Remove(change.Id, out XahauQuotedOffer? one))
                {
                    found.Add($"{name}: only the ledger changes it");
                    continue;
                }

                Same(found, $"{name} Owner", one.Owner, change.Owner);
                Same(found, $"{name} TakerPays", Asset(one.TakerPays), change.IsDeleted ? null : change.Pays);
                Same(found, $"{name} TakerGets", Asset(one.TakerGets), change.IsDeleted ? null : change.Gets);
                Same(found, $"{name} Paid", Asset(one.Paid), change.Gave);
                Same(found, $"{name} Received", Asset(one.Received), change.Got);
            }

            foreach (string id in quoted.Keys)
                found.Add($"offer {id}: only the quote changes it");
        }

        private static void Placed(List<string> found, XahauQuote quote, Ledger ledger, string sender)
        {
            XahauPlacedOffer? placed = (quote as XahauOfferQuote)?.Placed;
            List<OfferMade> made = ledger.Made.ToList();
            if (placed is not null)
            {
                int at = made.FindIndex(one => one.Id == placed.OfferId.ToUpperInvariant());
                if (at < 0)
                {
                    found.Add($"placed offer {placed.OfferId}: only the quote has it");
                }
                else
                {
                    OfferMade one = made[at];
                    made.RemoveAt(at);
                    Same(found, "Placed owner", sender, one.Owner);
                    Same(found, "Placed TakerPays", Asset(placed.TakerPays), one.Pays);
                    Same(found, "Placed TakerGets", Asset(placed.TakerGets), one.Gets);
                    Same(found, "Placed Quality", placed.Quality.Value, one.Quality);
                }
            }

            foreach (OfferMade one in made)
                found.Add($"placed offer {one.Id}: only the ledger has it");
        }

        // ----- what the sender spends and receives -----

        private static void Amounts(List<string> found, XahauQuote quote, Ledger ledger, XahauTransactionResponse transaction)
        {
            if (quote.EngineResult != "tesSUCCESS" || ledger.Result != "tesSUCCESS")
            {
                Same(found, "Spent", Asset(quote.Spent), null);
                Same(found, "Received", Asset(quote.Received), null);
                return;
            }

            string sender = transaction.Account!;
            BigInteger fee = BigInteger.Parse(transaction.Fee!.Value, CultureInfo.InvariantCulture);
            List<OfferChangeSeen> own = ledger.Offers.Where(offer => offer.Owner == sender).ToList();
            switch (transaction)
            {
                case OfferCreateResponse offer:
                {
                    Assets gets = Assets.Of(offer.TakerGets!);
                    Assets pays = Assets.Of(offer.TakerPays!);
                    // Its own token is on as many lines as it has holders, and any of them counts.
                    bool anyGets = gets.Issuer == sender;
                    bool anyPays = pays.Issuer == sender;
                    if (gets.Currency == pays.Currency && (anyGets || anyPays))
                    {
                        Net(found, quote, gets, pays, WithOwnOffers(
                            ledger.Flow(sender, gets, anyIssuer: true, fee), own, gets, anyGets, pays, anyPays));
                        break;
                    }
                    Number spent = ledger.Flow(sender, gets, anyGets, fee);
                    Number received = ledger.Flow(sender, pays, anyPays, fee).Negated();
                    foreach (OfferChangeSeen one in own)
                    {
                        if (gets.Takes(one.Got!.Asset, anyGets))
                            spent = spent.Plus(one.Got.Value);
                        if (pays.Takes(one.Gave!.Asset, anyPays))
                            received = received.Plus(one.Gave.Value);
                    }
                    Same(found, "Spent", Asset(quote.Spent), new Held(gets, spent.Cut()));
                    Same(found, "Received", Asset(quote.Received), new Held(pays, received.Cut()));
                    break;
                }
                case PaymentResponse payment:
                {
                    XahauAmount source = payment.SendMax ?? payment.Amount!;
                    Assets assets = Assets.Of(source);
                    // Without a SendMax, or with one in the sender's own name, any of its tokens of the code pays.
                    bool any = payment.SendMax is null || assets.Issuer == sender;
                    XahauAmount? delivered = transaction.Meta!.DeliveredAmount?.Amount;
                    if (delivered is null)
                    {
                        found.Add("Received: the metadata have no delivered amount");
                        break;
                    }
                    Same(found, "Received", Asset(quote.Received), Asset(delivered));
                    bool isWhole = Number.Parse(delivered.Value).IsAtLeast(Number.Parse(payment.Amount!.Value));
                    Same(found, "IsDeliveredInFull", (quote as XahauPaymentQuote)?.IsDeliveredInFull, isWhole);

                    Assets wanted = Assets.Of(payment.Amount!);
                    if (payment.Destination == sender && assets.Issuer is not null && assets.Currency == wanted.Currency
                        && (any || assets.Issuer == wanted.Issuer || wanted.Issuer == sender))
                    {
                        // An Amount that names the sender as issuer is any of its tokens of the code.
                        Net(found, quote, assets, wanted, WithOwnOffers(
                            ledger.Flow(sender, assets, anyIssuer: true, fee), own, assets, any,
                            wanted, wanted.Issuer == sender));
                        break;
                    }

                    Number spent = ledger.Flow(sender, assets, any, fee);
                    foreach (OfferChangeSeen one in own)
                    {
                        if (assets.Takes(one.Got!.Asset, any))
                            spent = spent.Plus(one.Got.Value);
                    }
                    Same(found, "Spent", Asset(quote.Spent), new Held(assets, spent.Cut()));
                    break;
                }
                default:
                    found.Add($"a {transaction.TransactionType} is neither an offer nor a payment");
                    break;
            }
        }

        // What left the lines, with what the sender's own offers got of the given asset and without what they gave of
        // the received one: the totals that the transaction paid and got, as with any other offer.
        private static Number WithOwnOffers(
            Number net, List<OfferChangeSeen> own, Assets given, bool anyGiven, Assets received, bool anyReceived)
        {
            foreach (OfferChangeSeen one in own)
            {
                if (given.Takes(one.Got.Asset, anyGiven))
                    net = net.Plus(one.Got.Value);
                if (received.Takes(one.Gave.Asset, anyReceived))
                    net = net.Minus(one.Gave.Value);
            }
            return net.Cut();
        }

        // One line for both assets: what the quote spends less what it gets is what the lines of the code have less.
        private static void Net(List<string> found, XahauQuote quote, Assets given, Assets got, Number net)
        {
            Held? spent = Asset(quote.Spent);
            Held? received = Asset(quote.Received);
            if (spent is null || received is null)
            {
                found.Add("Spent and Received: the quote lacks one");
                return;
            }

            Same(found, "Spent asset", spent.Asset, given);
            Same(found, "Received asset", received.Asset, got);
            Same(found, "Spent less Received", spent.Value.Minus(received.Value), net);
        }

        private static void Same<T>(List<string> found, string what, T quoted, T ledger)
        {
            if (!EqualityComparer<T>.Default.Equals(quoted, ledger))
                found.Add($"{what}: quote {Text(quoted)}, ledger {Text(ledger)}");
        }

        private static string Text(object? value) => value?.ToString() ?? "none";

        // ----- the values of a quote -----

        private static Number Drops(XahauAmount amount) => Number.Parse(amount.Value);

        private static Number? Value(XahauAmount? amount) => amount is null ? null : Number.Parse(amount.Value);

        private static Held? Asset(XahauAmount? amount)
            => amount is null ? null : new Held(Assets.Of(amount), Number.Parse(amount.Value));

        /// <summary>A currency in its 40 digits, so that both spellings are one.</summary>
        private static string Currency(string code)
            => code.Length == 3
                ? new string('0', 24) + Convert.ToHexString(Encoding.ASCII.GetBytes(code)) + new string('0', 10)
                : code.ToUpperInvariant();

        /// <summary>XAH when the issuer is null.</summary>
        private sealed record Assets(string? Currency, string? Issuer)
        {
            internal static Assets Xah { get; } = new(null, null);

            internal static Assets Of(XahauAmount amount)
                => amount.IsNative ? Xah : new Assets(QuoteComparison.Currency(amount.Currency), amount.Issuer);

            /// <summary>Whether an amount of the other asset counts as one of this; any issuer of the code if asked for.</summary>
            internal bool Takes(Assets other, bool anyIssuer)
                => Currency == other.Currency && (anyIssuer || Issuer == other.Issuer);

            public override string ToString() => Issuer is null ? "drops" : $"{Currency}/{Issuer}";
        }

        private sealed record Held(Assets Asset, Number Value)
        {
            public override string ToString() => $"{Value} {Asset}";
        }

        /// <summary>A decimal number with as many digits as it needs, written in one way: no zeros at its end.</summary>
        private readonly record struct Number
        {
            private Number(BigInteger units, int exponent)
            {
                while (!units.IsZero && (units % 10).IsZero)
                {
                    units /= 10;
                    exponent++;
                }
                Units = units;
                Exponent = units.IsZero ? 0 : exponent;
            }

            private BigInteger Units { get; }

            private int Exponent { get; }

            internal static Number Zero => default;

            internal static Number Parse(string text)
            {
                int at = text.IndexOfAny(['e', 'E']);
                int exponent = at < 0 ? 0 : int.Parse(text.AsSpan(at + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                string digits = at < 0 ? text : text[..at];
                int point = digits.IndexOf('.');
                if (point >= 0)
                {
                    exponent -= digits.Length - point - 1;
                    digits = digits.Remove(point, 1);
                }
                return new Number(
                    BigInteger.Parse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), exponent);
            }

            internal Number Negated() => new(-Units, Exponent);

            internal Number Plus(Number other)
            {
                int exponent = Math.Min(Exponent, other.Exponent);
                return new Number(At(exponent) + other.At(exponent), exponent);
            }

            internal Number Minus(Number other) => Plus(other.Negated());

            internal bool IsAtLeast(Number other)
            {
                int exponent = Math.Min(Exponent, other.Exponent);
                return At(exponent) >= other.At(exponent);
            }

            /// <summary>The first 16 digits, as many as an amount has: cut toward zero.</summary>
            internal Number Cut()
            {
                BigInteger units = Units;
                int exponent = Exponent;
                while (BigInteger.Abs(units) >= BigInteger.Pow(10, 16))
                {
                    units /= 10;
                    exponent++;
                }
                return new Number(units, exponent);
            }

            private BigInteger At(int exponent) => Units * BigInteger.Pow(10, Exponent - exponent);

            public override string ToString()
                => Exponent == 0 ? Units.ToString(CultureInfo.InvariantCulture) : string.Create(CultureInfo.InvariantCulture, $"{Units}e{Exponent}");
        }

        // ----- the metadata -----

        private sealed record AccountChange(
            string Account, bool IsNew, bool IsDeleted, bool SequenceChanged, Number BalanceBefore, Number Balance,
            uint OwnerCount, uint Sequence);

        // Balances as the low account sees them; a null one is a line that is not there before or after.
        private sealed record LineChange(
            string Low, string High, string Currency, Number? Before, Number? After, string? OtherChange);

        private sealed record OfferChangeSeen(
            string Id, string Owner, bool IsDeleted, Held Pays, Held Gets, Held Got, Held Gave);

        private sealed record OfferMade(string Id, string Owner, Held Pays, Held Gets, ulong Quality);

        private sealed class Ledger
        {
            internal string? Result { get; private init; }

            internal List<AccountChange> Accounts { get; } = new();

            internal List<LineChange> Lines { get; } = new();

            internal List<OfferChangeSeen> Offers { get; } = new();

            internal List<OfferMade> Made { get; } = new();

            internal static Ledger Of(XahauTransactionMetadata meta)
            {
                Ledger ledger = new() { Result = meta.TransactionResult };
                foreach (AffectedNode node in meta.AffectedNodes ?? [])
                {
                    bool isNew = node.Kind == AffectedNodeKind.Created;
                    bool isDeleted = node.Kind == AffectedNodeKind.Deleted;
                    Fields now = new(isNew ? node.NewFields?.Json : node.FinalFields?.Json);
                    Fields before = new(node.PreviousFields?.Json);
                    switch (node.LedgerEntryTypeName)
                    {
                        case "AccountRoot":
                            ledger.Account(now, before, isNew, isDeleted);
                            break;
                        case "RippleState":
                            ledger.Line(now, before, isNew, isDeleted);
                            break;
                        case "Offer" when isNew:
                            string directory = now.Text("BookDirectory")!;
                            ledger.Made.Add(new OfferMade(
                                node.LedgerIndex!.ToUpperInvariant(), now.Text("Account")!, now.Amount("TakerPays")!,
                                now.Amount("TakerGets")!,
                                ulong.Parse(directory.AsSpan(directory.Length - 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
                            break;
                        case "Offer":
                            ledger.Offer(node.LedgerIndex!.ToUpperInvariant(), now, before, isDeleted);
                            break;
                    }
                }
                return ledger;
            }

            private void Account(Fields now, Fields before, bool isNew, bool isDeleted)
            {
                // A node without one of these was touched for something that a quote does not say, such as its thread.
                if (!isNew && !isDeleted && !before.Has("Balance") && !before.Has("OwnerCount") && !before.Has("Sequence"))
                    return;

                Number balance = Number.Parse(now.Text("Balance") ?? "0");
                Number was = isNew ? Number.Zero : before.Text("Balance") is { } text ? Number.Parse(text) : balance;
                Accounts.Add(new AccountChange(
                    now.Text("Account")!, isNew, isDeleted, before.Has("Sequence"), was, balance,
                    now.Number("OwnerCount") ?? 0, now.Number("Sequence") ?? 0));
            }

            private void Line(Fields now, Fields before, bool isNew, bool isDeleted)
            {
                if (!isNew && !isDeleted && !before.Has("Balance") && !before.Has("Flags"))
                {
                    if (before.Has("LockedBalance") || before.Has("LockCount"))
                        Lines.Add(Changed(Number.Zero, Number.Zero, "its lock"));
                    return;
                }

                // A new line without a balance field holds nothing.
                Number balance = now.Amount("Balance")?.Value ?? Number.Zero;
                Number was = before.Amount("Balance")?.Value ?? balance;
                string? other = before.Has("LockedBalance") || before.Has("LockCount") ? "its lock"
                    : before.Has("LowLimit") || before.Has("HighLimit") ? "a limit"
                    : null;
                Lines.Add(Changed(isNew ? null : was, isDeleted ? null : balance, other));

                LineChange Changed(Number? earlier, Number? later, string? change)
                {
                    Held low = now.Amount("LowLimit")!;
                    Held high = now.Amount("HighLimit")!;
                    return new LineChange(low.Asset.Issuer!, high.Asset.Issuer!, low.Asset.Currency!, earlier, later, change);
                }
            }

            private void Offer(string id, Fields now, Fields before, bool isDeleted)
            {
                Held pays = now.Amount("TakerPays")!;
                Held gets = now.Amount("TakerGets")!;
                Held paysBefore = before.Amount("TakerPays") ?? pays;
                Held getsBefore = before.Amount("TakerGets") ?? gets;
                // Its owner got what left TakerPays and gave what left TakerGets.
                Offers.Add(new OfferChangeSeen(
                    id, now.Text("Account")!, isDeleted, pays, gets,
                    new Held(pays.Asset, paysBefore.Value.Minus(pays.Value).Cut()),
                    new Held(gets.Asset, getsBefore.Value.Minus(gets.Value).Cut())));
            }

            /// <summary>
            /// What left the account in this asset, the fee apart: its XAH before less after, or the sum over its lines of
            /// the code of what it held before less what it holds after.
            /// </summary>
            internal Number Flow(string account, Assets asset, bool anyIssuer, BigInteger fee)
            {
                if (asset.Issuer is null)
                {
                    AccountChange root = Accounts.Single(one => one.Account == account);
                    return root.BalanceBefore.Minus(root.Balance).Minus(Number.Parse(fee.ToString(CultureInfo.InvariantCulture)));
                }

                Number sum = Number.Zero;
                foreach (LineChange line in Lines)
                {
                    bool isLow = line.Low == account;
                    string peer = isLow ? line.High : line.Low;
                    if ((!isLow && line.High != account) || line.Currency != asset.Currency || (!anyIssuer && peer != asset.Issuer))
                        continue;

                    Number change = (line.Before ?? Number.Zero).Minus(line.After ?? Number.Zero);
                    sum = sum.Plus(isLow ? change : change.Negated());
                }
                return sum;
            }
        }

        /// <summary>The fields of one part of a node of the metadata, from their JSON.</summary>
        private readonly struct Fields(JsonElement? json)
        {
            internal bool Has(string name) => json is { } value && value.TryGetProperty(name, out _);

            internal string? Text(string name)
                => json is { } value && value.TryGetProperty(name, out JsonElement member) ? member.GetString() : null;

            internal uint? Number(string name)
                => json is { } value && value.TryGetProperty(name, out JsonElement member) ? member.GetUInt32() : null;

            internal Held? Amount(string name)
            {
                if (json is not { } value || !value.TryGetProperty(name, out JsonElement member))
                    return null;
                if (member.ValueKind == JsonValueKind.String)
                    return new Held(Assets.Xah, QuoteComparison.Number.Parse(member.GetString()!));
                return new Held(
                    new Assets(
                        Currency(member.GetProperty("currency").GetString()!), member.GetProperty("issuer").GetString()),
                    QuoteComparison.Number.Parse(member.GetProperty("value").GetString()!));
            }
        }
    }
}
