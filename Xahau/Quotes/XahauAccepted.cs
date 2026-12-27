using Xahau.Models.Common;

using Xrpl.AddressCodec;

namespace Xahau.Quotes;

/// <summary>
/// What a caller takes on himself, for one account whose hook he knows. There is nothing for
/// <see cref="XahauReservationKind.NotEnoughLoaded"/> and <see cref="XahauReservationKind.StateNotExact"/>: they cannot
/// be accepted.
/// </summary>
public sealed record XahauAccepted
{
    private XahauAccepted(XahauReservationKind kind, string account)
    {
        Kind = kind;
        Account = account;
    }

    internal XahauReservationKind Kind { get; }

    internal string Account { get; }

    /// <summary>The hook of this account can refuse the transaction, which costs the fee.</summary>
    /// <param name="account">The account of the hook: a classic address, or an X-address, whose tag does not count.</param>
    /// <exception cref="System.ArgumentNullException">It is null.</exception>
    /// <exception cref="System.ArgumentException">It is not the address of an account.</exception>
    public static XahauAccepted RefusalBy(string account) => For(XahauReservationKind.HookCanRefuse, account);

    /// <summary>The hook of this account can change its reserve, so that amounts and result can differ.</summary>
    /// <param name="account">The account of the hook: a classic address, or an X-address, whose tag does not count.</param>
    /// <exception cref="System.ArgumentNullException">It is null.</exception>
    /// <exception cref="System.ArgumentException">It is not the address of an account.</exception>
    public static XahauAccepted ReserveChangeBy(string account)
        => For(XahauReservationKind.HookCanChangeReserve, account);

    /// <summary>What is accepted, and for whom.</summary>
    public override string ToString()
        => $"{(Kind == XahauReservationKind.HookCanRefuse ? "refusal" : "reserve change")} by the hook of {Account}";

    private static XahauAccepted For(XahauReservationKind kind, string account)
    {
        string classic = Classic(account);
        LedgerText.CheckAccount(classic, nameof(account));
        return new XahauAccepted(kind, classic);
    }

    // The account that an X-address names, and every other text as it is.
    private static string Classic(string account)
    {
        if (account is not { Length: > 0 and <= 64 } || account[0] is not ('X' or 'T')
            || !XrplAddressCodec.IsValidXAddress(account))
        {
            return account;
        }

        XrplAddressCodec.CodecAddress named = XrplAddressCodec.XAddressToClassicAddress(account);
        // Decoding ignores four bytes that are zero in every address: one that has them is not taken for it.
        return XrplAddressCodec.ClassicAddressToXAddress(named.ClassicAddress, named.Tag, named.Test) == account
            ? named.ClassicAddress
            : account;
    }
}
