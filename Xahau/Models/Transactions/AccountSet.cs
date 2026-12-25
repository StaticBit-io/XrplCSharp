using System;
using System.Text.Json.Serialization;

using Xahau.Utils;

namespace Xahau.Models.Transactions;

/// <summary>Changes the settings of the sender's account. What is not set stays as it is.</summary>
/// <remarks>
/// <para>
/// One transaction turns at most one setting on, with <see cref="SetFlag"/>, and one other off, with <see cref="ClearFlag"/>. Send
/// several transactions for more. Three of the settings also have flags of the transaction, <see cref="TypeFlags"/>.
/// </para>
/// <para>
/// <b>An issuer can freeze his tokens for good.</b> Once <see cref="AccountSetAsfFlag.asfNoFreeze"/> is set, a
/// <see cref="AccountSetAsfFlag.asfGlobalFreeze"/> can never be lifted, whichever of the two came first. The node answers the
/// attempt with <c>tesSUCCESS</c>, takes the fee, and everything stays frozen. Lift a global freeze before you give up freezing.
/// </para>
/// <para>
/// <b>Some settings cannot be undone:</b> <see cref="AccountSetAsfFlag.asfNoFreeze"/> and
/// <see cref="AccountSetAsfFlag.asfAllowTrustLineClawback"/>. The wallet refuses to clear them, because the node would take the fee
/// and do nothing. <see cref="AccountSetAsfFlag.asfDisableMaster"/> leaves the regular
/// key and the signer list as the only ways to sign: before that, send a transaction that they signed, to be sure that they work.
/// </para>
/// </remarks>
public sealed record AccountSet : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.AccountSet;

    /// <summary>The setting to turn on.</summary>
    public AccountSetAsfFlag? SetFlag { get; init; }

    /// <summary>The setting to turn off.</summary>
    public AccountSetAsfFlag? ClearFlag { get; init; }

    /// <summary>
    /// The fee on transfers of the account's tokens between others, as billionths of the amount: 1,005,000,000 is 0.5%, at most
    /// 2,000,000,000, which is 100%. 0 or 1,000,000,000 removes it.
    /// </summary>
    public uint? TransferRate { get; init; }

    /// <summary>
    /// How many significant digits the prices of offers for the account's tokens have, 3 to 15. 0 or 16 removes the limit.
    /// </summary>
    public byte? TickSize { get; init; }

    /// <summary>
    /// The domain of the account, in lower case, as hex of its bytes; <see cref="DomainText"/> takes it as text. At most
    /// 256 bytes; an empty text removes it.
    /// </summary>
    public string? Domain { get; init; }

    /// <summary><see cref="Domain"/> as text, which is the same value: of the two, the one that is set last counts.</summary>
    /// <exception cref="ArgumentException">The text has half of a surrogate pair.</exception>
    [JsonIgnore]
    public string? DomainText
    {
        get => HexText.Decode(Domain);
        init => Domain = value is null ? null : HexText.Encode(value);
    }

    /// <summary>A 128-bit hash in hex of an email address, for avatars. Zeros remove it.</summary>
    public string? EmailHash { get; init; }

    /// <summary>A public key in hex, 33 bytes, for sending the account encrypted messages. An empty text removes it.</summary>
    public string? MessageKey { get; init; }

    /// <summary>256 bits in hex that the account may use as it likes. Zeros remove them.</summary>
    public string? WalletLocator { get; init; }

    /// <summary>
    /// How large each entry of the account's hook state can be, in units of 256 bytes, 1 to 16. Every entry then counts that many
    /// times towards the reserve.
    /// </summary>
    /// <remarks>
    /// <b>Raising it raises the reserve at once</b> for every entry that there is, in all namespaces, and fails when the balance
    /// does not cover that (<c>tecINSUFFICIENT_RESERVE</c>); entries made later count the same. It can be lowered, to 1 too, only
    /// while the account has no state entry (<c>tecHAS_HOOK_STATE</c>). Entries are removed by hooks, or by
    /// <c>SetHook</c> with <c>hsfNSDELETE</c>.
    /// </remarks>
    public ushort? HookStateScale { get; init; }

    /// <summary>
    /// An HTML document in hex, the start page of the application of the account. An empty text removes it. Each byte adds one drop
    /// to the fee. The library does not check the document yet; the node refuses a broken one with <c>temMALFORMED</c>.
    /// </summary>
    public string? AppLoader { get; init; }

    /// <summary><see cref="XahauTransaction.Flags"/> by name: an older way to change three of the settings.</summary>
    [JsonIgnore]
    public AccountSetFlags? TypeFlags
    {
        get => (AccountSetFlags?)Flags;
        init => Flags = (uint?)value;
    }
}
