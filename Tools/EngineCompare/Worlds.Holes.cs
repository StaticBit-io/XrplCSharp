using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Xrpl.Amounts;
using Xrpl.Models.Common;
using Xrpl.Models.Transactions;
using Xrpl.Utils.Hashes;

using static Xrpl.Models.Common.Common;

namespace EngineCompare;

/// <summary>
/// The classes that reach what the first ones never do. They are numbered and seeded after them, so
/// that the cases of the first classes, and the list of their expected differences, do not move.
/// </summary>
internal static partial class Worlds
{
    /// <summary>The classes added, and how many of each there are for that many cases of the first ones.</summary>
    internal static readonly (string Name, int PerThousand)[] MoreClasses =
    {
        ("fields", 50), ("parties", 75), ("chains", 40), ("pools", 100), ("mptx", 50), ("rules", 200),
    };

    /// <summary>Classes added once more: their seeds are drawn after all others.</summary>
    internal static readonly (string Name, int PerThousand)[] LaterClasses = { ("mptown", 20), ("deep", 10) };

    /// <summary>One case of an added class. Its rules are drawn from its own seed.</summary>
    internal static World More(string name, int number, int seed)
    {
        Random random = new Random(seed);
        Builder world = new Builder(random, (uint)number + 1) { Extras = true };

        // The usual rule sets half of the time, so that the class is compared under them too.
        string rules = world.Chance(50) ? RuleSets[random.Next(RuleSets.Length)] : DrawRules(random);
        if (name == "rules")
            rules = DrawRules(random);
        if (name is "mptx" or "mptown" && world.Chance(70))
            rules = DrawRules(random, "MPTokensV2");

        (object first, object second) = name switch
        {
            "fields" => Fields(world),
            "parties" => Parties(world),
            "chains" => Chains(world),
            "pools" => Pooled(world),
            "mptx" => MptMore(world),
            "mptown" => MptOwned(world),
            "deep" => Deep(world),
            _ => Varied(world, rules),
        };

        return new World(name + "-" + number.ToString("D5", CultureInfo.InvariantCulture), world.Build(), first, second, rules);
    }

    /// <summary>A case for the loader: its ledger is what the node answers from.</summary>
    internal static World ToLoad(int number, int seed)
    {
        Random random = new Random(seed);
        Builder world = new Builder(random, (uint)number + 1) { Extras = true };
        string rules = RuleSets[number % RuleSets.Length];
        (object first, object second) = random.Next(9) switch
        {
            0 => Offer(world),
            1 => Bridge(world),
            2 => Pay(world),
            3 => DomainCase(world),
            4 => Amm(world),
            5 => Pooled(world),
            6 => Parties(world),
            7 => MptMore(world),
            _ => Reserve(world),
        };
        return new World("load", world.Build(mayBePartial: false), first, second, rules);
    }

    // ---- rule sets ----

    internal static readonly string[] RuleFlags =
    {
        "FixCleanup3_1_3", "FixCleanup3_2_0", "FixCleanup3_3_0", "FixCleanup3_4_0", "FixCleanup3_5_0", "LargeNumbers",
        "FixAMMv1_1", "FixAMMv1_2", "FixAMMv1_3", "MPTokensV2", "FixReducedOffersV2", "FixFillOrKill", "LendingProtocolV1_1",
    };

    /// <summary>
    /// Each flag on its own: <c>r:</c> and the flags that are on, for rules built by hand, or <c>f:</c>
    /// and the amendments of a <c>feature</c> answer, for rules built from one.
    /// </summary>
    internal static string DrawRules(Random random, string on = null, bool? features = null)
    {
        if (features == null && random.Next(3) != 0)
            return "r:" + string.Join(",", RuleFlags.Where(flag => random.Next(2) == 0 || flag == on));

        string[] amendments =
        {
            "fixCleanup3_1_3", "fixCleanup3_2_0", "fixCleanup3_3_0", "fixCleanup3_4_0", "fixCleanup3_5_0", "SingleAssetVault",
            "LendingProtocol", "MPTokensV2", "fixAMMv1_2", "fixAMMv1_3", "fixReducedOffersV2", "LendingProtocolV1_1",
        };
        List<string> named = new List<string>();
        foreach (string amendment in amendments)
        {
            // An amendment a node does not know is not named at all.
            int draw = random.Next(9);
            if (amendment == on)
                named.Add(amendment + "=1");
            else if (draw != 0)
                named.Add(amendment + (draw <= 4 ? "=1" : "=0"));
        }

        return "f:" + string.Join(",", named);
    }

    // ---- shared pieces ----

    private static DexTrustLine WithPeerLimit(DexTrustLine line, XrplAmount peerLimit) => new DexTrustLine
    {
        Account = line.Account,
        Balance = line.Balance,
        Limit = line.Limit,
        PeerLimit = peerLimit,
        QualityIn = line.QualityIn,
        QualityOut = line.QualityOut,
        PeerQualityIn = line.PeerQualityIn,
        PeerQualityOut = line.PeerQualityOut,
        NoRipple = line.NoRipple,
        PeerNoRipple = line.PeerNoRipple,
        Frozen = line.Frozen,
        FrozenByAccount = line.FrozenByAccount,
        DeepFrozen = line.DeepFrozen,
        Authorized = line.Authorized,
        PeerAuthorized = line.PeerAuthorized,
        Reserve = line.Reserve,
        PeerReserve = line.PeerReserve,
    };

    private static string LpCode(string name) => "03" + Hashes.HashCredential(Address(name), Address(name), "4B").Substring(0, 38);

    /// <summary>
    /// A pool of two assets at about the price of the market, sometimes listed as an account, a line
    /// or an MPToken too, as a node's ledger holds it.
    /// </summary>
    private static DexAmmPool AddPool(Builder world, Asset first, Asset second, decimal depth)
    {
        string name = "pool " + first.Currency.Currency + first.Currency.MptIssuanceId + first.Issuer + second.Currency.Currency +
            second.Currency.MptIssuanceId + second.Issuer;
        string account = Address(name);
        if (world.Pools.Any(p => p.Account == account))
            return world.Pools.First(p => p.Account == account);

        decimal other = depth * first.Value / second.Value * world.Between(0.96, 1.04);
        XrplAmount balance = first.Of(Math.Max(1, depth));
        XrplAmount balance2 = second.Of(Math.Max(1, other));
        bool slot = world.Chance(40);
        DexAmmPool pool = new DexAmmPool
        {
            Account = account,
            Balance = balance,
            Balance2 = balance2,
            TradingFee = (ushort)world.Random.Next(0, 1001),
            SlotAccount = slot ? world.Pick(Taker, Other) : null,
            SlotAuthAccounts = slot && world.Chance(40) ? new[] { Taker } : Array.Empty<string>(),
            SlotExpiration = slot ? (world.Chance(75) ? CloseTime + 1000 : CloseTime - 1000) : null,
            DiscountedFee = slot ? (ushort)world.Random.Next(0, 101) : (ushort)0,
            AssetFrozen = world.Chance(2),
            Asset2Frozen = world.Chance(2),
            LpTokenCurrency = world.Chance(60) ? LpCode(name) : null,
        };
        world.Pools.Add(pool);

        // The other order of the assets is as good a pool.
        if (world.Chance(55))
            ListPool(world, pool, first, second);
        return pool;
    }

    private static void ListPool(Builder world, DexAmmPool pool, Asset first, Asset second)
    {
        foreach ((Asset asset, XrplAmount held) in new[] { (first, pool.Balance), (second, pool.Balance2) })
        {
            if (asset.IsXrp)
            {
                world.Of(pool.Account).Balance = (ulong)Math.Round(Decimal(held) * 1_000_000m);
            }
            else if (asset.IsMpt)
            {
                world.Of(pool.Account);
                world.Holdings.Add(new DexMptHolding
                {
                    Account = pool.Account,
                    MptIssuanceId = asset.Currency.MptIssuanceId,
                    Amount = (ulong)Decimal(held),
                    Authorized = world.Chance(70),
                });
            }
            else
            {
                Line line = world.Trust(pool.Account, asset, Decimal(held));
                line.Limit = null;
                line.PeerAuthorized = world.Chance(70);
                if (world.Chance(4))
                    line.Frozen = true;
                if (world.Chance(3))
                    line.DeepFrozen = true;
            }
        }
    }

    private static Asset AssetOf(IssuedCurrency currency)
    {
        foreach (Asset known in new[] { Xrp, Usd, Eur, Gbp, Mpt1, Mpt2 })
        {
            if (XrplAmount.SameAsset(known.Currency, currency))
                return known;
        }

        return new Asset { Currency = currency, Value = 1 };
    }

    // ---- fields: the transaction's own fields ----

    private static (object, object) Fields(Builder world)
    {
        (object first, object second) = world.Random.Next(6) switch
        {
            0 => DirectXrp(world),
            1 => Offer(world),
            2 => Bridge(world),
            3 => Lines(world),
            _ => Pay(world),
        };
        foreach (object transaction in new[] { first, second })
            Vary(world, transaction);
        if (world.Chance(30))
            Malform(world, first);
        if (world.Chance(35))
            world.Of(Dest).DestTag = true;
        return (first, second);
    }

    private static void Vary(Builder world, object transaction)
    {
        Currency fee = world.Random.Next(8) switch
        {
            0 => null,
            1 => Fee(0),
            2 => Fee(10),
            3 => Fee((ulong)world.Random.Next(1, 5_000_000)),
            4 => Fee(100_000_000_000_000),
            _ => Fee((ulong)world.Random.Next(12, 1000)),
        };
        uint? Sequence(uint? was) => world.Random.Next(10) switch
        {
            0 => null,
            1 => 0,
            2 => (uint)world.Random.Next(1, 200),
            _ => was,
        };

        switch (transaction)
        {
            case OfferCreate offer:
                offer.Fee = fee;
                offer.Sequence = Sequence(offer.Sequence);
                break;
            case Payment payment:
                payment.Fee = fee;
                payment.Sequence = Sequence(payment.Sequence);
                if (world.Chance(45))
                    payment.DestinationTag = world.Chance(25) ? 0u : (uint)world.Random.Next(1, 1000);
                break;
        }
    }

    /// <summary>A transaction with something that preflight refuses, or that stands at the edge of what it takes.</summary>
    private static void Malform(Builder world, object transaction)
    {
        string zero = new string('0', 64);
        string Credential(int i) => i == 0
            ? Hashes.HashCredential(Taker, CredentialIssuer, CredentialType)
            : Hashes.HashCredential(Taker, Address("issuer" + i.ToString(CultureInfo.InvariantCulture)), CredentialType);

        if (transaction is OfferCreate offer)
        {
            switch (world.Random.Next(7))
            {
                case 0:
                    offer.DomainID = world.Pick(zero, string.Empty, Domain);
                    break;
                case 1:
                    offer.Flags = (offer.Flags ?? 0) | world.Pick(OfferCreateFlags.tfHybrid,
                        OfferCreateFlags.tfImmediateOrCancel | OfferCreateFlags.tfFillOrKill);
                    break;
                case 2:
                    offer.Expiration = RippleTime(0);
                    break;
                case 3:
                    offer.OfferSequence = 0;
                    break;
                case 4:
                    offer.TakerPays.Value = world.Pick("0", "-1");
                    break;
                case 5:
                    offer.TakerGets.Value = world.Pick("0", "-1");
                    break;
                default:
                    offer.TakerGets = offer.TakerPays;
                    break;
            }

            return;
        }

        if (transaction is not Payment payment)
            return;

        switch (world.Random.Next(8))
        {
            case 0:
                payment.CredentialIDs = world.Random.Next(5) switch
                {
                    0 => new List<string> { zero },
                    1 => new List<string> { Credential(0), zero },
                    2 => new List<string> { Credential(0), Credential(0) },
                    3 => new List<string>(),
                    _ => Enumerable.Range(0, world.Random.Next(8, 10)).Select(Credential).ToList(),
                };
                break;
            case 1:
                payment.DomainID = world.Pick(zero, string.Empty);
                break;
            case 2:
                payment.Amount.Value = world.Pick("0", "-1");
                break;
            case 3:
                payment.DeliverMin = new Currency
                {
                    CurrencyCode = payment.Amount.CurrencyCode,
                    Issuer = payment.Amount.Issuer,
                    MPTokenIssuanceID = payment.Amount.MPTokenIssuanceID,
                    Value = world.Pick("0", "1", "999999999999"),
                };
                break;
            case 4:
                // More paths, or longer ones, than a transaction may carry.
                PathStep step = Through(Usd);
                int paths = world.Random.Next(1, 9), length = world.Random.Next(1, 11);
                payment.Paths = Enumerable.Range(0, paths).Select(_ => Enumerable.Repeat(step, length).ToList()).ToList();
                break;
            case 5:
                payment.Paths = new List<List<PathStep>> { new List<PathStep> { new PathStep() } };
                break;
            case 6:
                payment.SendMax = world.Pick(payment.Amount, Xrp.Of(1).ToCurrency(), Usd.Of(-1).ToCurrency());
                break;
            default:
                payment.Flags = (PaymentFlags)(world.Random.Next(8) << 16);
                break;
        }
    }

    // ---- parties: issuers as owners, payers and payees ----

    private static (object, object) Parties(Builder world)
    {
        (Asset sells, Asset buys) = Pair(world);
        world.Of(Taker);
        world.Of(Dest);
        Issuers(world, sells, buys);
        Asset token = sells.IsXrp ? buys : sells;
        string issuer = token.Issuer;
        Account gateway = world.Of(issuer);
        if (world.Chance(8))
            gateway.GlobalFreeze = true;
        if (world.Chance(8))
            gateway.RequireAuth = true;

        Market market = Book(world, sells, buys, world.Random.Next(1, 15));
        foreach (Asset side in new[] { sells, buys }.Where(a => !a.IsXrp))
        {
            if (!world.Chance(55))
                continue;

            for (int i = world.Random.Next(1, 4); i > 0; i--)
            {
                Offering best = market.Book[world.Random.Next(market.Book.Count)];
                decimal amount = world.Between(1, 100);
                decimal price = amount * buys.Value / sells.Value * world.Between(0.97, 1.05);
                Offering own = world.Offer(side.Issuer, sells, buys, sells.Of(Math.Max(0.000001m, price)), buys.Of(amount));
                if (!buys.IsXrp && buys.Issuer != side.Issuer)
                    world.Trust(side.Issuer, buys, world.Chance(20) ? 0 : 1_000_000).PeerAuthorized = true;
                if (world.Chance(10))
                    own.Expiration = best.Expiration;
            }
        }

        world.Of(token.Issuer);
        FundTaker(world, Taker, sells, buys, 10_000_000);

        Line Held(string holder, decimal balance)
        {
            Line line = world.Trust(holder, token, balance);
            line.PeerAuthorized = !gateway.RequireAuth || world.Chance(70);
            line.Balance = balance;
            if (world.Chance(30))
                line.DeepFrozen = line.Frozen = true;
            else
                Spoil(world, line, token, 25);
            return line;
        }

        decimal value = world.Between(1, 100, world.Chance(50) ? 0 : 6);
        PaymentFlags Partial() => world.Chance(40) ? PaymentFlags.tfPartialPayment : 0;
        switch (world.Random.Next(5))
        {
            case 0:
            {
                // A holder gives the token back: one step, in which the freeze of the line is not asked about.
                Line line = Held(Taker, world.Chance(10) ? value / 2 : value * 3);
                if (world.Chance(20))
                    line.QualityIn = (uint)world.Random.Next(900_000_000, 1_100_000_000);
                Payment back = PayTx(world, Taker, issuer, token.Of(value), null, Partial(), 100);
                return (back, PayTx(world, Taker, issuer, token.Of(Math.Round(value * 0.5m, 6)), null, Partial(), 101));
            }

            case 1:
            {
                Held(Dest, world.Chance(50) ? 0 : world.Between(0, 50));
                Payment issue = PayTx(world, issuer, Dest, token.Of(value), null, Partial(), 100);
                gateway.Sequence = 100;
                return (issue, PayTx(world, issuer, Dest, token.Of(value), null, Partial(), 101));
            }

            case 2:
            {
                // To oneself, through the books: an exchange.
                Market unused = sells.IsXrp || buys.IsXrp ? null : Book(world, Xrp, buys, world.Random.Next(1, 6));
                if (unused != null)
                    Book(world, sells, Xrp, world.Random.Next(1, 6));
                if (!buys.IsXrp)
                    world.Trust(Taker, buys, 0).PeerAuthorized = true;
                decimal want = Math.Max(0.000001m, Wanted(world, market));
                XrplAmount sendMax = sells.Of(Math.Max(0.000001m, want * buys.Value / sells.Value * world.Between(0.9, 1.5)));
                Payment self = PayTx(world, Taker, Taker, buys.Of(want), sendMax, Partial(), 100);
                if (unused != null && world.Chance(60))
                    self.Paths = new List<List<PathStep>> { new List<PathStep> { Through(Xrp), Through(buys) } };
                Payment again = PayTx(world, Taker, Taker, buys.Of(want), sendMax, PaymentFlags.tfPartialPayment, 101);
                again.Paths = self.Paths;
                return (self, again);
            }

            case 3:
            {
                // Across the books to the issuer of what is bought.
                if (buys.IsXrp)
                    goto default;

                decimal want = Wanted(world, market);
                XrplAmount sendMax = sells.Of(Math.Max(0.000001m, want * buys.Value / sells.Value * world.Between(1, 1.5)));
                Payment redeem = PayTx(world, Taker, buys.Issuer, buys.Of(want), sendMax, Partial(), 100);
                return (redeem, PayTx(world, Taker, buys.Issuer, buys.Of(want), sendMax, PaymentFlags.tfPartialPayment, 101));
            }

            default:
            {
                // The issuer crosses the books itself.
                string taker = token.Issuer;
                if (!buys.IsXrp && buys.Issuer != taker)
                    world.Trust(taker, buys, 0).PeerAuthorized = true;
                if (!sells.IsXrp && sells.Issuer != taker)
                    world.Trust(taker, sells, 1_000_000).PeerAuthorized = true;
                OfferCreate offer = Bid(world, taker, buys, sells, Wanted(world, market), 100, OfferFlags(world));
                return (offer, Bid(world, taker, buys, sells, Wanted(world, market), 101, 0));
            }
        }
    }

    // ---- chains: rippling through accounts that hold what the next one issues ----

    private static (object, object) Chains(Builder world)
    {
        world.Of(Taker);
        List<string> nodes = new List<string> { Taker, Middle1, Middle2 };
        if (world.Chance(30))
            nodes.Add(Address("middle3"));
        nodes.Add(Dest);

        Asset Usdof(string issuer) => new Asset { Currency = new IssuedCurrency { Currency = "USD", Issuer = issuer }, Value = 2 };
        decimal amount = world.Between(1, 100, world.Chance(50) ? 0 : 6);
        uint Quality(int percent) => world.Chance(percent) ? (uint)world.Random.Next(850_000_000, 1_150_000_000) : 0;
        foreach (string node in nodes.Skip(1).Take(nodes.Count - 2))
        {
            Account account = world.Of(node);
            account.DefaultRipple = true;
            account.TransferRate = world.Chance(40) ? (uint)(1_000_000_000 + world.Random.Next(200_000_000)) : 0;
        }

        for (int i = 0; i + 1 < nodes.Count; i++)
        {
            // Mostly the sender's side holds what the receiver's issues, so that the step redeems.
            bool redeems = world.Chance(65);
            string holder = redeems ? nodes[i] : nodes[i + 1];
            string issuer = redeems ? nodes[i + 1] : nodes[i];
            decimal balance = redeems ? (world.Chance(10) ? Math.Round(amount / 3, 6) : amount * 3) : (world.Chance(70) ? 0 : 5);
            Line line = world.Trust(holder, Usdof(issuer), balance);
            line.PeerAuthorized = true;
            line.QualityIn = Quality(45);
            line.QualityOut = Quality(45);
            line.PeerQualityIn = Quality(25);
            line.PeerQualityOut = Quality(25);
            if (world.Chance(12))
                line.Limit = Usdof(issuer).Of(Math.Round(amount * world.Between(0.5, 1.5), 6)).ToString();
            Spoil(world, line, Usdof(issuer), 6);
        }

        string last = nodes[^2];
        Asset delivered = Usdof(world.Chance(50) ? last : Dest);
        List<PathStep> path = nodes.Skip(1).Take(nodes.Count - 2).Select(node => new PathStep { Account = node }).ToList();
        PaymentFlags flags = world.Chance(45) ? PaymentFlags.tfPartialPayment : 0;
        XrplAmount? sendMax = world.Chance(75) ? Usdof(Taker).Of(Math.Max(0.000001m, Math.Round(amount * world.Between(0.9, 2), 6))) : null;
        Payment payment = PayTx(world, Taker, Dest, delivered.Of(amount), sendMax, flags, 100);
        payment.Paths = new List<List<PathStep>> { path };
        Payment again = PayTx(world, Taker, Dest, delivered.Of(Math.Round(amount * world.Between(0.3, 1.5), 6)), sendMax,
            PaymentFlags.tfPartialPayment, 101);
        again.Paths = payment.Paths;
        return (payment, again);
    }

    // ---- pools: AMM in every place ----

    private static (object, object) Pooled(Builder world)
    {
        switch (world.Random.Next(8))
        {
            case 0:
            case 1:
            case 2:
                return Strands(world);
            case 3:
                return WithPools(world, Bridge(world), 1);
            case 4:
                return WithPools(world, Pay(world), 1);
            case 5:
                return WithPools(world, DomainCase(world), 1);
            case 6:
                return WithPools(world, MptMore(world), 1);
            default:
                return LpTokens(world);
        }
    }

    /// <summary>One to three pools on the books a world has, the two books of a bridge first.</summary>
    private static (object, object) WithPools(Builder world, (object, object) transactions, int least)
    {
        List<(Asset Pays, Asset Gets)> books = world.Offers.Select(o => (o.PaysAsset, o.GetsAsset)).Distinct()
            .Select(b => (AssetOf(b.PaysAsset.Currency), AssetOf(b.GetsAsset.Currency)))
            .OrderByDescending(b => b.Item1.IsXrp || b.Item2.IsXrp)
            .ToList();
        int count = Math.Min(books.Count, world.Random.Next(least, 4));
        for (int i = 0; i < count; i++)
        {
            (Asset pays, Asset gets) = books[i];
            decimal depth = world.Between(100, 100_000, 2);
            if (pays.IsMpt || gets.IsMpt)
                depth = world.Between(10_000, 1_000_000, 0);
            AddPool(world, pays, gets, depth);
        }

        return transactions;
    }

    /// <summary>
    /// Several strands with a pool on each book: the pools then offer slices that grow along the
    /// Fibonacci numbers, one more for each pass that takes one.
    /// </summary>
    private static (object, object) Strands(Builder world)
    {
        (Asset sells, Asset buys) = Pair(world);
        Asset[] others = new[] { Xrp, Usd, Eur, Gbp }.Where(a => a != sells && a != buys).OrderBy(_ => world.Random.Next()).Take(2).ToArray();
        world.Of(Taker);
        world.Of(Dest);
        Issuers(world, sells, buys, others[0], others[1]);
        foreach (Asset asset in new[] { sells, buys, others[0], others[1] }.Where(a => !a.IsXrp))
            world.Of(asset.Issuer).DefaultRipple = true;

        decimal depth = world.Between(100, 20_000, 2);
        List<List<PathStep>> paths = new List<List<PathStep>>();
        if (world.Chance(75))
            AddPool(world, sells, buys, depth);
        if (world.Chance(45))
            Book(world, sells, buys, world.Random.Next(1, 8));
        foreach (Asset through in others.Take(world.Random.Next(1, 3)))
        {
            paths.Add(new List<PathStep> { Through(through), Through(buys) });
            decimal middle = depth * sells.Value / through.Value;
            if (world.Chance(85))
                AddPool(world, sells, through, depth);
            else
                Book(world, sells, through, world.Random.Next(1, 8));
            if (world.Chance(85))
                AddPool(world, through, buys, middle);
            else
                Book(world, through, buys, world.Random.Next(1, 8));
            if (world.Chance(25))
                Book(world, through, buys, world.Random.Next(1, 8));
        }

        FundTaker(world, Taker, sells, buys, 100_000_000);
        if (!buys.IsXrp)
            world.Trust(Dest, buys).PeerAuthorized = true;

        decimal want = Math.Max(0.000001m, Math.Round(depth * sells.Value / buys.Value * world.Between(0.01, 1.5), 6));
        decimal pay = Math.Max(0.000001m, Math.Round(want * buys.Value / sells.Value * world.Between(0.9, 3), 6));
        PaymentFlags flags = world.Chance(70) ? PaymentFlags.tfPartialPayment : 0;
        if (world.Chance(15))
            flags |= PaymentFlags.tfLimitQuality;

        if (world.Chance(20))
        {
            // Offer crossing with a bridge: the pools on the two books through XRP and on the direct one.
            OfferCreate offer = Bid(world, Taker, buys, sells, want, 100, OfferFlags(world));
            return (offer, Bid(world, Taker, buys, sells, want, 101, 0));
        }

        Payment first = PayTx(world, Taker, Dest, buys.Of(want), sells.Of(pay), flags, 100);
        first.Paths = paths;
        Payment second = PayTx(world, Taker, Dest, buys.Of(Math.Max(0.000001m, Math.Round(want * world.Between(0.1, 1), 6))), sells.Of(pay),
            PaymentFlags.tfPartialPayment, 101);
        second.Paths = paths;
        return (first, second);
    }

    /// <summary>
    /// The LP token of a pool, traded and paid. Under <c>fixCleanup3_5_0</c> only an account
    /// authorized for both of the pool's assets may hold it.
    /// </summary>
    private static (object, object) LpTokens(Builder world)
    {
        (Asset one, Asset two) = Pair(world);
        world.Of(Taker);
        world.Of(Dest);
        Issuers(world, one, two);
        DexAmmPool pool = AddPool(world, one, two, world.Between(100, 10_000, 2));
        Asset token = new Asset
        {
            Currency = new IssuedCurrency { Currency = pool.LpTokenCurrency ?? LpCode("any"), Issuer = pool.Account },
            Value = 3,
        };
        world.Of(pool.Account).DefaultRipple = true;
        bool needsAuth = world.Chance(50);
        foreach (Asset asset in new[] { one, two }.Where(a => !a.IsXrp))
        {
            if (needsAuth)
                world.Of(asset.Issuer).RequireAuth = true;
            foreach (string holder in new[] { Taker, Dest, Other })
            {
                if (world.Chance(75))
                    world.Trust(holder, asset, 1000).PeerAuthorized = world.Chance(70);
            }
        }

        world.Trust(Taker, token, 1000);
        world.Trust(Dest, token, world.Chance(50) ? 0 : 10);
        world.Trust(Other, token, 1000);
        Asset money = world.Pick(Xrp, one);
        Market market = world.Chance(50) ? Book(world, money, token, world.Random.Next(1, 8)) : Book(world, token, money, world.Random.Next(1, 8));
        bool selling = market.Book[0].PaysAsset == money;
        (Asset sells, Asset buys) = selling ? (money, token) : (token, money);
        foreach (string owner in world.Offers.Select(o => o.Owner).Distinct().ToList())
        {
            foreach (Asset asset in new[] { one, two }.Where(a => !a.IsXrp))
            {
                if (world.Chance(70))
                    world.Trust(owner, asset).PeerAuthorized = world.Chance(80);
            }
        }

        FundTaker(world, Taker, sells, buys, 10_000_000);
        if (world.Chance(35))
        {
            Payment direct = PayTx(world, Taker, Dest, token.Of(world.Between(1, 100)), null,
                world.Chance(30) ? PaymentFlags.tfPartialPayment : 0, 100);
            return (direct, PayTx(world, Taker, Dest, token.Of(world.Between(1, 100)), null, PaymentFlags.tfPartialPayment, 101));
        }

        OfferCreate first = Bid(world, Taker, buys, sells, Wanted(world, market), 100, OfferFlags(world));
        return (first, Bid(world, Other, buys, sells, Wanted(world, market), 100, 0));
    }

    // ---- mptx: MPT where the first class does not put it ----

    private static (object, object) MptMore(Builder world)
    {
        world.Of(Taker);
        world.Of(Dest);
        bool domain = world.Chance(25);
        bool issuanceDomain = domain && world.Chance(60);
        if (domain)
        {
            world.Domains.Add(new DexDomain
            {
                DomainId = Domain,
                Owner = Address("gw1"),
                AcceptedCredentials = new[] { new DexCredentialType { Issuer = CredentialIssuer, CredentialType = CredentialType } },
            });
        }

        foreach (Asset mpt in new[] { Mpt1, Mpt2 })
        {
            string issuer = Address(mpt == Mpt1 ? "gw1" : "gw2");
            world.Of(issuer);
            world.Issuances.Add(new DexMptIssuance
            {
                MptIssuanceId = mpt.Currency.MptIssuanceId,
                Issuer = issuer,
                OutstandingAmount = 1_000_000_000,
                MaximumAmount = world.Chance(10) ? 1_000_100_000UL : null,
                TransferFee = (ushort)(world.Chance(40) ? world.Random.Next(0, 50_001) : 0),
                CanTrade = !world.Chance(3),
                CanTransfer = !world.Chance(3),
                Locked = world.Chance(2),
                RequireAuth = issuanceDomain || world.Chance(10),
                DomainId = issuanceDomain && world.Chance(70) ? Domain : null,
            });
        }

        Asset sells = world.Pick(Xrp, Usd, Mpt1, Mpt2);
        Asset buys = world.Pick(new[] { Xrp, Usd, Mpt1, Mpt2 }.Where(a => a != sells).ToArray());
        Asset through = new[] { Xrp, Mpt1, Mpt2, Eur }.Where(a => a != sells && a != buys).OrderBy(_ => world.Random.Next()).First();
        if (!sells.IsMpt && !buys.IsMpt && !through.IsMpt)
            through = Mpt1;
        Issuers(world, sells, buys, through);

        string domainId = domain ? Domain : null;
        bool bridged = world.Chance(55);
        Market market = null;
        if (!bridged || world.Chance(50))
            market = Book(world, sells, buys, world.Random.Next(1, 10), domainId);
        List<List<PathStep>> paths = null;
        if (bridged)
        {
            Book(world, sells, through, world.Random.Next(1, 8), domainId);
            Market last = Book(world, through, buys, world.Random.Next(1, 8), domainId);
            market ??= last;
            paths = new List<List<PathStep>> { new List<PathStep> { Through(through), Through(buys) } };
        }

        List<string> accounts = world.Offers.Select(o => o.Owner).Concat(new[] { Taker, Dest, Other }).Distinct().ToList();
        foreach (Asset mpt in new[] { sells, buys, through }.Where(a => a.IsMpt).Distinct())
        {
            string issuer = Address(mpt == Mpt1 ? "gw1" : "gw2");
            foreach (string account in accounts.Where(a => a != Address("broke") && a != issuer))
            {
                if (world.Chance(8))
                    continue;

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

        if (domain)
        {
            foreach (string member in accounts)
            {
                if (world.Chance(10))
                    continue;

                world.Credentials.Add(new DexCredential
                {
                    Subject = member,
                    Issuer = CredentialIssuer,
                    CredentialType = CredentialType,
                    Accepted = !world.Chance(3),
                    Expiration = world.Chance(5) ? CloseTime - 10 : null,
                });
            }
        }

        FundTaker(world, Taker, sells, buys, 10_000_000);
        FundTaker(world, Other, sells, buys, 10_000_000);
        if (!buys.IsXrp && !buys.IsMpt)
            world.Trust(Dest, buys).PeerAuthorized = true;
        decimal want = Math.Max(1, Math.Round(Wanted(world, market)));
        if (world.Chance(45))
        {
            OfferCreate offer = Bid(world, Taker, buys, sells, want, 100, OfferFlags(world));
            OfferCreate next = Bid(world, Other, buys, sells, want, 100, 0);
            offer.DomainID = next.DomainID = domainId;
            return (offer, next);
        }

        XrplAmount sendMax = sells.Of(Math.Max(1, Math.Round(want * buys.Value / sells.Value * world.Between(0.9, 2))));
        PaymentFlags flags = world.Chance(50) ? PaymentFlags.tfPartialPayment : 0;
        Payment first = PayTx(world, Taker, Dest, buys.Of(want), sendMax, flags, 100);
        Payment second = PayTx(world, Taker, Dest, buys.Of(want), sendMax, PaymentFlags.tfPartialPayment, 101);
        first.Paths = second.Paths = paths;
        first.DomainID = second.DomainID = domainId;
        return (first, second);
    }

    // ---- mptown: offers of an MPT's own issuer ----

    /// <summary>
    /// An MPT world in which the issuer has offers that give its MPT: it gives what it may still issue,
    /// which the maximum sometimes leaves little of.
    /// </summary>
    private static (object, object) MptOwned(Builder world)
    {
        (object, object) transactions = MptMore(world);
        List<(Asset Pays, Asset Gets, string Domain)> books = world.Offers
            .Where(o => o.GetsAsset.IsMpt)
            .Select(o => (o.PaysAsset, o.GetsAsset, o.DomainId))
            .Distinct()
            .ToList();
        foreach ((Asset pays, Asset gets, string domain) in books)
        {
            string issuer = Address(gets == Mpt1 ? "gw1" : "gw2");
            if (!pays.IsXrp && !pays.IsMpt && pays.Issuer != issuer)
                world.Trust(issuer, pays).PeerAuthorized = true;
            for (int i = world.Random.Next(1, 4); i > 0; i--)
            {
                decimal amount = world.Random.Next(100, 10_000);
                decimal price = amount * gets.Value / pays.Value * world.Between(0.9, 1.02);
                world.Offer(issuer, pays, gets, pays.Of(Math.Max(1, price)), gets.Of(amount), domain);
            }

            int at = world.Issuances.FindIndex(i => i.MptIssuanceId == gets.Currency.MptIssuanceId);
            if (at >= 0 && world.Chance(45))
            {
                DexMptIssuance old = world.Issuances[at];
                world.Issuances[at] = new DexMptIssuance
                {
                    MptIssuanceId = old.MptIssuanceId,
                    Issuer = old.Issuer,
                    OutstandingAmount = old.OutstandingAmount,
                    MaximumAmount = old.OutstandingAmount + (ulong)world.Random.Next(0, 15_000),
                    TransferFee = old.TransferFee,
                    CanTrade = old.CanTrade,
                    CanTransfer = old.CanTransfer,
                    Locked = old.Locked,
                    RequireAuth = old.RequireAuth,
                    DomainId = old.DomainId,
                };
            }
        }

        // A pool that takes in an MPT whose issuance asks for authorization: the pool's own account is
        // let through for another reason than a holder is.
        if (world.Chance(60))
        {
            foreach ((Asset pays, Asset gets) in world.Offers.Where(o => o.PaysAsset.IsMpt).Select(o => (o.PaysAsset, o.GetsAsset)).Distinct().Take(2).ToList())
            {
                AddPool(world, pays, gets, world.Between(10_000, 1_000_000, 0));
                int at = world.Issuances.FindIndex(i => i.MptIssuanceId == pays.Currency.MptIssuanceId);
                DexMptIssuance old = world.Issuances[at];
                world.Issuances[at] = new DexMptIssuance
                {
                    MptIssuanceId = old.MptIssuanceId,
                    Issuer = old.Issuer,
                    OutstandingAmount = old.OutstandingAmount,
                    MaximumAmount = old.MaximumAmount,
                    TransferFee = old.TransferFee,
                    CanTrade = old.CanTrade,
                    CanTransfer = old.CanTransfer,
                    Locked = old.Locked,
                    RequireAuth = true,
                    DomainId = old.DomainId,
                };

                // Half of them through a permissioned domain, which the pool's account is no member of.
                if (world.Chance(50))
                    ThroughDomain(world, at);
            }
        }

        return transactions;
    }

    /// <summary>The issuance's holders authorized through the domain, of which every account here is made a member.</summary>
    private static void ThroughDomain(Builder world, int at)
    {
        if (world.Domains.Count == 0)
        {
            world.Domains.Add(new DexDomain
            {
                DomainId = Domain,
                Owner = Address("gw1"),
                AcceptedCredentials = new[] { new DexCredentialType { Issuer = CredentialIssuer, CredentialType = CredentialType } },
            });
        }

        foreach (string member in world.Offers.Select(o => o.Owner).Concat(new[] { Taker, Dest, Other }).Distinct().ToList())
        {
            if (!world.Credentials.Any(c => c.Subject == member))
            {
                world.Credentials.Add(new DexCredential
                {
                    Subject = member,
                    Issuer = CredentialIssuer,
                    CredentialType = CredentialType,
                    Accepted = true,
                });
            }
        }

        DexMptIssuance old = world.Issuances[at];
        world.Issuances[at] = new DexMptIssuance
        {
            MptIssuanceId = old.MptIssuanceId,
            Issuer = old.Issuer,
            OutstandingAmount = old.OutstandingAmount,
            MaximumAmount = old.MaximumAmount,
            TransferFee = old.TransferFee,
            CanTrade = old.CanTrade,
            CanTransfer = old.CanTransfer,
            Locked = old.Locked,
            RequireAuth = old.RequireAuth,
            DomainId = Domain,
        };
    }

    // ---- deep: one pool beside a long book ----

    /// <summary>
    /// A pool beside a book of many prices, taken far: on one strand the pool fills up to each price in
    /// turn, until the limit of pool offers a transaction may take.
    /// </summary>
    private static (object, object) Deep(Builder world)
    {
        (Asset sells, Asset buys) = Pair(world);
        world.Of(Taker);
        world.Of(Dest);
        Issuers(world, sells, buys);
        foreach (Asset asset in new[] { sells, buys }.Where(a => !a.IsXrp))
            world.Of(asset.Issuer).DefaultRipple = true;

        AddPool(world, sells, buys, world.Between(20_000, 200_000, 2));
        decimal ratio = buys.Value / sells.Value;
        decimal step = world.Between(0.0005, 0.003);
        decimal total = 0;
        int count = world.Random.Next(32, 70);
        for (int i = 0; i < count; i++)
        {
            string owner = Address("owner" + (i % 8).ToString(CultureInfo.InvariantCulture));
            decimal amount = world.Between(1, 10);
            Endow(world, owner, sells, buys, 1_000_000);
            world.Offer(owner, sells, buys, sells.Of(amount * ratio * (1 + step * i)), buys.Of(amount));
            total += amount;
        }

        FundTaker(world, Taker, sells, buys, 100_000_000);
        if (!buys.IsXrp)
            world.Trust(Dest, buys).PeerAuthorized = true;
        decimal want = Math.Round(total * world.Between(5, 50, 2), 6);
        decimal pay = Math.Round(want * ratio * world.Between(1, 1.5), 6);
        if (world.Chance(30))
        {
            OfferCreate offer = OfferTx(Taker, buys, sells, want, pay, 100, world.Chance(50) ? OfferCreateFlags.tfSell : 0);
            return (offer, Bid(world, Taker, buys, sells, want, 101, 0));
        }

        Payment first = PayTx(world, Taker, Dest, buys.Of(want), sells.Of(pay), PaymentFlags.tfPartialPayment, 100);
        return (first, PayTx(world, Taker, Dest, buys.Of(want), sells.Of(pay), PaymentFlags.tfPartialPayment, 101));
    }

    /// <summary>
    /// A payment of an added class for a path search outside a transaction, under rules drawn for it:
    /// at least every other one built from a <c>feature</c> answer.
    /// </summary>
    internal static World ToSearch(int number, int seed)
    {
        string name = (number % 4) switch { 0 => "rules", 1 => "mptx", _ => "pools" };
        Random random = new Random(seed);
        World world;
        do
        {
            world = More(name, number, random.Next());
        }
        while (world.First is not Payment);

        string on = name == "mptx" ? "MPTokensV2" : null;
        return world with { Rules = DrawRules(random, on, features: number % 2 == 0 ? true : null) };
    }

    // ---- rules: the first classes under flags drawn one by one ----

    private static (object, object) Varied(Builder world, string rules)
    {
        bool trading = rules.StartsWith("r:", StringComparison.Ordinal)
            ? rules.Contains("MPTokensV2", StringComparison.Ordinal)
            : rules.Contains("MPTokensV2=1", StringComparison.Ordinal);
        switch (world.Random.Next(9))
        {
            case 0:
            case 1:
                return Offer(world);
            case 2:
                return world.Chance(50) ? WithPools(world, Bridge(world), 1) : Bridge(world);
            case 3:
                return world.Chance(50) ? WithPools(world, Pay(world), 1) : Pay(world);
            case 4:
                return Lines(world);
            case 5:
                return Amm(world);
            case 6:
                return Mpt(world, trading ? "newest" : "none");
            case 7:
                return DomainCase(world);
            default:
                return Reserve(world);
        }
    }

    // ---- limits of the engine ----

    /// <summary>
    /// Books large enough to meet the limits of one transaction: 1,000 offers a book step may take,
    /// 1,500 a flow may consider. Offers that have expired count and cost little.
    /// </summary>
    internal static IEnumerable<World> Limits()
    {
        yield return OneBook("limit-consume", 1100, 0, pay: false);
        yield return OneBook("limit-consume-expired", 20, 995, pay: false);
        yield return OneBook("limit-consume-expired-payment", 20, 995, pay: true);
        yield return OneBook("limit-consider", 1600, 0, pay: true, ownPrice: true);
        for (int i = 0; i < 3; i++)
            yield return TwoStrands("limit-consider-strands-" + i.ToString(CultureInfo.InvariantCulture), 890 + 4 * i);
    }

    private static void Fill(Builder world, Asset pays, Asset gets, int expired, int live, decimal step)
    {
        decimal ratio = gets.Value / pays.Value;
        for (int i = 0; i < expired + live; i++)
        {
            string owner = Address("owner" + (i % 10).ToString(CultureInfo.InvariantCulture));
            Endow(world, owner, pays, gets, 100_000_000);
            decimal price = ratio * 10 * (1 + step * i);
            Offering offer = world.Offer(owner, pays, gets, pays.Of(price), gets.Of(10));
            if (i < expired)
                offer.Expiration = CloseTime - 1;
        }
    }

    private static World OneBook(string id, int live, int expired, bool pay, bool ownPrice = false)
    {
        Builder world = new Builder(new Random(2), 1) { Extras = true };
        world.Of(Usd.Issuer).DefaultRipple = true;
        world.Of(Taker);
        Fill(world, Xrp, Usd, expired, live, ownPrice ? 0.00001m : 0);
        FundTaker(world, Taker, Xrp, Usd, 100_000_000);
        world.Trust(Taker, Usd);
        world.Trust(Dest, Usd);
        world.Of(Dest);
        decimal total = 10m * live;
        object first = pay
            ? PayTx(world, Taker, Dest, Usd.Of(total), Xrp.Of(total * 3), PaymentFlags.tfPartialPayment, 100)
            : OfferTx(Taker, Usd, Xrp, total, total * 3, 100, 0);
        object second = PayTx(world, Taker, Dest, Usd.Of(total), Xrp.Of(total * 3), PaymentFlags.tfPartialPayment, 101);
        return new World(id, world.Build(mayBePartial: false), first, second, "none");
    }

    /// <summary>A direct book and a bridge through a third asset, each with many expired offers before the live ones.</summary>
    private static World TwoStrands(string id, int expired)
    {
        Builder world = new Builder(new Random(3), 1) { Extras = true };
        foreach (Asset asset in Tokens)
            world.Of(asset.Issuer).DefaultRipple = true;
        world.Of(Taker);
        world.Of(Dest);
        Fill(world, Eur, Usd, expired, 40, 0.001m);
        Fill(world, Eur, Gbp, 590, 40, 0.001m);
        Fill(world, Gbp, Usd, 0, 40, 0.001m);
        world.Trust(Taker, Eur, 100_000_000).PeerAuthorized = true;
        world.Trust(Dest, Usd).PeerAuthorized = true;
        Payment first = PayTx(world, Taker, Dest, Usd.Of(1000), Eur.Of(5000), PaymentFlags.tfPartialPayment, 100);
        first.Paths = new List<List<PathStep>> { new List<PathStep> { Through(Gbp), Through(Usd) } };
        Payment second = PayTx(world, Taker, Dest, Usd.Of(10), Eur.Of(50), PaymentFlags.tfPartialPayment, 101);
        second.Paths = first.Paths;
        return new World(id, world.Build(mayBePartial: false), first, second, "none");
    }
}
