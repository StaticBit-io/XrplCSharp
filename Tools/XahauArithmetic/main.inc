// The vectors: one line for each call of a function of the node, "<switch> <operation> <operands> = <result>",
// with the switch of fixUniversalNumber off and on. An amount is <X|I>:<sign and mantissa>e<exponent>,
// X the native currency and I a token. "!error" is an exception of the node.
//
// Random rounds first, then the edges, which chance would not reach. Both come out of the same seed on
// every run. One kind of line is left out and counted: the native currency times itself with a product above
// 10^17 drops, which the node returns without a check of the range and no offer or payment computes.
//
// A zero is written without a sign, whatever the flag of the node says: an amount of the port that is zero has none.

static std::uint64_t seed = 20261226;
static std::uint64_t rnd() { seed ^= seed << 13; seed ^= seed >> 7; seed ^= seed << 17; return seed; }

static std::string fmt(Asset k, bool n, std::uint64_t v, int e) { return std::string(1, k.k) + ":" + (n && v ? "-" : "") + std::to_string(v) + "e" + std::to_string(e); }
static std::string fmt(STAmount const& a) { return fmt(a.asset(), a.negative(), a.mantissa(), a.exponent()); }
static std::string fmt(IOUAmount const& a) { return fmt(Asset('I'), a.mantissa() < 0, a.mantissa() < 0 ? -a.mantissa() : a.mantissa(), a.exponent()); }
static std::string two(Amounts const& x) { return fmt(x.in) + " " + fmt(x.out); }
static std::string flag(bool b) { return b ? " 1" : " 0"; }

static char const* state = "off";
static std::uint64_t written = 0, leftOut = 0, notTried = 0;

struct LeftOut {};

template <class F>
static void line(std::string const& call, F f)
{
    std::string r;
    try { r = f(); }
    catch (LeftOut const&) { ++leftOut; return; }
    catch (std::exception const&) { r = "!error"; }
    ++written;
    std::printf("%s %s = %s\n", state, call.c_str(), r.c_str());
}

// A product of the native currency with itself that is beyond what a ledger holds.
static std::string product(STAmount const& a, STAmount const& b, STAmount const& r)
{
    if (a.native() && b.native() && r.native() && r.mantissa() > STAmount::cMaxNativeN)
        throw LeftOut{};
    return fmt(r);
}

static void multiplications(STAmount const& a, STAmount const& b, Asset t, bool up)
{
    std::string p = fmt(a) + " " + fmt(b) + " " + t.k;
    line("mulRound " + p + flag(up), [&] { return product(a, b, mulRound(a, b, t, up)); });
    line("mulRoundStrict " + p + flag(up), [&] { return product(a, b, mulRoundStrict(a, b, t, up)); });
}

static void divisions(STAmount const& a, STAmount const& b, Asset t, bool up)
{
    std::string p = fmt(a) + " " + fmt(b) + " " + t.k;
    line("divRound " + p + flag(up), [&] { return fmt(divRound(a, b, t, up)); });
    line("divRoundStrict " + p + flag(up), [&] { return fmt(divRoundStrict(a, b, t, up)); });
}

static void plain(STAmount const& a, STAmount const& b, Asset t)
{
    std::string p = fmt(a) + " " + fmt(b) + " " + t.k;
    line("divide " + p, [&] { return fmt(divide(a, b, t)); });
    line("multiply " + p, [&] { return product(a, b, multiply(a, b, t)); });
}

static void sums(STAmount const& a, STAmount const& c)
{
    line("add " + fmt(a) + " " + fmt(c), [&] { return fmt(a + c); });
    line("subtract " + fmt(a) + " " + fmt(c), [&] { return fmt(a - c); });
    if (!a.native())
        line("iouAdd " + fmt(a) + " " + fmt(c), [&] { IOUAmount x = a.iou(); x += c.iou(); return fmt(x); });
}

static std::uint64_t rate(STAmount const& out, STAmount const& in)
{
    std::uint64_t const q = getRate(out, in);
    line("getRate " + fmt(out) + " " + fmt(in), [&] { return std::to_string(q); });
    return q;
}

static void ratio(STAmount const& r, std::uint32_t num, std::uint32_t den, bool up)
{
    line("mulRatio " + fmt(r) + " " + std::to_string(num) + " " + std::to_string(den) + flag(up), [&] {
        return r.native() ? fmt(STAmount(mulRatio(r.xrp(), num, den, up))) : fmt(mulRatio(r.iou(), num, den, up)); });
}

static void ceilIn(std::uint64_t q, Amounts const& am, STAmount const& limit, bool up)
{
    std::string call = std::to_string(q) + " " + fmt(am.in) + " " + fmt(am.out) + " " + fmt(limit);
    line("ceilIn " + call + " 1", [&] { return two(Quality(q).ceil_in(am, limit)); });
    line("ceilInStrict " + call + flag(up), [&] { return two(Quality(q).ceil_in_strict(am, limit, up)); });
}

static void ceilOut(std::uint64_t q, Amounts const& am, STAmount const& limit, bool up)
{
    std::string call = std::to_string(q) + " " + fmt(am.in) + " " + fmt(am.out) + " " + fmt(limit);
    line("ceilOut " + call + " 1", [&] { return two(Quality(q).ceil_out(am, limit)); });
    line("ceilOutStrict " + call + flag(up), [&] { return two(Quality(q).ceil_out_strict(am, limit, up)); });
}

// The rounding of a tick size, as CreateOffer::applyGuts applies it (CreateOffer.cpp:1081-1103): the only line that
// composes several functions of the node. "!none" is an offer that rounds to nothing.
static void tickSize(STAmount const& pays, STAmount const& gets, int digits, bool sell)
{
    line("tickSize " + fmt(pays) + " " + fmt(gets) + " " + std::to_string(digits) + flag(sell), [&] {
        STAmount p = pays, g = gets;
        STAmount const r = Quality(getRate(g, p)).round(digits).rate();
        if (sell)
            p = multiply(g, r, p.asset());
        else
            g = divide(p, r, g.asset());
        return !p || !g ? std::string("!none") : fmt(p) + " " + fmt(g);
    });
}

static void composed(std::uint64_t q, std::uint64_t q2)
{
    line("composed " + std::to_string(q) + " " + std::to_string(q2), [&] { return std::to_string(composed_quality(Quality(q), Quality(q2)).m_value); });
}

// ---- random ----

static STAmount amount(char k, bool neg)
{
    bool n = neg && rnd() % 4 == 0;
    if (rnd() % 60 == 0) return STAmount(Asset(k));
    if (k == 'X')
    {
        std::uint64_t cap = 1;
        for (int d = 1 + rnd() % 16; d > 0; --d) cap *= 10;
        std::uint64_t const drops = 1 + rnd() % cap;
        return STAmount(Asset('X'), drops, 0, n);
    }
    std::uint64_t m;
    switch (rnd() % 8)
    {
        case 0: m = STAmount::cMinValue + rnd() % 20; break;
        case 1: m = STAmount::cMaxValue - rnd() % 20; break;
        case 2: { std::uint64_t t = 1000000000000ull; m = (1000 + rnd() % 9000) * t; break; }
        default: m = STAmount::cMinValue + rnd() % (9 * STAmount::cMinValue);
    }
    int e;
    if (rnd() % 6 == 0) e = -96 + int(rnd() % 177);
    else e = -19 + int(rnd() % 12);
    return STAmount(Asset('I'), m, e, n);
}

static char kind() { return rnd() % 3 == 0 ? 'X' : 'I'; }

// An amount near another one, or any.
static STAmount near(STAmount const& x)
{
    if (rnd() % 2) return amount(x.asset().k, false);
    if (x.native()) { std::uint64_t const d = 1 + rnd() % x.mantissa(); return STAmount(x.asset(), d); }
    std::uint64_t const m = STAmount::cMinValue + rnd() % (9 * STAmount::cMinValue);
    int const e = x.exponent() - int(rnd() % 3);
    return STAmount(x.asset(), m, e);
}

static void random(int rounds)
{
    for (int i = 0; i < rounds; ++i)
    {
        char const ka = kind();
        STAmount a = amount(ka, true);
        char const kb = kind();
        STAmount b = amount(kb, true);
        Asset t(kind());
        bool up = rnd() % 2;
        multiplications(a, b, t, up);
        divisions(a, b, t, up);
        plain(a, b, t);

        STAmount c = amount(a.asset().k, true);
        if (a.asset().k == 'I' && a && rnd() % 4 == 0)
        {
            std::uint64_t m = a.mantissa() + rnd() % 41;
            m = m < 20 + STAmount::cMinValue ? STAmount::cMinValue : m - 20;
            c = STAmount(a.asset(), std::min(m, STAmount::cMaxValue + 0), a.exponent(), !a.negative());
        }
        sums(a, c);

        // A quality of zero is no quality, so the offer is drawn again; getRate has its line each time.
        std::uint64_t q = 0;
        STAmount in(Asset('I')), out(Asset('I'));
        while (!q || !in || !out)
        {
            char const ki = kind();
            in = amount(ki, false);
            char const ko = kind();
            out = amount(ko, false);
            q = rate(out, in);
        }
        Amounts const am(in, out);
        STAmount const li = near(in);
        STAmount const lo = near(out);
        bool const r = rnd() % 2;
        ceilIn(q, am, li, r);
        ceilOut(q, am, lo, r);
        std::uint64_t q2 = 0;
        while (!q2)
        {
            STAmount const first = amount('I', false);
            STAmount const second = amount('I', false);
            q2 = getRate(first, second);
        }
        composed(q, q2);

        STAmount const amt = amount(kind(), true);
        std::uint32_t const fee = 1000000000u + rnd() % 1000000001u;
        std::uint32_t num, den;
        switch (rnd() % 3)
        {
            case 0: num = fee; den = 1000000000u; break;
            case 1: num = 1000000000u; den = fee; break;
            default: num = std::uint32_t(rnd()); den = 1 + rnd() % 4000000000u;
        }
        ratio(amt, num, den, rnd() % 2);
    }
}

// ---- the edges ----

static STAmount token(std::uint64_t m, int e, bool n = false) { return STAmount(Asset('I'), m, e, n); }
static STAmount native(std::uint64_t drops, bool n = false) { return STAmount(Asset('X'), drops, 0, n); }

// Sums that come out 9, 10 and 11 units of the last digit: the node makes zero of up to 10.
static void smallSums()
{
    for (bool n : {false, true})
        for (std::uint64_t k : {9u, 10u, 11u})
        {
            for (std::uint64_t m : {1000000000000020ull, 5000000000000000ull, 9999999999999999ull})
                for (int e : {-96, -15, 0, 80})
                    sums(token(m, e, n), token(m - k, e, !n));
            // The same after the smaller exponent has been aligned, which cuts the last digit of b.
            for (int e : {-95, -15, 0, 80})
                for (std::uint64_t cut : {0u, 5u, 9u})
                    sums(token(1000000000000000ull + k - 1, e, n), token(9999999999999990ull + cut, e - 1, !n));
            sums(native(1000000 + k, n), native(1000000, !n));
        }
}

static void farExponents()
{
    std::uint64_t const mantissas[] = {1000000000000000ull, 1234567890123456ull, 5000000000000005ull, 9999999999999999ull};
    for (int d : {1, 12, 13, 14, 15, 16, 17})
        for (int e : {-15, 0, -96 + d, 80})
            for (std::uint64_t m : mantissas)
                for (std::uint64_t n : mantissas)
                    for (int signs = 0; signs < 4; ++signs)
                    {
                        STAmount const a = token(m, e, signs & 1);
                        STAmount const b = token(n, e - d, signs & 2);
                        sums(a, b);
                        sums(b, a);
                    }
}

// Both ends of the range of mantissa and exponent, and native amounts above 10^16 drops. An offer may ask for more
// drops than exist; the largest such amounts are tried with the switch off, the state of the network.
static std::vector<STAmount> ends()
{
    std::vector<STAmount> values = {
        token(9999999999999999ull, 80), token(1000000000000000ull, 80), token(9999999999999999ull, -96),
        token(1000000000000000ull, -96), token(1000000000000001ull, -96), token(9999999999999999ull, 80, true),
        token(1000000000000000ull, -96, true), token(1000000000000000ull, -15), token(1000000000000000ull, -14),
        token(1000000000000000ull, -16), token(5000000000000000ull, -16), token(9999999999999999ull, -16),
        token(3333333333333333ull, -16), token(7000000000000000ull, 1), token(1000000000000000ull, 17),
        native(1), native(3), native(10), native(3000000000ull), native(10000000000000001ull), native(99999999999999999ull),
        native(100000000000000000ull), native(100000000000000000ull, true), native(7, true),
    };
    if (getSTNumberSwitchover())
        notTried = std::erase_if(values, [](STAmount const& v) { return v.native() && v.mantissa() > 10000000000000001ull; });
    return values;
}

static void rangeEnds()
{
    std::vector<STAmount> const values = ends();
    std::pair<std::uint32_t, std::uint32_t> const ratios[] = {
        {1000000001u, 1000000000u}, {1000000000u, 1000000001u}, {2000000000u, 1000000000u},
        {1000000000u, 2000000000u}, {1u, 3u}, {4294967295u, 1u}, {1u, 4294967295u}};
    for (STAmount const& a : values)
    {
        for (STAmount const& b : values)
        {
            for (char t : {'I', 'X'})
            {
                for (bool up : {false, true})
                {
                    multiplications(a, b, Asset(t), up);
                    divisions(a, b, Asset(t), up);
                }
                plain(a, b, Asset(t));
            }
            if (!a.native() && !b.native())
                sums(a, b);
            std::uint64_t const q = rate(a, b);
            if (q && a && b && !a.negative() && !b.negative())
            {
                // The offer takes b and gives a.
                for (bool up : {false, true})
                {
                    ceilIn(q, Amounts(b, a), b.native() ? native(1) : token(1000000000000000ull, -96), up);
                    ceilOut(q, Amounts(b, a), a.native() ? native(1) : token(1000000000000000ull, -96), up);
                }
                composed(q, q);
            }
        }
        for (auto const& [num, den] : ratios)
            for (bool up : {false, true})
                ratio(a, num, den, up);
    }
}

// Native results from fractions of 0.4, 0.5 and 0.6 drops.
static void fractions()
{
    STAmount const one = token(1000000000000000ull, -15);
    STAmount const ten = token(1000000000000000ull, -14);
    STAmount const hundred = token(1000000000000000ull, -13);
    std::uint64_t const q1 = getRate(one, one);
    for (std::uint64_t n : {0ull, 1ull, 2ull, 9ull, 1000000ull, 123456789012ull})
        for (std::uint64_t f : {4ull, 5ull, 6ull})
            for (bool negative : {false, true})
            {
                std::uint64_t const tenths = 10 * n + f;
                STAmount const v = STAmount(Asset('I'), tenths, -1, negative);
                STAmount const w = STAmount(Asset('I'), tenths, 0, negative);
                Asset const x('X');
                for (bool up : {false, true})
                {
                    multiplications(v, one, x, up);
                    divisions(w, ten, x, up);
                    ratio(native(tenths, negative), 1, 10, up);
                    ratio(STAmount(Asset('I'), tenths, -1, negative), 1, 1, up);
                }
                plain(v, one, x);
                plain(w, ten, x);
                if (!negative)
                {
                    STAmount const big = native(10000000000000000ull);
                    STAmount const bigToken = token(1000000000000000ull, 1);
                    for (bool up : {false, true})
                    {
                        ceilOut(q1, Amounts(big, bigToken), v, up);
                        ceilIn(q1, Amounts(bigToken, big), v, up);
                        // A rate of a tenth of f drops for each unit.
                        ceilOut(getRate(ten, STAmount(Asset('I'), f, 0)), Amounts(big, bigToken), w, up);
                        ceilIn(getRate(hundred, STAmount(Asset('I'), f, 1)), Amounts(bigToken, big), STAmount(Asset('I'), tenths, -2), up);
                    }
                }
            }
}

// Ratios of negative amounts, and offers of two assets under every tick size.
static void thin()
{
    for (int i = 0; i < 400; ++i)
    {
        STAmount a = amount(kind(), false);
        while (!a)
            a = amount(a.asset().k, false);
        STAmount const negative = a.native() ? native(a.mantissa(), true) : token(a.mantissa(), a.exponent(), true);
        std::uint32_t const fee = 1000000000u + rnd() % 1000000001u;
        std::uint32_t num = fee, den = 1000000000u;
        if (i % 3 == 1) std::swap(num, den);
        if (i % 3 == 2) { num = std::uint32_t(rnd()); den = 1 + rnd() % 4000000000u; }
        ratio(negative, num, den, i % 2);
    }
    for (int i = 0; i < 600; ++i)
    {
        STAmount pays(Asset('I')), gets(Asset('I'));
        while (!pays || !gets)
        {
            char const kp = kind();
            pays = amount(kp, false);
            char const kg = kp == 'X' ? 'I' : kind();
            gets = amount(kg, false);
        }
        tickSize(pays, gets, 3 + i % 13, rnd() % 2);
    }
}

static int run(int rounds)
{
    for (int s = 0; s < 2; ++s)
    {
        setSTNumberSwitchover(s == 1);
        state = s ? "on" : "off";
        random(rounds);
        smallSums();
        farExponents();
        rangeEnds();
        fractions();
        thin();
    }
    // run.sh puts these lines at the head of the file.
    std::printf("# lines %llu\n", static_cast<unsigned long long>(written));
    std::printf("# left out %llu: native times native with a product above 10^17 drops\n", static_cast<unsigned long long>(leftOut));
    std::printf("# not tried with the switch on: %llu values of the edges, the native amounts above 10^16+1 drops\n",
        static_cast<unsigned long long>(notTried));
    return 0;
}
