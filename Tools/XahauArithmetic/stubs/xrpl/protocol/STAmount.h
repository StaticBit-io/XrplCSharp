// Declarations after include/xrpl/protocol/STAmount.h, Quality.h and XRPAmount.h of xahaud, Copyright (c) 2012, 2013
// Ripple Labs Inc. and the developers of xahaud, ISC License: Xahau/Protocol/xahaud/LICENSE.md.
//
// The parts of STAmount that its arithmetic needs, without serialization. The functions
// themselves are taken from the sources of the node by extract.py.
#pragma once
#include <xrpl/basics/Number.h>
#include <xrpl/basics/contract.h>
#include <xrpl/beast/utility/Zero.h>
#include <xrpl/beast/utility/instrumentation.h>
#include <xrpl/protocol/IOUAmount.h>
#include <boost/multiprecision/cpp_int.hpp>
#include <algorithm>
#include <cstdint>
#include <limits>
#include <string>
namespace ripple {
struct SField {};
inline SField const sfNone;
struct Issue { int currency = 0; bool operator==(Issue const&) const = default; };
struct MPTIssue { bool operator==(MPTIssue const&) const = default; };
struct Asset {
    char k = 'I';
    Asset() = default;
    Asset(Issue const& i) : k(i.currency == 0 ? 'X' : 'I') {}
    Asset(char c) : k(c) {}
    bool native() const { return k == 'X'; }
    template <class T> bool holds() const { return std::is_same_v<T, Issue>; }
};
inline Asset noIssue() { return Asset('I'); }
struct XRPAmount {
    using value_type = std::int64_t;
    value_type d = 0;
    XRPAmount() = default;
    explicit XRPAmount(value_type v) : d(v) {}
    explicit XRPAmount(Number const& x) : d(static_cast<value_type>(x)) {}
    value_type drops() const { return d; }
    value_type value() const { return d; }
};
struct MPTAmount {
    using value_type = std::int64_t;
    value_type d = 0;
    explicit MPTAmount(value_type v) : d(v) {}
    explicit MPTAmount(Number const& x) : d(static_cast<value_type>(x)) {}
    value_type value() const { return d; }
    MPTAmount operator+(MPTAmount o) const { return MPTAmount(d + o.d); }
};
bool getSTAmountCanonicalizeSwitchover();
class STAmount {
public:
    Asset mAsset; std::uint64_t mValue = 0; int mOffset = 0; bool mIsNegative = false;
public:
    static const int cMinOffset = -96; static const int cMaxOffset = 80;
    static const std::uint64_t cMinValue = 1000000000000000ull;
    static const std::uint64_t cMaxValue = 9999999999999999ull;
    static const std::uint64_t cMaxNativeN = 100000000000000000ull;
    struct unchecked { explicit unchecked() = default; };
    STAmount(SField const&, Asset const& a, std::uint64_t m, int e, bool n, unchecked) : mAsset(a), mValue(m), mOffset(e), mIsNegative(n) {}
    STAmount(SField const&, Asset const& a, std::uint64_t m = 0, int e = 0, bool n = false) : mAsset(a), mValue(m), mOffset(e), mIsNegative(n) { canonicalize(); }
    STAmount(SField const&, std::int64_t m) : mAsset('X') { set(m); }
    STAmount(SField const&, std::uint64_t m, bool n = false) : mAsset('X'), mValue(m), mIsNegative(n) {}
    STAmount(Asset const& a, std::uint64_t m = 0, int e = 0, bool n = false) : mAsset(a), mValue(m), mOffset(e), mIsNegative(n) { canonicalize(); }
    STAmount(Asset const& a, std::int64_t m, int e = 0) : mAsset(a), mOffset(e) { set(m); canonicalize(); }
    STAmount(MPTIssue const&, MPTAmount const& v) : mAsset('M') { set(v.d); canonicalize(); }
    STAmount(XRPAmount const& v) : mAsset('X') { set(v.d); canonicalize(); }
    operator Number() const { return native() ? Number{xrp().d} : Number{iou()}; }
    int exponent() const noexcept { return mOffset; }
    bool native() const noexcept { return mAsset.native(); }
    template <class T> bool holds() const noexcept { return mAsset.holds<T>(); }
    template <class T> T get() const { return T{}; }
    bool negative() const noexcept { return mIsNegative; }
    std::uint64_t mantissa() const noexcept { return mValue; }
    Asset const& asset() const { return mAsset; }
    SField const& getFName() const { return sfNone; }
    explicit operator bool() const noexcept { return mValue != 0; }
    XRPAmount xrp() const; IOUAmount iou() const; MPTAmount mpt() const;
    STAmount& operator=(IOUAmount const& iou);
    void set(std::int64_t v); void canonicalize();
};
STAmount amountFromQuality(std::uint64_t rate);
bool operator==(STAmount const&, STAmount const&);
bool operator<(STAmount const&, STAmount const&);
inline bool operator>(STAmount const& a, STAmount const& b) { return b < a; }
inline bool operator<=(STAmount const& a, STAmount const& b) { return !(b < a); }
inline bool operator==(STAmount const& a, beast::Zero) { return a.mantissa() == 0; }
STAmount operator+(STAmount const&, STAmount const&);
STAmount operator-(STAmount const&);
STAmount operator-(STAmount const&, STAmount const&);
STAmount divide(STAmount const&, STAmount const&, Asset const&);
STAmount multiply(STAmount const&, STAmount const&, Asset const&);
STAmount mulRound(STAmount const&, STAmount const&, Asset const&, bool);
STAmount mulRoundStrict(STAmount const&, STAmount const&, Asset const&, bool);
STAmount divRound(STAmount const&, STAmount const&, Asset const&, bool);
STAmount divRoundStrict(STAmount const&, STAmount const&, Asset const&, bool);
std::uint64_t getRate(STAmount const& offerOut, STAmount const& offerIn);
struct Amounts { STAmount in, out; Amounts(STAmount const& i, STAmount const& o) : in(i), out(o) {} };
struct Quality {
    std::uint64_t m_value;
    explicit Quality(std::uint64_t v) : m_value(v) {}
    STAmount rate() const { return amountFromQuality(m_value); }
    Amounts ceil_in(Amounts const&, STAmount const&) const;
    Amounts ceil_in_strict(Amounts const&, STAmount const&, bool) const;
    Amounts ceil_out(Amounts const&, STAmount const&) const;
    Amounts ceil_out_strict(Amounts const&, STAmount const&, bool) const;
    Quality round(int digits) const;
};
Quality composed_quality(Quality const&, Quality const&);
}
