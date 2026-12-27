using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

using Xrpl.AddressCodec;
using Xrpl.Amounts;
using Xrpl.Models.Common;
using Xrpl.Models.Transactions;
using Xrpl.Utils.Hashes;

using static Xrpl.Models.Common.Common;

namespace EngineCompare;

/// <summary>An offer placed by the positional overload of <c>OfferCreateCrossing.Cross</c>.</summary>
internal sealed record PlainOffer(string Account, XrplAmount TakerPays, XrplAmount TakerGets, ulong Fee, OfferCreateFlags Flags);

/// <summary>One case: a ledger, two transactions, the second against what the first leaves, and the rules.</summary>
internal sealed record World(string Id, DexSnapshot Snapshot, object First, object Second, string Rules)
{
    /// <summary>What the inputs have that a correction of the engine may turn on, to explain a difference by.</summary>
    internal string Tags()
    {
        object[] both = { First, Second };
        List<string> tags = new List<string>();
        if (both.Any(t => t is OfferCreate { TicketSequence: not null } or Payment { TicketSequence: not null }))
            tags.Add("ticket");
        if (both.Any(t => t is OfferCreate { OfferSequence: not null }))
            tags.Add("cancel");
        if (both.Any(t => t is OfferCreate offer && (offer.Delegate != null || offer.Sponsor != null)))
            tags.Add("offer-fee-payer");
        if (both.Any(t => t is Payment payment && (payment.Delegate != null || payment.Sponsor != null)))
            tags.Add("payment-fee-payer");
        if (Snapshot.Credentials.Any(c => c.Expiration <= Snapshot.ParentCloseTime))
            tags.Add("expired-credential");
        if (Snapshot.PartialBooks.Count > 0)
            tags.Add("partial-book");
        return string.Join(",", tags);
    }
}

/// <summary>
/// Inputs made from a seed alone. Prices and book qualities are computed here and no crossing or
/// flow is run; amounts are read by <c>XrplAmount.Parse</c> and ids by <c>Hashes</c> of the build,
/// so the hash of what was generated is compared first: two builds that parse differently fail there.
/// </summary>
internal static partial class Worlds
{
    internal const uint CloseTime = 800_000_000;
    private const ulong ReserveBase = 1_000_000;
    private const ulong ReserveIncrement = 200_000;
    private const string CredentialType = "4B5943";
    private const string SecondCredentialType = "414D4C";
    private static readonly string Domain = new string('A', 64);

    internal static readonly string[] RuleSets = { "none", "newest", "mainnet", "off" };

    /// <summary>Shares of the classes, in the order the cases are numbered.</summary>
    private static readonly (string Name, int Percent)[] Classes =
    {
        ("offer", 30), ("bridge", 15), ("pay", 25), ("lines", 10), ("amm", 5), ("mpt", 5), ("domain", 5), ("reserve", 5),
    };

    internal static string ClassOf(int number, int cases)
    {
        long end = 0;
        foreach ((string name, int percent) in Classes)
        {
            end += percent;
            if (number * 100L < end * cases)
                return name;
        }

        return Classes[^1].Name;
    }

    internal static World Make(int number, int cases, int seed)
    {
        string name = ClassOf(number, cases);
        Random random = new Random(seed);
        string rules = RuleSets[number % RuleSets.Length];
        Builder world = new Builder(random, (uint)number + 1);
        (object first, object second) = name switch
        {
            "offer" => Offer(world),
            "bridge" => Bridge(world),
            "pay" => Pay(world),
            "lines" => Lines(world),
            "amm" => Amm(world),
            "mpt" => Mpt(world, rules),
            "domain" => DomainCase(world),
            _ => Reserve(world),
        };

        return new World(name + "-" + number.ToString("D5", CultureInfo.InvariantCulture), world.Build(), first, second, rules);
    }

    // ---- assets and accounts ----

    internal static string Address(string name) =>
        XrplCodec.EncodeAccountID(SHA256.HashData(Encoding.UTF8.GetBytes(name)).Take(20).ToArray());

    private static readonly string Taker = Address("taker");
    private static readonly string Other = Address("other");
    private static readonly string Dest = Address("destination");
    private static readonly string Newcomer = Address("newcomer");
    private static readonly string Sponsor = Address("sponsor");
    private static readonly string Middle1 = Address("middle1");
    private static readonly string Middle2 = Address("middle2");
    private static readonly string CredentialIssuer = Address("credentials");

    private sealed class Asset
    {
        internal IssuedCurrency Currency;

        /// <summary>What one unit is worth in XRP, which sets the prices of a book.</summary>
        internal decimal Value;

        internal string Issuer => Currency.Issuer;

        internal bool IsXrp => Currency.Currency == "XRP";

        internal bool IsMpt => !string.IsNullOrEmpty(Currency.MptIssuanceId);

        internal XrplAmount Of(decimal value)
        {
            string text = IsXrp ? Math.Round(value * 1_000_000m).ToString("0", CultureInfo.InvariantCulture)
                : IsMpt ? Math.Round(value).ToString("0", CultureInfo.InvariantCulture)
                : Math.Round(value, 8).ToString("0.########", CultureInfo.InvariantCulture);
            return XrplAmount.Parse(Currency, text);
        }

        internal XrplAmount Parse(string text) => XrplAmount.Parse(Currency, text);
    }

    private static readonly Asset Xrp = new Asset { Currency = new IssuedCurrency { Currency = "XRP" }, Value = 1m };

    private static Asset Token(string currency, string gateway, decimal value) =>
        new Asset { Currency = new IssuedCurrency { Currency = currency, Issuer = Address(gateway) }, Value = value };

    private static readonly Asset Usd = Token("USD", "gw1", 2m);
    private static readonly Asset Eur = Token("EUR", "gw2", 2.2m);
    private static readonly Asset Gbp = Token("GBP", "gw3", 2.5m);
    private static readonly Asset[] Tokens = { Usd, Eur, Gbp };

    private static Asset Mpt(int sequence, string gateway, decimal value)
    {
        byte[] account = SHA256.HashData(Encoding.UTF8.GetBytes(gateway)).Take(20).ToArray();
        string id = sequence.ToString("X8", CultureInfo.InvariantCulture) + Convert.ToHexString(account);
        return new Asset { Currency = new IssuedCurrency { MptIssuanceId = id }, Value = value };
    }

    private static readonly Asset Mpt1 = Mpt(1, "gw1", 0.01m);
    private static readonly Asset Mpt2 = Mpt(1, "gw2", 0.02m);

    private sealed class Account
    {
        internal string Address;
        internal ulong Balance = 100_000_000_000;
        internal uint ExtraOwners;
        internal uint Sequence = 100;
        internal uint TransferRate;
        internal byte TickSize;
        internal bool GlobalFreeze, RequireAuth, DefaultRipple, DisallowIncoming, DestTag, DepositAuth;
        internal List<string> Preauthorized = new List<string>();
        internal List<IReadOnlyList<DexCredentialType>> PreauthorizedCredentials = new List<IReadOnlyList<DexCredentialType>>();
        internal uint NextOffer = 1;
    }

    private sealed class Line
    {
        internal string Holder;
        internal Asset Asset;
        internal decimal Balance;
        internal string Limit = "1000000000";
        internal string PeerLimit;
        internal uint QualityIn, QualityOut, PeerQualityIn, PeerQualityOut;
        internal bool NoRipple, PeerNoRipple, Frozen, FrozenByAccount, DeepFrozen, Authorized, PeerAuthorized;
    }

    private sealed class Offering
    {
        internal string Owner;
        internal Asset PaysAsset, GetsAsset;
        internal XrplAmount Pays, Gets;
        internal uint Sequence;
        internal uint? Expiration;
        internal string DomainId;
        internal bool Hybrid;
        internal ulong Quality;
    }

    private sealed class Builder
    {
        internal readonly Random Random;
        private readonly uint _ledger;
        private readonly Dictionary<string, Account> _accounts = new Dictionary<string, Account>(StringComparer.Ordinal);
        private readonly List<Account> _order = new List<Account>();
        private readonly List<Line> _lines = new List<Line>();
        internal readonly List<Offering> Offers = new List<Offering>();
        internal readonly List<DexAmmPool> Pools = new List<DexAmmPool>();
        internal readonly List<DexMptIssuance> Issuances = new List<DexMptIssuance>();
        internal readonly List<DexMptHolding> Holdings = new List<DexMptHolding>();
        internal readonly List<DexDomain> Domains = new List<DexDomain>();
        internal readonly List<DexCredential> Credentials = new List<DexCredential>();

        /// <summary>
        /// Set for the classes added after the first ones: the snapshot also has what those never set.
        /// </summary>
        internal bool Extras;

        internal Builder(Random random, uint ledger)
        {
            Random = random;
            _ledger = ledger;
        }

        internal bool Chance(int percent) => Random.Next(100) < percent;

        internal T Pick<T>(params T[] choices) => choices[Random.Next(choices.Length)];

        internal decimal Between(double low, double high, int digits = 6) =>
            Math.Round((decimal)(low + Random.NextDouble() * (high - low)), digits);

        internal Account Of(string address)
        {
            if (!_accounts.TryGetValue(address, out Account account))
            {
                account = new Account { Address = address };
                _accounts.Add(address, account);
                _order.Add(account);
            }

            return account;
        }

        /// <summary>The objects the account owns, as far as the world is made.</summary>
        internal uint Owned(string address) =>
            (uint)(_lines.Count(l => l.Holder == address) + Offers.Count(o => o.Owner == address) + Holdings.Count(h => h.Account == address) +
                Credentials.Count(c => (c.Accepted ? c.Subject : c.Issuer) == address)) +
            Of(address).ExtraOwners;

        /// <summary>The holder's line in the asset, made on first use.</summary>
        internal Line Trust(string holder, Asset asset, decimal balance = 0)
        {
            Line line = _lines.Find(l => l.Holder == holder && l.Asset == asset);
            if (line == null)
            {
                Of(holder);
                Of(asset.Issuer);
                line = new Line { Holder = holder, Asset = asset, Balance = balance };
                _lines.Add(line);
            }

            return line;
        }

        internal Offering Offer(string owner, Asset paysAsset, Asset getsAsset, XrplAmount pays, XrplAmount gets, string domain = null)
        {
            Account account = Of(owner);
            Offering offer = new Offering
            {
                Owner = owner,
                PaysAsset = paysAsset,
                GetsAsset = getsAsset,
                Pays = pays,
                Gets = gets,
                Sequence = account.NextOffer++,
                DomainId = domain,
                Quality = QualityOf(pays, gets),
            };
            Offers.Add(offer);
            return offer;
        }

        /// <summary>The quality of the book directory: pays over gets to sixteen digits, cut, as the node's index holds it.</summary>
        private static ulong QualityOf(XrplAmount pays, XrplAmount gets)
        {
            BigInteger numerator = pays.Value.Mantissa;
            BigInteger denominator = gets.Value.Mantissa;
            if (numerator.IsZero || denominator.IsZero)
                return 0;

            int exponent = pays.Value.Exponent - gets.Value.Exponent - 40;
            BigInteger quotient = numerator * BigInteger.Pow(10, 40) / denominator;
            BigInteger low = BigInteger.Pow(10, 15);
            BigInteger high = low * 10;
            while (quotient >= high)
            {
                quotient /= 10;
                exponent++;
            }

            while (quotient < low)
            {
                quotient *= 10;
                exponent--;
            }

            return ((ulong)(exponent + 100) << 56) | (ulong)quotient;
        }

        internal DexSnapshot Build(bool mayBePartial = true)
        {
            // Each book in book order: better quality first, and in the order placed within one.
            List<DexOffer> offers = Offers
                .GroupBy(o => (o.PaysAsset, o.GetsAsset, o.DomainId))
                .SelectMany(book => book.OrderBy(o => o.Quality))
                .Select(o => new DexOffer
                {
                    Index = Hashes.HashOfferId(o.Owner, o.Sequence),
                    Account = o.Owner,
                    TakerPays = o.Pays,
                    TakerGets = o.Gets,
                    Quality = new XrplQuality(o.Quality),
                    Expiration = o.Expiration,
                    DomainId = o.DomainId,
                    Hybrid = o.Hybrid,
                })
                .ToList();

            List<DexTrustLine> lines = _lines.Select(l => new DexTrustLine
            {
                Account = l.Holder,
                Balance = l.Asset.Of(l.Balance),
                Limit = l.Limit == null ? null : l.Asset.Parse(l.Limit),
                PeerLimit = l.PeerLimit == null ? null : l.Asset.Parse(l.PeerLimit),
                QualityIn = l.QualityIn,
                QualityOut = l.QualityOut,
                PeerQualityIn = l.PeerQualityIn,
                PeerQualityOut = l.PeerQualityOut,
                NoRipple = l.NoRipple,
                PeerNoRipple = l.PeerNoRipple,
                Frozen = l.Frozen,
                FrozenByAccount = l.FrozenByAccount,
                DeepFrozen = l.DeepFrozen,
                Authorized = l.Authorized,
                PeerAuthorized = l.PeerAuthorized,
                Reserve = true,
            }).ToList();

            List<DexAccount> accounts = _order.Select(a => new DexAccount
            {
                Address = a.Address,
                Balance = a.Balance,
                OwnerCount = Owned(a.Address),
                Sequence = a.Sequence,
                TransferRate = a.TransferRate,
                TickSize = a.TickSize,
                GlobalFreeze = a.GlobalFreeze,
                RequireAuth = a.RequireAuth,
                DefaultRipple = a.DefaultRipple,
                DisallowIncomingTrustline = a.DisallowIncoming,
                RequireDestinationTag = a.DestTag,
                DepositAuth = a.DepositAuth,
                DepositPreauthorized = a.Preauthorized,
                DepositPreauthorizedCredentials = a.PreauthorizedCredentials,
            }).ToList();

            List<string> approximated = new List<string>();
            if (Extras)
            {
                // The other side of a line's limit, and owners said to be approximated: what the
                // engine only carries along, so that a copy that loses it is seen.
                foreach (Line line in _lines.Where(_ => Chance(30)))
                {
                    DexTrustLine made = lines[_lines.IndexOf(line)];
                    lines[_lines.IndexOf(line)] = WithPeerLimit(made, line.Asset.Of(Chance(20) ? 0 : Between(1, 1_000_000, 2)));
                }

                if (Chance(30))
                    approximated = Offers.Select(o => o.Owner).Distinct().Where(_ => Chance(50)).ToList();
            }

            // Books said to be read only in part: a result that walks past what was read says so.
            List<DexBook> partial = new List<DexBook>();
            foreach (Offering first in Offers.GroupBy(o => (o.PaysAsset, o.GetsAsset, o.DomainId)).Select(book => book.First()).ToList())
            {
                if (mayBePartial && Chance(2))
                    partial.Add(new DexBook { TakerPays = first.PaysAsset.Currency, TakerGets = first.GetsAsset.Currency, DomainId = first.DomainId });
            }

            return new DexSnapshot
            {
                PartialBooks = partial,
                ApproximatedOwners = approximated,
                ParentCloseTime = CloseTime,
                LedgerSequence = _ledger,
                ReserveBase = ReserveBase,
                ReserveIncrement = ReserveIncrement,
                Accounts = accounts,
                TrustLines = lines,
                Offers = offers,
                Pools = Pools,
                MptIssuances = Issuances,
                MptHoldings = Holdings,
                Domains = Domains,
                Credentials = Credentials,
            };
        }
    }

    // ---- shared pieces ----

    /// <summary>One book of a world.</summary>
    private sealed class Market
    {
        /// <summary>The offers of the book, in the order of their price, best first.</summary>
        internal readonly List<Offering> Book = new List<Offering>();
    }

    private static int BookSize(Builder world)
    {
        int roll = world.Random.Next(100);
        return roll < 8 ? 1 : roll < 45 ? world.Random.Next(2, 8) : roll < 82 ? world.Random.Next(8, 21) : world.Random.Next(21, 61);
    }

    /// <summary>Fees, tick sizes and the like of the issuers of a pair.</summary>
    private static void Issuers(Builder world, params Asset[] assets)
    {
        foreach (Asset asset in assets.Where(a => !a.IsXrp && !a.IsMpt))
        {
            Account issuer = world.Of(asset.Issuer);
            issuer.DefaultRipple = !world.Chance(5);
            if (world.Chance(35))
                issuer.TransferRate = world.Chance(5) ? 2_000_000_000 : (uint)(1_000_000_000 + world.Random.Next(world.Chance(70) ? 20_000_000 : 1_000_000_000));
            issuer.DisallowIncoming = world.Chance(6);
            if (world.Chance(25))
                issuer.TickSize = (byte)world.Random.Next(3, 16);
        }
    }

    /// <summary>What an owner holds of what its offers give, and the line for what they ask.</summary>
    private static void Endow(Builder world, string owner, Asset pays, Asset gets, decimal holds)
    {
        Account account = world.Of(owner);
        if (gets.IsXrp)
            account.Balance = holds <= 0 ? ReserveBase : (ulong)Math.Round(holds * 1_000_000m) + ReserveBase + 100 * ReserveIncrement;
        else if (!gets.IsMpt && gets.Issuer != owner)
            world.Trust(owner, gets, holds).PeerAuthorized = true;

        if (!pays.IsXrp && !pays.IsMpt && pays.Issuer != owner && world.Chance(75))
            world.Trust(owner, pays, world.Chance(50) ? 0 : 50).PeerAuthorized = true;
    }

    /// <summary>
    /// Fills the book of offers that take <paramref name="pays"/> and give <paramref name="gets"/>,
    /// with owners that have each one of the faults an offer is removed for.
    /// </summary>
    private static Market Book(Builder world, Asset pays, Asset gets, int count, string domain = null)
    {
        Market market = new Market();
        decimal ratio = gets.Value / pays.Value;
        bool onePrice = world.Chance(20);
        double markup = world.Chance(15) ? -0.01 : 0;
        bool needsAuth = !pays.IsXrp && !pays.IsMpt && world.Of(pays.Issuer).RequireAuth;

        if (pays.IsXrp && !gets.IsXrp && !gets.IsMpt && world.Chance(8))
        {
            // A few drops for much of the token, held by an owner with hardly any of it: taking
            // what there is rounds the drops up, which makes the offer better than it says.
            string dust = Address("dust");
            Endow(world, dust, pays, gets, 0.000001m);
            world.Offer(dust, pays, gets, pays.Parse(world.Random.Next(2, 20).ToString(CultureInfo.InvariantCulture)), gets.Of(1000), domain);
        }

        for (int i = 0; i < count; i++)
        {
            string role = world.Random.Next(100) switch
            {
                < 3 => "broke",
                < 9 => "thin",
                < 11 => "ice",
                < 15 => "own",
                _ => "owner" + world.Random.Next(8).ToString(CultureInfo.InvariantCulture),
            };
            if (needsAuth && world.Chance(15))
                role = "noauth";

            string owner = role == "own" ? Taker : Address(role);
            decimal amount = world.Between(1, 100, gets.IsXrp ? 6 : world.Chance(50) ? 0 : 6);
            if (gets.IsMpt)
                amount = world.Random.Next(100, 10_000);
            if (!onePrice)
                markup += world.Random.NextDouble() * 0.004;
            decimal price = amount * ratio * (1 + Math.Round((decimal)markup, 6));
            if (pays.IsMpt)
                price = Math.Max(1, Math.Round(price));

            Offering offer = world.Offer(owner, pays, gets, pays.Of(price), gets.Of(amount), domain);
            market.Book.Add(offer);

            if (world.Chance(4))
                offer.Expiration = CloseTime - (uint)world.Random.Next(0, 100);
            else if (world.Chance(5))
                offer.Expiration = CloseTime + (uint)world.Random.Next(1, 1000);

            if (world.Chance(2))
            {
                // An offer that asks or gives nothing: no transaction makes one, the engine drops it.
                if (world.Chance(50))
                    offer.Pays = pays.Of(0);
                else
                    offer.Gets = gets.Of(0);
            }

            if (role != "own")
                Endow(world, owner, pays, gets, role == "broke" ? 0 : role == "thin" ? world.Between(0.000001, 20) : 1_000_000);
            if (role == "ice" && !pays.IsXrp && !pays.IsMpt)
            {
                Line line = world.Trust(owner, pays);
                if (world.Chance(50))
                    line.DeepFrozen = line.Frozen = true;
                else
                    line.DeepFrozen = line.FrozenByAccount = true;
            }

            if (role == "noauth" && !pays.IsXrp && !pays.IsMpt)
                world.Trust(owner, pays).PeerAuthorized = false;
        }

        market.Book.Sort((a, b) => a.Quality.CompareTo(b.Quality));
        return market;
    }

    /// <summary>What the taker holds of the asset it pays, and its line for what it buys.</summary>
    private static void FundTaker(Builder world, string taker, Asset pays, Asset gets, decimal holds)
    {
        Account account = world.Of(taker);
        if (pays.IsXrp)
            account.Balance = holds <= 0 ? ReserveBase : (ulong)Math.Round(holds * 1_000_000m) + ReserveBase + 100 * ReserveIncrement;
        else if (!pays.IsMpt)
            world.Trust(taker, pays, holds).PeerAuthorized = true;

        if (!gets.IsXrp && !gets.IsMpt && world.Chance(65))
            world.Trust(taker, gets, world.Chance(70) ? 0 : 10).PeerAuthorized = true;
    }

    private static decimal Wanted(Builder world, Market market)
    {
        int depth = world.Chance(10) ? market.Book.Count : world.Random.Next(1, Math.Min(market.Book.Count, 12) + 1);
        decimal sum = 0;
        for (int i = 0; i < depth; i++)
            sum += market.Book[i].Gets.IsZero ? 1 : Decimal(market.Book[i].Gets);
        return Math.Max(0.000001m, Math.Round(sum * world.Between(0.4, 1.2, 3), 6));
    }

    private static decimal Decimal(XrplAmount amount)
    {
        if (amount.IsZero)
            return 0;
        decimal value = decimal.Parse(amount.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture);
        return amount.Asset.Currency == "XRP" ? value / 1_000_000m : value;
    }

    private static Currency Fee(ulong drops = 12) => new Currency { Value = drops.ToString(CultureInfo.InvariantCulture) };

    private static DateTime RippleTime(long seconds) => new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds);

    private static OfferCreateFlags OfferFlags(Builder world)
    {
        OfferCreateFlags flags = 0;
        if (world.Chance(12))
            flags |= OfferCreateFlags.tfPassive;
        if (world.Chance(15))
            flags |= OfferCreateFlags.tfImmediateOrCancel;
        if (world.Chance(14))
            flags |= OfferCreateFlags.tfFillOrKill;
        if (world.Chance(30))
            flags |= OfferCreateFlags.tfSell;
        return flags;
    }

    private static OfferCreate OfferTx(string account, Asset pays, Asset gets, decimal want, decimal price, uint sequence, OfferCreateFlags flags)
    {
        return new OfferCreate
        {
            Account = account,
            TakerPays = pays.Of(want).ToCurrency(),
            TakerGets = gets.Of(price).ToCurrency(),
            Fee = Fee(),
            Sequence = sequence,
            Flags = flags == 0 ? null : flags,
        };
    }

    /// <summary>The offer of a taker who wants <paramref name="want"/> and pays at most a markup over the market.</summary>
    private static OfferCreate Bid(Builder world, string account, Asset buys, Asset sells, decimal want, uint sequence, OfferCreateFlags flags)
    {
        decimal markup = world.Chance(18) ? world.Between(-0.05, -0.005) : world.Chance(30) ? world.Between(0.2, 1) : world.Between(0, 0.08);
        decimal pay = want * buys.Value / sells.Value * (1 + markup);
        if (sells.IsMpt)
            pay = Math.Max(1, Math.Round(pay));
        if (buys.IsMpt)
            want = Math.Max(1, Math.Round(want));
        return OfferTx(account, buys, sells, want, Math.Max(0.000001m, pay), sequence, flags);
    }

    /// <summary>What the offer and bridge classes add to the bid: expiry, cancelling, a ticket, the taker's and issuers' troubles.</summary>
    private static void Trouble(Builder world, OfferCreate offer, Asset buys, Asset sells)
    {
        Account taker = world.Of(Taker);
        if (world.Chance(3))
            offer.Expiration = RippleTime(CloseTime - world.Random.Next(0, 100));
        else if (world.Chance(8))
            offer.Expiration = RippleTime(CloseTime + world.Random.Next(1, 1000));

        if (world.Chance(10))
        {
            Offering own = world.Offers.FirstOrDefault(o => o.Owner == Taker);
            offer.OfferSequence = own?.Sequence ?? (world.Chance(90) ? 7u : 200u);
        }

        if (world.Chance(6))
        {
            offer.Sequence = 0;
            offer.TicketSequence = 50;
            taker.ExtraOwners++;
        }

        OfferFeePayer(world, offer, 2);

        if (world.Chance(3))
        {
            if (!sells.IsXrp && !sells.IsMpt)
                world.Trust(Taker, sells).Balance = 0;
            else if (sells.IsXrp)
                taker.Balance = ReserveBase;
        }

        if (world.Chance(2) && sells.IsXrp)
            taker.Balance = (ulong)world.Random.Next(100, 3_000_000);

        if (world.Chance(3))
        {
            Asset frozen = world.Pick(buys, sells);
            if (!frozen.IsXrp && !frozen.IsMpt)
                world.Of(frozen.Issuer).GlobalFreeze = true;
        }

        if (!buys.IsXrp && !buys.IsMpt && world.Chance(4))
        {
            world.Of(buys.Issuer).RequireAuth = true;
            if (world.Chance(75))
                world.Trust(Taker, buys).PeerAuthorized = false;
        }

        if (!buys.IsXrp && !buys.IsMpt && world.Chance(1))
        {
            Line line = world.Trust(Taker, buys);
            line.DeepFrozen = line.Frozen = true;
        }
    }

    /// <summary>A delegate or a fee sponsor, who pays the offer's fee.</summary>
    private static void OfferFeePayer(Builder world, OfferCreate offer, int percent)
    {
        if (!world.Chance(percent))
            return;

        if (world.Chance(50))
        {
            offer.Delegate = Sponsor;
        }
        else
        {
            offer.Sponsor = Sponsor;
            offer.SponsorFlags = SponsorCoverage.spfSponsorFee;
        }

        world.Of(Sponsor).Balance = world.Chance(10) ? ReserveBase + 5 : 50_000_000;
    }

    private static (Asset, Asset) Pair(Builder world, bool tokensOnly = false)
    {
        Asset[] all = tokensOnly ? Tokens : new[] { Xrp, Xrp, Xrp, Usd, Eur, Gbp };
        Asset first = world.Pick(all);
        Asset second;
        do
        {
            second = world.Pick(all);
        }
        while (second == first);
        return (first, second);
    }

    // ---- offer ----

    private static (object, object) Offer(Builder world)
    {
        (Asset sells, Asset buys) = Pair(world);
        world.Of(Taker);
        Issuers(world, sells, buys);
        if (!sells.IsXrp && world.Chance(6))
            world.Of(sells.Issuer).RequireAuth = true;

        Market market = Book(world, sells, buys, BookSize(world));
        if (world.Chance(30))
            Book(world, buys, sells, world.Random.Next(1, 6));

        decimal want = Wanted(world, market);
        decimal holds = world.Chance(12) ? Math.Round(want * buys.Value / sells.Value * world.Between(0.05, 0.9), 6) : 10_000_000;
        FundTaker(world, Taker, sells, buys, holds);
        FundTaker(world, Other, sells, buys, 10_000_000);

        OfferCreate first = Bid(world, Taker, buys, sells, want, 100, OfferFlags(world));
        Trouble(world, first, buys, sells);

        // Near the reserve with a price no offer meets: the offer can only be placed, or not.
        if (world.Chance(2))
        {
            first.TakerGets = sells.Of(Math.Max(0.000001m, Math.Round(want * buys.Value / sells.Value * 0.5m, 6))).ToCurrency();
            first.Flags = null;
            Account taker = world.Of(Taker);
            if (sells.IsXrp)
            {
                // Just above the reserve of what it owns, below that of one object more.
                taker.ExtraOwners = 200;
                taker.Balance = ReserveBase + ReserveIncrement * world.Owned(Taker) + (ulong)world.Random.Next(100, (int)ReserveIncrement);
                first.TakerGets = sells.Parse("50").ToCurrency();
            }
            else
            {
                taker.Balance = ReserveBase + (ulong)world.Random.Next(0, 500_000);
            }
        }

        object second = world.Chance(60)
            ? Bid(world, Other, buys, sells, Wanted(world, market), 100, OfferFlags(world))
            : Bid(world, Taker, world.Chance(70) ? buys : sells, world.Chance(70) ? sells : buys, Wanted(world, market), 101, OfferFlags(world));
        if (second is OfferCreate back && back.TakerPays.CurrencyCode == back.TakerGets.CurrencyCode && back.TakerPays.Issuer == back.TakerGets.Issuer)
            second = Bid(world, Other, buys, sells, Wanted(world, market), 100, 0);

        if (world.Chance(5) && first.Expiration == null && first.OfferSequence == null && first.TicketSequence == null)
        {
            return (new PlainOffer(Taker, buys.Of(want), first.TakerGets.ToXrplAmount(), 12, first.Flags ?? 0), second);
        }

        return (first, second);
    }

    // ---- bridge ----

    private static (object, object) Bridge(Builder world)
    {
        (Asset sells, Asset buys) = Pair(world, tokensOnly: true);
        world.Of(Taker);
        Issuers(world, sells, buys);

        Book(world, sells, Xrp, world.Random.Next(1, 16));
        Market fromXrp = Book(world, Xrp, buys, world.Random.Next(1, 16));
        Market direct = world.Chance(50) ? Book(world, sells, buys, world.Random.Next(1, 16)) : null;

        decimal want = Wanted(world, direct != null && world.Chance(50) ? direct : fromXrp);
        decimal holds = world.Chance(12) ? Math.Round(want * buys.Value / sells.Value * world.Between(0.05, 0.9), 6) : 10_000_000;
        FundTaker(world, Taker, sells, buys, holds);
        FundTaker(world, Other, sells, buys, 10_000_000);

        OfferCreate first = Bid(world, Taker, buys, sells, want, 100, OfferFlags(world));
        Trouble(world, first, buys, sells);
        OfferCreate second = Bid(world, Other, buys, sells, Wanted(world, fromXrp), 100, OfferFlags(world));
        return (first, second);
    }

    // ---- pay ----

    private static Payment PayTx(Builder world, string from, string to, XrplAmount amount, XrplAmount? sendMax, PaymentFlags flags, uint sequence) =>
        new Payment
        {
            Account = from,
            Destination = to,
            Amount = amount.ToCurrency(),
            SendMax = sendMax?.ToCurrency(),
            Flags = flags == 0 ? null : flags,
            Fee = Fee(),
            Sequence = sequence,
        };

    private static PathStep Through(Asset asset) =>
        asset.IsXrp ? new PathStep { CurrencyCode = "XRP" }
        : asset.IsMpt ? new PathStep { MPTokenIssuanceID = asset.Currency.MptIssuanceId }
        : new PathStep { CurrencyCode = asset.Currency.Currency, Issuer = asset.Issuer };

    private static (object, object) Pay(Builder world)
    {
        if (world.Chance(14))
            return DirectXrp(world);

        (Asset sells, Asset buys) = Pair(world);
        world.Of(Taker);
        Issuers(world, sells, buys);
        if (!sells.IsXrp && world.Chance(4))
            world.Of(sells.Issuer).RequireAuth = true;

        bool none = world.Chance(3);
        bool bridged = !sells.IsXrp && !buys.IsXrp;
        Asset third = Tokens.First(t => t != sells && t != buys);
        List<List<PathStep>> paths = new List<List<PathStep>>();
        Market market = null;
        bool direct = !bridged || world.Chance(70);
        if (!none && direct)
            market = Book(world, sells, buys, BookSize(world));
        if (!none && bridged && world.Chance(60))
        {
            Book(world, sells, Xrp, world.Random.Next(1, 12));
            Market second = Book(world, Xrp, buys, world.Random.Next(1, 12));
            market ??= second;
            paths.Add(new List<PathStep> { Through(Xrp), Through(buys) });
        }

        if (!none && world.Chance(20))
        {
            Issuers(world, third);
            Book(world, sells, third, world.Random.Next(1, 8));
            Book(world, third, buys, world.Random.Next(1, 8));
            paths.Add(new List<PathStep> { Through(third), Through(buys) });
        }

        if (world.Chance(15))
            paths.Add(new List<PathStep> { Through(buys) });
        if (world.Chance(8) && !buys.IsXrp)
            paths.Add(new List<PathStep> { Through(buys), new PathStep { Account = buys.Issuer } });

        decimal want = market == null ? world.Between(1, 100) : Wanted(world, market);
        if (world.Chance(12))
            want *= 50;

        decimal limit = want * buys.Value / sells.Value * (1 + (world.Chance(20) ? world.Between(-0.1, 0.01) : world.Between(0.01, 0.6)));
        decimal holds = world.Chance(10) ? Math.Round(limit * world.Between(0.1, 0.9), 6) : 10_000_000;
        FundTaker(world, Taker, sells, buys, holds);
        if (!buys.IsXrp)
        {
            Line line = world.Trust(Dest, buys, 0);
            line.PeerAuthorized = true;
            if (world.Chance(2))
                line.Frozen = true;
            if (world.Chance(3))
                line.Limit = buys.Of(Math.Round(want * 0.5m, 6)).ToString();
        }

        world.Of(Dest);
        PaymentFlags flags = 0;
        if (world.Chance(12) && paths.Count > 0)
            flags |= PaymentFlags.tfNoDirectRipple;
        if (world.Chance(40))
            flags |= PaymentFlags.tfPartialPayment;
        if (world.Chance(12))
            flags |= PaymentFlags.tfLimitQuality;

        XrplAmount amount = buys.Of(want);
        XrplAmount sendMax = sells.Of(Math.Max(0.000001m, limit));
        XrplAmount? edge = null;
        if (!none && direct && !sells.IsXrp && world.Of(sells.Issuer).TransferRate > 1_000_000_000 && world.Chance(30))
        {
            // Behind every other offer, one priced at the edge of the range: the fee of the issuer
            // on what it asks overflows, and the offer is removed. The payment wants more than the
            // rest of the book gives, and may spend whatever it takes to get there.
            string holder = Address("edge");
            Endow(world, holder, sells, buys, 1_000_000);
            world.Offer(holder, sells, buys, sells.Parse("9999999999999999e80"), buys.Of(1_000_000));
            world.Trust(Taker, sells).Balance = 1_000_000_000_000_000;
            edge = sells.Parse("9999999999999999e80");
            amount = buys.Of(1_000_000_000);
            flags = PaymentFlags.tfPartialPayment;
        }

        Payment first = PayTx(world, Taker, Dest, amount, edge ?? sendMax, flags, 100);
        if (paths.Count > 0)
            first.Paths = paths.Take(4).ToList();
        if (flags.HasFlag(PaymentFlags.tfPartialPayment) && edge == null && world.Chance(35))
            first.DeliverMin = buys.Of(Math.Max(0.000001m, Math.Round(want * world.Between(0.2, 1), 6))).ToCurrency();

        if (world.Chance(5))
        {
            Account destination = world.Of(Dest);
            destination.DepositAuth = true;
            if (world.Chance(30))
                destination.Preauthorized.Add(Taker);
        }

        if (world.Chance(2))
            world.Of(Dest).DestTag = true;
        if (world.Chance(3) && !buys.IsXrp)
            world.Of(buys.Issuer).GlobalFreeze = true;
        if (world.Chance(3) && !buys.IsXrp)
        {
            world.Of(buys.Issuer).RequireAuth = true;
            world.Trust(Dest, buys).PeerAuthorized = world.Chance(20);
        }

        FeeAndTicket(world, first);

        Payment next = PayTx(world, Taker, Dest, buys.Of(Math.Max(0.000001m, Math.Round(want * world.Between(0.3, 1), 6))), sendMax,
            PaymentFlags.tfPartialPayment, 101);
        next.Paths = first.Paths;
        return (first, next);
    }

    private static void FeeAndTicket(Builder world, Payment payment)
    {
        if (world.Chance(6))
        {
            payment.Sponsor = Sponsor;
            payment.SponsorFlags = SponsorCoverage.spfSponsorFee;
            world.Of(Sponsor).Balance = world.Chance(10) ? ReserveBase + 5 : 50_000_000;
        }

        else if (world.Chance(4))
        {
            payment.Delegate = Sponsor;
            world.Of(Sponsor).Balance = world.Chance(10) ? ReserveBase + 5 : 50_000_000;
        }

        if (world.Chance(5))
        {
            payment.Sequence = 0;
            payment.TicketSequence = 50;
            world.Of(Taker).ExtraOwners++;
        }
    }

    private static (object, object) DirectXrp(Builder world)
    {
        Account taker = world.Of(Taker);
        taker.ExtraOwners = (uint)world.Random.Next(0, 4);
        ulong reserve = ReserveBase + ReserveIncrement * taker.ExtraOwners;
        taker.Balance = reserve + (ulong)world.Random.Next(0, 10_000_000);
        bool newcomer = world.Chance(35);
        string to = newcomer ? Newcomer : Dest;
        if (!newcomer)
            world.Of(Dest).Balance = world.Chance(10) ? ReserveBase : 50_000_000;

        ulong drops = world.Chance(30) ? (ulong)world.Random.Next(1, (int)ReserveBase)
            : world.Chance(40) ? taker.Balance - reserve + (ulong)world.Random.Next(0, 5_000_000)
            : (ulong)world.Random.Next((int)ReserveBase, 3_000_000);
        if (!newcomer && world.Chance(30))
        {
            Account destination = world.Of(Dest);
            destination.DepositAuth = true;
            destination.Preauthorized = world.Chance(30) ? new List<string> { Taker } : new List<string>();
        }

        Payment first = PayTx(world, Taker, to, Xrp.Parse(Math.Max(1UL, drops).ToString(CultureInfo.InvariantCulture)), null, 0, 100);
        FeeAndTicket(world, first);
        Payment second = PayTx(world, Taker, to, Xrp.Parse(world.Random.Next(1, 4_000_000).ToString(CultureInfo.InvariantCulture)), null, 0, 101);
        return (first, second);
    }

    // ---- lines ----

    private static (object, object) Lines(Builder world)
    {
        Asset asset = world.Pick(Tokens);
        world.Of(Taker);
        Issuers(world, asset);
        Account gateway = world.Of(asset.Issuer);
        if (world.Chance(5))
            gateway.GlobalFreeze = true;
        if (world.Chance(12))
            gateway.RequireAuth = true;

        if (world.Chance(20))
        {
            (Asset sells, Asset buys) = (asset, Xrp);
            if (world.Chance(50))
                (sells, buys) = (Xrp, asset);
            Market market = Book(world, sells, buys, world.Random.Next(1, 8));
            FundTaker(world, Taker, sells, buys, 10_000_000);
            Spoil(world, world.Trust(Taker, asset, sells == asset ? 10_000 : 0), asset, 10);
            OfferCreate offer = Bid(world, Taker, buys, sells, Wanted(world, market), 100, OfferFlags(world));
            return (offer, Bid(world, Taker, buys, sells, Wanted(world, market), 101, 0));
        }

        decimal amount = world.Between(1, 100, world.Chance(50) ? 0 : 6);
        bool chain = world.Chance(35);
        List<List<PathStep>> paths = null;
        Line from, to;
        if (chain)
        {
            // Each account holds what the one before it issues: the payment ripples along them.
            Asset mine = new Asset { Currency = new IssuedCurrency { Currency = "USD", Issuer = Taker }, Value = 2 };
            Asset first = new Asset { Currency = new IssuedCurrency { Currency = "USD", Issuer = Middle1 }, Value = 2 };
            Asset second = new Asset { Currency = new IssuedCurrency { Currency = "USD", Issuer = Middle2 }, Value = 2 };
            world.Of(Middle1).TransferRate = world.Chance(40) ? (uint)(1_000_000_000 + world.Random.Next(200_000_000)) : 0;
            from = world.Trust(Middle1, mine);
            world.Trust(Middle2, first);
            to = world.Trust(Dest, second);
            asset = second;
            paths = new List<List<PathStep>> { new List<PathStep> { new PathStep { Account = Middle1 } } };
            Spoil(world, world.Trust(Middle2, first), first, 15);
        }
        else
        {
            from = world.Trust(Taker, asset, world.Chance(8) ? Math.Round(amount / 2, 6) : amount * 3);
            to = world.Trust(Dest, asset, world.Chance(50) ? 0 : world.Between(0, 50));
        }

        from.PeerAuthorized = true;
        to.PeerAuthorized = !gateway.RequireAuth || world.Chance(60);
        Spoil(world, from, asset, 12);
        Spoil(world, to, asset, 25);
        if (world.Chance(30))
            to.Limit = asset.Of(to.Balance + amount + world.Pick(-0.000001m, 0m, 0.000001m)).ToString();

        PaymentFlags flags = world.Chance(30) ? PaymentFlags.tfPartialPayment : 0;
        XrplAmount? sendMax = world.Chance(40)
            ? Sender(asset.Currency.Currency).Of(Math.Max(0.000001m, Math.Round(amount * world.Between(0.9, 1.6), 6)))
            : null;
        if (world.Chance(3))
            flags |= PaymentFlags.tfNoDirectRipple;

        Payment payment = PayTx(world, Taker, Dest, asset.Of(amount), sendMax, flags, 100);
        payment.Paths = paths;
        FeeAndTicket(world, payment);
        Payment again = PayTx(world, Taker, Dest, asset.Of(Math.Round(amount * world.Between(0.5, 1.5), 6)), null, PaymentFlags.tfPartialPayment, 101);
        again.Paths = paths;
        return (payment, again);

        Asset Sender(string currency) => new Asset { Currency = new IssuedCurrency { Currency = currency, Issuer = Taker }, Value = 2 };
    }

    private static void Spoil(Builder world, Line line, Asset asset, int percent)
    {
        if (!world.Chance(percent))
            return;

        switch (world.Random.Next(8))
        {
            case 0:
                line.Frozen = true;
                break;
            case 1:
                line.FrozenByAccount = true;
                break;
            case 2:
                line.DeepFrozen = line.Frozen = true;
                break;
            case 3:
                line.NoRipple = world.Chance(70);
                line.PeerNoRipple = true;
                break;
            case 4:
                line.QualityIn = (uint)world.Random.Next(900_000_000, 1_100_000_000);
                break;
            case 5:
                line.QualityOut = (uint)world.Random.Next(900_000_000, 1_100_000_000);
                break;
            case 6:
                line.PeerQualityIn = (uint)world.Random.Next(900_000_000, 1_100_000_000);
                line.PeerQualityOut = (uint)world.Random.Next(900_000_000, 1_100_000_000);
                break;
            default:
                line.Authorized = true;
                line.PeerAuthorized = false;
                world.Of(asset.Issuer).RequireAuth = true;
                break;
        }
    }

    // ---- amm ----

    private static (object, object) Amm(Builder world)
    {
        (Asset sells, Asset buys) = Pair(world);
        world.Of(Taker);
        Issuers(world, sells, buys);
        decimal depth = world.Between(100, 100_000, 2);
        // Half of the pools have their auction slot taken, held by the taker or not, expired or not.
        bool slot = world.Chance(50);
        string holder = slot ? world.Pick(Taker, Other) : null;
        world.Pools.Add(new DexAmmPool
        {
            SlotAccount = holder,
            SlotAuthAccounts = slot && world.Chance(40) ? new[] { Taker } : Array.Empty<string>(),
            SlotExpiration = slot ? (world.Chance(75) ? CloseTime + 1000 : CloseTime - 1000) : null,
            DiscountedFee = slot ? (ushort)world.Random.Next(0, 101) : (ushort)0,
            AssetFrozen = world.Chance(3),
            Asset2Frozen = world.Chance(3),
            Account = Address("pool"),
            Balance = sells.Of(depth * buys.Value / sells.Value * world.Between(0.97, 1.02)),
            Balance2 = buys.Of(depth),
            TradingFee = (ushort)world.Random.Next(0, 1001),
        });
        Market market = Book(world, sells, buys, world.Random.Next(0, 10) + 1);
        FundTaker(world, Taker, sells, buys, 10_000_000);
        decimal want = world.Chance(50) ? Wanted(world, market) : Math.Round(depth * world.Between(0.001, 0.3), 6);
        if (world.Chance(50))
        {
            OfferCreate offer = Bid(world, Taker, buys, sells, want, 100, OfferFlags(world));
            return (offer, Bid(world, Taker, buys, sells, want, 101, 0));
        }

        if (!buys.IsXrp)
            world.Trust(Dest, buys).PeerAuthorized = true;
        world.Of(Dest);
        XrplAmount sendMax = sells.Of(want * buys.Value / sells.Value * world.Between(0.99, 1.5));
        PaymentFlags flags = world.Chance(50) ? PaymentFlags.tfPartialPayment : 0;
        return (PayTx(world, Taker, Dest, buys.Of(want), sendMax, flags, 100), PayTx(world, Taker, Dest, buys.Of(want), sendMax, flags, 101));
    }

    // ---- mpt ----

    private static (object, object) Mpt(Builder world, string rules)
    {
        world.Of(Taker);
        world.Of(Dest);
        bool trading = rules == "newest";
        Asset other = world.Pick(Xrp, Usd, Mpt2);
        foreach (Asset mpt in new[] { Mpt1, Mpt2 })
        {
            string issuer = Address(mpt == Mpt1 ? "gw1" : "gw2");
            world.Of(issuer);
            world.Issuances.Add(new DexMptIssuance
            {
                MptIssuanceId = mpt.Currency.MptIssuanceId,
                Issuer = issuer,
                OutstandingAmount = 1_000_000_000,
                MaximumAmount = world.Chance(20) ? 1_000_100_000UL : null,
                TransferFee = (ushort)(world.Chance(40) ? world.Random.Next(0, 50_001) : 0),
                CanTrade = !world.Chance(3),
                CanTransfer = !world.Chance(3),
                Locked = world.Chance(3),
                RequireAuth = world.Chance(8),
            });
        }

        void Hold(string account, ulong amount) => world.Holdings.Add(new DexMptHolding
        {
            Account = account,
            MptIssuanceId = Mpt1.Currency.MptIssuanceId,
            Amount = amount,
            Locked = world.Chance(3),
            Authorized = world.Chance(90),
        });

        if (!trading)
        {
            // Before MPTokensV2 an MPT only moves straight from one account to another.
            Hold(Taker, world.Chance(8) ? 10UL : 1_000_000UL);
            Hold(Dest, 5);
            string to = world.Chance(10) ? Address("gw1") : Dest;
            Payment direct = PayTx(world, Taker, to, Mpt1.Of(world.Random.Next(1, 100_000)), null,
                world.Chance(30) ? PaymentFlags.tfPartialPayment : 0, 100);
            if (world.Chance(30))
                direct.SendMax = Mpt1.Of(world.Random.Next(1, 120_000)).ToCurrency();
            return (direct, PayTx(world, Taker, to, Mpt1.Of(world.Random.Next(1, 100_000)), null, PaymentFlags.tfPartialPayment, 101));
        }

        Asset sells = world.Chance(50) ? Mpt1 : other;
        Asset buys = sells == Mpt1 ? other : Mpt1;
        Issuers(world, sells, buys);
        bool overflow = sells.IsMpt && world.Chance(60);
        Market market = Book(world, sells, buys, world.Random.Next(1, 12));
        List<string> accounts = world.Offers.Select(o => o.Owner).Concat(new[] { Taker, Dest, Other }).Distinct().ToList();
        foreach (Asset mpt in new[] { sells, buys }.Where(a => a.IsMpt))
        {
            foreach (string account in accounts.Where(a => a != Address("broke")))
            {
                world.Holdings.Add(new DexMptHolding
                {
                    Account = account,
                    MptIssuanceId = mpt.Currency.MptIssuanceId,
                    Amount = account == Address("thin") ? (ulong)world.Random.Next(1, 50) : 100_000_000UL,
                    Locked = world.Chance(2),
                    Authorized = world.Chance(92),
                });
            }
        }

        FundTaker(world, Taker, sells, buys, 10_000_000);
        FundTaker(world, Other, sells, buys, 10_000_000);
        decimal want = Math.Max(1, Math.Round(Wanted(world, market)));
        if (overflow)
        {
            // An amount near the 63-bit limit, on which the issuer's fee overflows.
            int at = world.Issuances.FindIndex(i => i.MptIssuanceId == sells.Currency.MptIssuanceId);
            DexMptIssuance old = world.Issuances[at];
            world.Issuances[at] = new DexMptIssuance
            {
                MptIssuanceId = old.MptIssuanceId,
                Issuer = old.Issuer,
                OutstandingAmount = old.OutstandingAmount,
                TransferFee = 50_000,
                CanTrade = true,
                CanTransfer = true,
            };
            Offering huge = world.Offer(Address("owner1"), sells, buys, sells.Parse("9000000000000000000"), buys.Of(1_000_000));
            Endow(world, huge.Owner, sells, buys, 1_000_000);
            if (buys.IsMpt && !world.Holdings.Any(h => h.Account == huge.Owner && h.MptIssuanceId == buys.Currency.MptIssuanceId))
            {
                world.Holdings.Add(new DexMptHolding { Account = huge.Owner, MptIssuanceId = buys.Currency.MptIssuanceId, Amount = 100_000_000, Authorized = true });
            }

            if (!buys.IsXrp && !buys.IsMpt)
                world.Trust(Dest, buys).PeerAuthorized = true;
            Payment payment = PayTx(world, Taker, Dest, buys.Of(10_000_000), sells.Parse("9223372036854775807"), PaymentFlags.tfPartialPayment, 100);
            return (payment, PayTx(world, Taker, Dest, buys.Of(want), sells.Parse("9223372036854775807"), PaymentFlags.tfPartialPayment, 101));
        }

        if (world.Chance(60))
        {
            OfferCreate offer = Bid(world, Taker, buys, sells, want, 100, OfferFlags(world));
            return (offer, Bid(world, Other, buys, sells, want, 100, 0));
        }

        if (!buys.IsXrp && !buys.IsMpt)
            world.Trust(Dest, buys).PeerAuthorized = true;
        XrplAmount sendMax = sells.Of(Math.Max(1, Math.Round(want * buys.Value / sells.Value * 1.5m)));
        PaymentFlags flags = world.Chance(50) ? PaymentFlags.tfPartialPayment : 0;
        return (PayTx(world, Taker, Dest, buys.Of(want), sendMax, flags, 100), PayTx(world, Taker, Dest, buys.Of(want), sendMax, flags, 101));
    }

    // ---- domain ----

    private static (object, object) DomainCase(Builder world)
    {
        (Asset sells, Asset buys) = Pair(world);
        world.Of(Taker);
        Issuers(world, sells, buys);
        world.Domains.Add(new DexDomain
        {
            DomainId = Domain,
            Owner = Address("gw1"),
            AcceptedCredentials = new[]
            {
                new DexCredentialType { Issuer = CredentialIssuer, CredentialType = CredentialType },
                new DexCredentialType { Issuer = CredentialIssuer, CredentialType = SecondCredentialType },
            },
        });
        Market market = Book(world, sells, buys, world.Random.Next(1, 20), Domain);
        foreach (Offering offer in market.Book.Where(_ => world.Chance(20)))
            offer.Hybrid = true;

        FundTaker(world, Taker, sells, buys, 10_000_000);
        FundTaker(world, Other, sells, buys, 10_000_000);
        if (!buys.IsXrp)
            world.Trust(Dest, buys).PeerAuthorized = true;
        world.Of(Dest);

        foreach (string member in world.Offers.Select(o => o.Owner).Concat(new[] { Taker, Dest, Other }).Distinct().ToList())
        {
            bool isTaker = member == Taker;
            if (world.Chance(isTaker ? 6 : member == Dest ? 8 : 20))
                continue;

            world.Credentials.Add(new DexCredential
            {
                Subject = member,
                Issuer = CredentialIssuer,
                CredentialType = CredentialType,
                Accepted = !world.Chance(3),
                Expiration = world.Chance(isTaker ? 8 : 3) ? CloseTime - 10 : null,
            });

            // A second one that has expired, still counted in the reserve until a transaction removes it.
            if (world.Chance(isTaker ? 45 : member == Dest ? 30 : 5))
            {
                world.Credentials.Add(new DexCredential
                {
                    Subject = member,
                    Issuer = CredentialIssuer,
                    CredentialType = SecondCredentialType,
                    Accepted = !world.Chance(8),
                    Expiration = CloseTime - 10,
                });
            }
        }

        if (sells.IsXrp && world.Chance(50))
        {
            // Within three reserve steps of what it owns.
            long balance = (long)(ReserveBase + ReserveIncrement * world.Owned(Taker)) +
                world.Random.Next(-(int)ReserveIncrement, 3 * (int)ReserveIncrement);
            world.Of(Taker).Balance = (ulong)Math.Max(0, balance);
        }

        decimal want = Wanted(world, market);
        if (world.Chance(55))
        {
            OfferCreate offer = Bid(world, Taker, buys, sells, want, 100, OfferFlags(world));
            offer.DomainID = Domain;
            if (world.Chance(20))
                offer.Flags = (offer.Flags ?? 0) | OfferCreateFlags.tfHybrid;
            OfferCreate next = Bid(world, Other, buys, sells, want, 100, 0);
            next.DomainID = Domain;
            return (offer, next);
        }

        XrplAmount sendMax = sells.Of(Math.Max(0.000001m, Math.Round(want * buys.Value / sells.Value * 1.5m, 6)));
        Payment payment = PayTx(world, Taker, Dest, buys.Of(want), sendMax, world.Chance(40) ? PaymentFlags.tfPartialPayment : 0, 100);
        payment.DomainID = world.Chance(80) ? Domain : null;
        if (world.Chance(35))
        {
            Account destination = world.Of(Dest);
            destination.DepositAuth = true;
            if (world.Chance(70))
            {
                destination.PreauthorizedCredentials.Add(new[] { new DexCredentialType { Issuer = CredentialIssuer, CredentialType = CredentialType } });
            }

            payment.CredentialIDs = new List<string> { Hashes.HashCredential(Taker, CredentialIssuer, CredentialType) };
        }

        if (world.Chance(25))
        {
            // Presented whether the destination asks for them or not; an expired one refuses the payment.
            payment.CredentialIDs = new List<string> { Hashes.HashCredential(Taker, CredentialIssuer, SecondCredentialType) };
            if (world.Chance(30))
                payment.CredentialIDs.Add(Hashes.HashCredential(Taker, CredentialIssuer, CredentialType));
        }

        Payment again = PayTx(world, Taker, Dest, buys.Of(want), sendMax, PaymentFlags.tfPartialPayment, 101);
        again.DomainID = payment.DomainID;
        return (payment, again);
    }

    // ---- reserve ----

    private static (object, object) Reserve(Builder world)
    {
        Asset token = world.Pick(Tokens);
        Account taker = world.Of(Taker);
        Issuers(world, token);
        Market market = Book(world, Xrp, token, world.Random.Next(1, 10));
        world.Trust(Taker, token, world.Chance(50) ? 0 : 10).PeerAuthorized = true;
        world.Trust(Dest, token).PeerAuthorized = true;
        world.Of(Dest).Balance = 50_000_000;

        bool ticket = world.Chance(55);
        bool cancel = world.Chance(ticket ? 30 : 75);
        Offering own = null;
        if (cancel)
        {
            own = world.Offer(Taker, token, Xrp, token.Of(world.Between(50, 100)), Xrp.Of(1));
        }

        if (ticket)
            taker.ExtraOwners = 1;

        // What it owns besides, counted in the reserve.
        taker.ExtraOwners += (uint)world.Random.Next(0, 3);
        uint owned = 1 + taker.ExtraOwners + (cancel ? 1u : 0);
        long balance = (long)(ReserveBase + ReserveIncrement * owned) + world.Random.Next(-3 * (int)ReserveIncrement, 3 * (int)ReserveIncrement);
        taker.Balance = (ulong)Math.Max(0, balance);

        object first;
        decimal want = Wanted(world, market);
        switch (world.Random.Next(4))
        {
            case 0:
            case 1:
            {
                OfferCreate offer = Bid(world, Taker, token, Xrp, want, 100, OfferFlags(world));
                if (cancel)
                    offer.OfferSequence = own.Sequence;
                if (ticket)
                    (offer.Sequence, offer.TicketSequence) = (0, 50);
                if (world.Chance(30))
                    offer.TakerGets = Xrp.Of(Math.Max(0.000001m, Math.Round(want * token.Value * 0.5m, 6))).ToCurrency();
                OfferFeePayer(world, offer, 6);
                first = offer;
                break;
            }

            case 2:
            {
                ulong drops = (ulong)world.Random.Next(1, 3 * (int)ReserveIncrement);
                Payment payment = PayTx(world, Taker, Dest, Xrp.Parse(drops.ToString(CultureInfo.InvariantCulture)), null, 0, 100);
                if (ticket)
                    (payment.Sequence, payment.TicketSequence) = (0, 50);
                first = payment;
                break;
            }

            default:
            {
                Payment payment = PayTx(world, Taker, Dest, token.Of(want), Xrp.Of(Math.Round(want * token.Value * 1.5m, 6)), PaymentFlags.tfPartialPayment, 100);
                if (ticket)
                    (payment.Sequence, payment.TicketSequence) = (0, 50);
                first = payment;
                break;
            }
        }

        object second = world.Chance(50)
            ? Bid(world, Taker, token, Xrp, Wanted(world, market), 101, 0)
            : PayTx(world, Taker, Dest, token.Of(want), Xrp.Of(Math.Round(want * token.Value * 1.5m, 6)), PaymentFlags.tfPartialPayment, 101);
        return (first, second);
    }

    // ---- books of a given size, for memory and time ----

    /// <summary>
    /// One book of <paramref name="count"/> offers selling USD for XRP, all at one price or each at its own,
    /// with the offer and the payment that take it whole, and those that take a little of it.
    /// </summary>
    internal static (DexSnapshot Snapshot, OfferCreate Whole, Payment Pay, OfferCreate Little, Payment LittlePay) Sized(int count, bool onePrice)
    {
        Builder world = new Builder(new Random(1), 1);
        world.Of(Usd.Issuer).DefaultRipple = true;
        decimal total = 0;
        for (int i = 0; i < count; i++)
        {
            string owner = Address("owner" + (i % 10).ToString(CultureInfo.InvariantCulture));
            Endow(world, owner, Xrp, Usd, 100_000_000);
            decimal price = onePrice ? 20m : 20m + 0.0001m * i;
            world.Offer(owner, Xrp, Usd, Xrp.Of(price), Usd.Of(10));
            total += 10;
        }

        FundTaker(world, Taker, Xrp, Usd, 100_000_000);
        world.Trust(Taker, Usd);
        world.Trust(Dest, Usd);
        world.Of(Dest);
        OfferCreate whole = OfferTx(Taker, Usd, Xrp, total, total * 3, 100, 0);
        OfferCreate little = OfferTx(Taker, Usd, Xrp, 0.01m, 0.03m, 100, 0);
        Payment pay = PayTx(world, Taker, Dest, Usd.Of(total), Xrp.Of(total * 3), PaymentFlags.tfPartialPayment, 100);
        Payment littlePay = PayTx(world, Taker, Dest, Usd.Of(0.01m), Xrp.Of(0.03m), 0, 100);
        return (world.Build(mayBePartial: false), whole, pay, little, littlePay);
    }

    // ---- inputs as text ----

    /// <summary>Everything that was generated, as text: what the hash of a case covers.</summary>
    internal static string Describe(World world)
    {
        List<string> fields = new List<string> { "rules=" + world.Rules };
        ResultText.Write("snapshot", world.Snapshot, null, fields);
        Describe("first", world.First, fields);
        Describe("second", world.Second, fields);
        return string.Join("\n", fields);
    }

    private static void Describe(string name, object transaction, List<string> fields)
    {
        void Add(string field, object value)
        {
            if (value != null)
                fields.Add(name + "." + field + "=" + Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        static string Money(Currency amount) =>
            amount == null ? null : amount.CurrencyCode + "|" + amount.Issuer + "|" + amount.MPTokenIssuanceID + "|" + amount.Value;

        switch (transaction)
        {
            case PlainOffer plain:
                Add("plain", plain.Account + " " + ResultText.Amount(plain.TakerPays) + " " + ResultText.Amount(plain.TakerGets) + " " +
                    plain.Fee.ToString(CultureInfo.InvariantCulture) + " " + plain.Flags);
                break;
            case OfferCreate offer:
                Add("account", offer.Account);
                Add("pays", Money(offer.TakerPays));
                Add("gets", Money(offer.TakerGets));
                Add("fee", Money(offer.Fee));
                Add("sequence", offer.Sequence);
                Add("ticket", offer.TicketSequence);
                Add("cancel", offer.OfferSequence);
                Add("expiration", offer.Expiration?.Ticks);
                Add("flags", (uint?)offer.Flags);
                Add("domain", offer.DomainID);
                Add("sponsor", offer.Sponsor);
                Add("delegate", offer.Delegate);
                Add("sponsorflags", (uint?)offer.SponsorFlags);
                break;
            case Payment payment:
                Add("account", payment.Account);
                Add("destination", payment.Destination);
                Add("tag", payment.DestinationTag);
                Add("amount", Money(payment.Amount));
                Add("sendmax", Money(payment.SendMax));
                Add("delivermin", Money(payment.DeliverMin));
                Add("fee", Money(payment.Fee));
                Add("sequence", payment.Sequence);
                Add("ticket", payment.TicketSequence);
                Add("flags", (uint?)payment.Flags);
                Add("domain", payment.DomainID);
                Add("sponsor", payment.Sponsor);
                Add("delegate", payment.Delegate);
                Add("sponsorflags", (uint?)payment.SponsorFlags);
                Add("credentials", payment.CredentialIDs == null ? null : string.Join(",", payment.CredentialIDs));
                Add("paths", payment.Paths == null
                    ? null
                    : string.Join(";", payment.Paths.Select(path => string.Join(",",
                        path.Select(s => s.Account + "|" + s.CurrencyCode + "|" + s.Issuer + "|" + s.MPTokenIssuanceID)))));
                break;
        }
    }
}
