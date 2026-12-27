using Xahau.Models.Common;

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

    /// <summary>Its hook can refuse the transaction, which costs the fee.</summary>
    /// <param name="account">The account of the hook.</param>
    /// <exception cref="System.ArgumentException">It is not a classic address.</exception>
    public static XahauAccepted RefusalBy(string account) => For(XahauReservationKind.HookCanRefuse, account);

    /// <summary>Its hook can change its reserve, so that amounts and result can differ.</summary>
    /// <param name="account">The account of the hook.</param>
    /// <exception cref="System.ArgumentException">It is not a classic address.</exception>
    public static XahauAccepted ReserveChangeBy(string account)
        => For(XahauReservationKind.HookCanChangeReserve, account);

    private static XahauAccepted For(XahauReservationKind kind, string account)
    {
        LedgerText.CheckAccount(account, nameof(account));
        return new XahauAccepted(kind, account);
    }
}
