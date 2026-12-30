using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

using Xrpl.AddressCodec;
using Xrpl.Amounts;
using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Client.Json;
using Xrpl.Models.Ledger;
using Xrpl.Models.Methods;
using Xrpl.Models.Subscriptions;
using Xrpl.Models.Transactions;
using Xrpl.Utils.Hashes;

using static Xrpl.Models.Common.Common;

namespace EngineCompare;

/// <summary>
/// <c>FromNodeAsync</c> against a node that answers from a generated ledger: the snapshot it loads,
/// and the transaction on that snapshot.
/// </summary>
internal static class Loader
{
    internal static string Case(int number, int seed)
    {
        World world = Worlds.ToLoad(number, seed);
        Random random = new Random(seed);
        DexSnapshotOptions options = (number % 4) switch
        {
            1 => new DexSnapshotOptions { OwnerFundsFromBook = true },
            2 => new DexSnapshotOptions { BookDepth = random.Next(1, 40) },
            _ => null,
        };
        string input = Worlds.Describe(world) + "\nload " + (options?.BookDepth?.ToString(CultureInfo.InvariantCulture) ?? "") + " " +
            (options?.OwnerFundsFromBook == true);
        List<string> fields = new List<string>();
        IXrplClient client = DispatchProxy.Create<IXrplClient, FakeNode>();
        ((FakeNode)(object)client).Snapshot = world.Snapshot;
        try
        {
            Task<DexSnapshot> load = world.First switch
            {
                OfferCreate offer => DexSnapshot.FromNodeAsync(client, offer, options),
                Payment payment => DexSnapshot.FromNodeAsync(client, payment, options),
                PlainOffer plain => DexSnapshot.FromNodeAsync(client, plain.Account, plain.TakerPays.Asset, plain.TakerGets.Asset, options),
                _ => throw new InvalidOperationException("Not a transaction"),
            };
            DexSnapshot loaded = load.GetAwaiter().GetResult();
            ResultText.Write("loaded", loaded, null, fields);
            fields.AddRange(Program.AloneFields(loaded, world.First, Program.Rules(world.Rules)));
        }
        catch (Exception error)
        {
            fields.Add("loaded.throws=" + ResultText.Thrown(error));
        }

        return Program.Line("load-" + number.ToString("D5", CultureInfo.InvariantCulture), input, fields);
    }
}

/// <summary>
/// An <see cref="IXrplClient"/> with the requests the loader makes and nothing else. A proxy, so that
/// it implements the interface of both builds, whatever else each has.
/// </summary>
public class FakeNode : DispatchProxy
{
    private const string FeeSettings = "4BC50C9B0D8515D3EAAE1E74B29A95804346C491EE1A95BF25E4AAB854A6A651";

    /// <summary>The ledger the node answers from.</summary>
    public DexSnapshot Snapshot { get; set; }

    /// <inheritdoc />
    protected override object Invoke(MethodInfo targetMethod, object[] args)
    {
        object answer = targetMethod.Name switch
        {
            "Ledger" => Ledger(),
            "LedgerEntry" => Entry((LedgerEntryRequest)args[0]),
            "AccountInfo" => Account(((AccountInfoRequest)args[0]).Account),
            "AccountObjects" => Objects(((AccountObjectsRequest)args[0]).Account),
            "BookOffers" => Book((BookOffersRequest)args[0]),
            "AmmInfo" => Amm((AMMInfoRequest)args[0]),
            "LedgerData" => Data((LedgerDataRequest)args[0]),
            _ => throw new NotSupportedException("The fake node has no " + targetMethod.Name),
        };

        // Task<XrplResponse<T>>: the answer goes through the same JSON models a node's does.
        Type response = targetMethod.ReturnType.GetGenericArguments()[0];
        object result = JsonSerializer.Deserialize(JsonSerializer.Serialize(answer), response.GetGenericArguments()[0], XrplJsonOptions.Default);
        object envelope = response.GetConstructors().Single(c => c.GetParameters().Length == 7)
            .Invoke(new object[] { result, null, null, null, null, null, false });
        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(response).Invoke(null, new[] { envelope });
    }

    private static RippledException Missing(string error) => new RippledException(error, new ErrorResponse { Error = error });

    private static Dictionary<string, object> Object(params (string Name, object Value)[] members) =>
        members.Where(m => m.Value != null).ToDictionary(m => m.Name, m => m.Value);

    private static string Value(XrplAmount amount) => amount.ToString();

    private static object Money(XrplAmount amount)
    {
        IssuedCurrency asset = amount.Asset;
        if (!string.IsNullOrEmpty(asset.MptIssuanceId))
            return Object(("mpt_issuance_id", asset.MptIssuanceId), ("value", Value(amount)));
        return asset.Currency == "XRP"
            ? Value(amount)
            : Object(("currency", asset.Currency), ("issuer", asset.Issuer), ("value", Value(amount)));
    }

    private object Ledger() => Object(
        ("ledger", Object(("ledger_index", Snapshot.LedgerSequence.ToString(CultureInfo.InvariantCulture)), ("close_time", Snapshot.ParentCloseTime))),
        ("ledger_index", Snapshot.LedgerSequence));

    private static object Node(string index, Dictionary<string, object> node) => Object(("index", index), ("node", node));

    private object Entry(LedgerEntryRequest request)
    {
        if (request.RippleState is { } pair)
            return Node("", Line(pair.Addresses[0], pair.Addresses[1], pair.Currency));
        if (request.Offer is { } asked)
            return Node("", OfferNode(Hashes.HashOfferId(asked.Account, asked.Seq)));
        if (request.MptIssuance is { } id)
        {
            DexMptIssuance issuance = Snapshot.MptIssuances.FirstOrDefault(i => string.Equals(i.MptIssuanceId, id, StringComparison.OrdinalIgnoreCase)) ??
                throw Missing("entryNotFound");
            uint flags = (issuance.Locked ? (uint)MPTokenIssuanceFlags.MPTLocked : 0) |
                (issuance.RequireAuth ? (uint)MPTokenIssuanceFlags.MPTRequireAuth : 0) |
                (issuance.CanTrade ? (uint)MPTokenIssuanceFlags.MPTCanTrade : 0) |
                (issuance.CanTransfer ? (uint)MPTokenIssuanceFlags.MPTCanTransfer : 0);
            return Node("", Object(
                ("LedgerEntryType", "MPTokenIssuance"), ("Issuer", issuance.Issuer), ("Flags", flags),
                ("OutstandingAmount", issuance.OutstandingAmount.ToString(CultureInfo.InvariantCulture)),
                ("MaximumAmount", issuance.MaximumAmount?.ToString(CultureInfo.InvariantCulture)),
                ("TransferFee", issuance.TransferFee), ("DomainID", issuance.DomainId)));
        }

        if (request.MPToken is { } token)
        {
            DexMptHolding holding = Snapshot.MptHoldings.FirstOrDefault(h => h.Account == token.Account &&
                string.Equals(h.MptIssuanceId, token.MPTokenIssuanceID, StringComparison.OrdinalIgnoreCase)) ?? throw Missing("entryNotFound");
            uint flags = (holding.Locked ? (uint)MPTokenFlags.lsfMPTLocked : 0) | (holding.Authorized ? (uint)MPTokenFlags.lsfMPTAuthorized : 0);
            return Node("", Object(
                ("LedgerEntryType", "MPToken"), ("Account", holding.Account), ("MPTokenIssuanceID", holding.MptIssuanceId),
                ("MPTAmount", holding.Amount.ToString(CultureInfo.InvariantCulture)), ("Flags", flags)));
        }

        if (request.Credential is { } wanted)
        {
            DexCredential credential = Snapshot.Credentials.FirstOrDefault(c => c.Subject == wanted.Subject && c.Issuer == wanted.Issuer &&
                string.Equals(c.CredentialType, wanted.CredentialType, StringComparison.OrdinalIgnoreCase)) ?? throw Missing("entryNotFound");
            return Node("", CredentialNode(credential));
        }

        if (request.Index == FeeSettings)
        {
            return Node(request.Index, Object(
                ("LedgerEntryType", "FeeSettings"), ("ReserveBaseDrops", Snapshot.ReserveBase.ToString(CultureInfo.InvariantCulture)),
                ("ReserveIncrementDrops", Snapshot.ReserveIncrement.ToString(CultureInfo.InvariantCulture))));
        }

        if (request.Index != null)
        {
            if (Snapshot.Domains.FirstOrDefault(d => string.Equals(d.DomainId, request.Index, StringComparison.OrdinalIgnoreCase)) is { } domain)
            {
                return Node(request.Index, Object(
                    ("LedgerEntryType", "PermissionedDomain"), ("Owner", domain.Owner),
                    ("AcceptedCredentials", domain.AcceptedCredentials.Select(c => Accepted(c)).ToList())));
            }

            if (Snapshot.Credentials.FirstOrDefault(c => string.Equals(
                    Hashes.HashCredential(c.Subject, c.Issuer, c.CredentialType), request.Index, StringComparison.OrdinalIgnoreCase)) is { } presented)
            {
                return Node(request.Index, CredentialNode(presented));
            }

            return Node(request.Index, OfferNode(request.Index));
        }

        throw Missing("entryNotFound");
    }

    private static object Accepted(DexCredentialType type) =>
        Object(("Credential", Object(("Issuer", type.Issuer), ("CredentialType", type.CredentialType))));

    private static Dictionary<string, object> CredentialNode(DexCredential credential) => Object(
        ("LedgerEntryType", "Credential"), ("Subject", credential.Subject), ("Issuer", credential.Issuer),
        ("CredentialType", credential.CredentialType), ("Flags", credential.Accepted ? 0x00010000u : 0u), ("Expiration", credential.Expiration));

    private Dictionary<string, object> OfferNode(string index)
    {
        DexOffer offer = Snapshot.Offers.FirstOrDefault(o => string.Equals(o.Index, index, StringComparison.OrdinalIgnoreCase)) ??
            throw Missing("entryNotFound");
        Dictionary<string, object> node = OfferMembers(offer);
        node["LedgerEntryType"] = "Offer";
        return node;
    }

    private static Dictionary<string, object> OfferMembers(DexOffer offer) => Object(
        ("LedgerEntryType", "Offer"), ("index", offer.Index), ("Account", offer.Account), ("TakerPays", Money(offer.TakerPays)),
        ("TakerGets", Money(offer.TakerGets)), ("BookDirectory", new string('A', 48) + offer.Quality.Value.ToString("X16", CultureInfo.InvariantCulture)),
        ("Expiration", offer.Expiration), ("DomainID", offer.DomainId), ("Flags", offer.Hybrid ? (uint)OfferFlags.lsfHybrid : 0u));

    private Dictionary<string, object> Line(string account, string peer, string currency)
    {
        DexTrustLine line = Snapshot.TrustLines.FirstOrDefault(l => l.Balance.Asset.Currency == currency &&
            ((l.Account == account && l.Balance.Asset.Issuer == peer) || (l.Account == peer && l.Balance.Asset.Issuer == account))) ??
            throw Missing("entryNotFound");
        string first = line.Account, second = line.Balance.Asset.Issuer;
        bool firstIsLow = XrplCodec.DecodeAccountID(first).AsSpan().SequenceCompareTo(XrplCodec.DecodeAccountID(second)) < 0;
        string low = firstIsLow ? first : second, high = firstIsLow ? second : first;

        object Limit(XrplAmount? limit, string issuer) =>
            Object(("currency", currency), ("issuer", issuer), ("value", limit is { } value ? Value(value) : "0"));

        uint Flags(bool low_, bool noRipple, bool freeze, bool auth, bool reserve) =>
            (noRipple ? (uint)(low_ ? RippleStateFlags.lsfLowNoRipple : RippleStateFlags.lsfHighNoRipple) : 0) |
            (freeze ? (uint)(low_ ? RippleStateFlags.lsfLowFreeze : RippleStateFlags.lsfHighFreeze) : 0) |
            (auth ? (uint)(low_ ? RippleStateFlags.lsfLowAuth : RippleStateFlags.lsfHighAuth) : 0) |
            (reserve ? (uint)(low_ ? RippleStateFlags.lsfLowReserve : RippleStateFlags.lsfHighReserve) : 0);

        uint flags = Flags(firstIsLow, line.NoRipple, line.FrozenByAccount, line.Authorized, line.Reserve) |
            Flags(!firstIsLow, line.PeerNoRipple, line.Frozen, line.PeerAuthorized, line.PeerReserve) |
            (line.DeepFrozen ? (uint)RippleStateFlags.lsfLowDeepFreeze : 0);
        return Object(
            ("LedgerEntryType", "RippleState"),
            ("Balance", Object(("currency", currency), ("issuer", "rrrrrrrrrrrrrrrrrrrrBZbvji"), ("value", Value(firstIsLow ? line.Balance : -line.Balance)))),
            ("LowLimit", Limit(firstIsLow ? line.Limit : line.PeerLimit, low)),
            ("HighLimit", Limit(firstIsLow ? line.PeerLimit : line.Limit, high)),
            ("LowQualityIn", firstIsLow ? line.QualityIn : line.PeerQualityIn),
            ("LowQualityOut", firstIsLow ? line.QualityOut : line.PeerQualityOut),
            ("HighQualityIn", firstIsLow ? line.PeerQualityIn : line.QualityIn),
            ("HighQualityOut", firstIsLow ? line.PeerQualityOut : line.QualityOut),
            ("Flags", flags));
    }

    private object Account(string address)
    {
        DexAccount account = Snapshot.Accounts.FirstOrDefault(a => a.Address == address);
        DexAmmPool pool = Snapshot.Pools.FirstOrDefault(p => p.Account == address);
        if (account == null && pool == null)
            throw Missing("actNotFound");

        account ??= new DexAccount { Address = address };
        uint flags = (account.GlobalFreeze ? (uint)AccountRootFlags.lsfGlobalFreeze : 0) |
            (account.RequireAuth ? (uint)AccountRootFlags.lsfRequireAuth : 0) |
            (account.RequireDestinationTag ? (uint)AccountRootFlags.lsfRequireDestTag : 0) |
            (account.DepositAuth ? (uint)AccountRootFlags.lsfDepositAuth : 0) |
            (account.DefaultRipple ? (uint)AccountRootFlags.lsfDefaultRipple : 0) |
            (account.DisallowIncomingTrustline ? (uint)AccountRootFlags.lsfDisallowIncomingTrustline : 0);
        return Object(("account_data", Object(
            ("LedgerEntryType", "AccountRoot"), ("Account", address), ("Balance", account.Balance.ToString(CultureInfo.InvariantCulture)),
            ("OwnerCount", account.OwnerCount), ("Sequence", account.Sequence), ("Flags", flags), ("TransferRate", account.TransferRate),
            ("TickSize", account.TickSize), ("AMMID", pool == null ? null : new string('1', 64)))));
    }

    private object Objects(string address)
    {
        DexAccount account = Snapshot.Accounts.First(a => a.Address == address);
        List<object> objects = account.DepositPreauthorized
            .Select(other => (object)Object(("LedgerEntryType", "DepositPreauth"), ("Account", address), ("Authorize", other)))
            .Concat(account.DepositPreauthorizedCredentials.Select(set => (object)Object(
                ("LedgerEntryType", "DepositPreauth"), ("Account", address), ("AuthorizeCredentials", set.Select(c => Accepted(c)).ToList()))))
            .ToList();
        return Object(("account_objects", objects));
    }

    private static bool Same(TakerAmount asked, IssuedCurrency asset) =>
        !string.IsNullOrEmpty(asked.MptIssuanceId) || !string.IsNullOrEmpty(asset.MptIssuanceId)
            ? string.Equals(asked.MptIssuanceId, asset.MptIssuanceId, StringComparison.OrdinalIgnoreCase)
            : asked.Currency == asset.Currency && (asset.Currency == "XRP" || asked.Issuer == asset.Issuer);

    private IEnumerable<DexOffer> OfBook(Func<DexOffer, bool> pair, string domain) => Snapshot.Offers.Where(o => pair(o) &&
        (domain == null ? o.DomainId == null || o.Hybrid : string.Equals(o.DomainId, domain, StringComparison.OrdinalIgnoreCase)));

    private object Book(BookOffersRequest request)
    {
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        List<object> offers = new List<object>();
        foreach (DexOffer offer in OfBook(o => Same(request.TakerPays, o.TakerPays.Asset) && Same(request.TakerGets, o.TakerGets.Asset), request.Domain)
                     .OrderByDescending(o => o.Quality)
                     .Take((int)(request.Limit ?? 100)))
        {
            Dictionary<string, object> members = OfferMembers(offer);
            if (seen.Add(offer.Account) && Funds(offer.Account, offer.TakerGets.Asset) is { } funds)
                members["owner_funds"] = funds;
            offers.Add(members);
        }

        return Object(("offers", offers), ("ledger_index", Snapshot.LedgerSequence));
    }

    private string Funds(string owner, IssuedCurrency asset)
    {
        if (!string.IsNullOrEmpty(asset.MptIssuanceId))
        {
            return Snapshot.MptHoldings.FirstOrDefault(h => h.Account == owner &&
                string.Equals(h.MptIssuanceId, asset.MptIssuanceId, StringComparison.OrdinalIgnoreCase))?.Amount.ToString(CultureInfo.InvariantCulture);
        }

        if (asset.Currency == "XRP")
            return Snapshot.Accounts.FirstOrDefault(a => a.Address == owner)?.Balance.ToString(CultureInfo.InvariantCulture);

        DexTrustLine line = Snapshot.TrustLines.FirstOrDefault(l => l.Account == owner && l.Balance.Asset.Currency == asset.Currency &&
            l.Balance.Asset.Issuer == asset.Issuer);
        return line == null || line.Balance.IsNegative ? null : Value(line.Balance);
    }

    private object Amm(AMMInfoRequest request)
    {
        static bool Is(IssuedCurrency a, IssuedCurrency b) => XrplAmount.SameAsset(a, b);
        DexAmmPool pool = (request.AmmAccount != null
                ? Snapshot.Pools.FirstOrDefault(p => p.Account == request.AmmAccount)
                : Snapshot.Pools.FirstOrDefault(p => (Is(p.Balance.Asset, request.Asset) && Is(p.Balance2.Asset, request.Asset2)) ||
                    (Is(p.Balance.Asset, request.Asset2) && Is(p.Balance2.Asset, request.Asset)))) ?? throw Missing("actNotFound");
        object slot = pool.SlotExpiration is not { } expiration
            ? null
            : Object(
                ("account", pool.SlotAccount), ("discounted_fee", pool.DiscountedFee),
                ("expiration", new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(expiration)
                    .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
                ("auth_accounts", pool.SlotAuthAccounts.Select(a => Object(("account", a))).ToList()));
        return Object(("amm", Object(
            ("account", pool.Account), ("amount", Money(pool.Balance)), ("amount2", Money(pool.Balance2)),
            ("asset_frozen", pool.AssetFrozen), ("asset2_frozen", pool.Asset2Frozen), ("trading_fee", pool.TradingFee),
            ("auction_slot", slot),
            ("lp_token", Object(("currency", pool.LpTokenCurrency ?? "03" + new string('0', 38)), ("issuer", pool.Account), ("value", "1000"))))));
    }

    /// <summary>The quality directories of the book whose first key is the marker.</summary>
    private object Data(LedgerDataRequest request)
    {
        string marker = request.Marker.ToString();
        List<object> state = new List<object>();
        foreach (IGrouping<(string, string), DexOffer> book in Snapshot.Offers.GroupBy(o => (Key(o.TakerPays.Asset), Key(o.TakerGets.Asset))))
        {
            foreach (string domain in book.Select(o => o.DomainId).Append(null).Distinct())
            {
                DexOffer any = book.First();
                string prefix = BookPrefix(any.TakerPays.Asset, any.TakerGets.Asset, domain);
                if (!marker.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (IGrouping<ulong, DexOffer> directory in OfBook(o => (Key(o.TakerPays.Asset), Key(o.TakerGets.Asset)) == book.Key, domain)
                             .GroupBy(o => o.Quality.Value).OrderBy(g => g.Key))
                {
                    string index = prefix + directory.Key.ToString("X16", CultureInfo.InvariantCulture);
                    state.Add(Object(
                        ("LedgerEntryType", "DirectoryNode"), ("index", index), ("RootIndex", index),
                        ("Indexes", directory.Select(o => o.Index).ToList())));
                }
            }
        }

        return Object(("state", state), ("ledger_index", Snapshot.LedgerSequence));
    }

    private static string Key(IssuedCurrency asset) => asset.MptIssuanceId ?? asset.Currency + "/" + asset.Issuer;

    /// <summary><c>getBookBase</c> without its quality, as the node's index keys a book.</summary>
    private static string BookPrefix(IssuedCurrency @in, IssuedCurrency @out, string domain)
    {
        bool inMpt = !string.IsNullOrEmpty(@in.MptIssuanceId), outMpt = !string.IsNullOrEmpty(@out.MptIssuanceId);
        static string Currency(IssuedCurrency asset) => asset.Currency == "XRP"
            ? new string('0', 40)
            : asset.Currency.Length == 40 ? asset.Currency.ToUpperInvariant()
            : new string('0', 24) + Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes(asset.Currency)) + new string('0', 10);
        static string Issuer(IssuedCurrency asset) =>
            asset.Currency == "XRP" ? new string('0', 40) : Convert.ToHexString(XrplCodec.DecodeAccountID(asset.Issuer));

        string body = (inMpt, outMpt) switch
        {
            (false, false) => Currency(@in) + Currency(@out) + Issuer(@in) + Issuer(@out),
            (false, true) => "01" + Currency(@in) + @out.MptIssuanceId.ToUpperInvariant() + Issuer(@in),
            (true, false) => "02" + @in.MptIssuanceId.ToUpperInvariant() + Currency(@out) + Issuer(@out),
            _ => "03" + @in.MptIssuanceId.ToUpperInvariant() + @out.MptIssuanceId.ToUpperInvariant(),
        };
        string preimage = LedgerSpace.BookDir.LedgerSpaceHex() + body + (domain?.ToUpperInvariant() ?? string.Empty);
        return Convert.ToHexString(SHA512.HashData(Convert.FromHexString(preimage)), 0, 24);
    }
}
