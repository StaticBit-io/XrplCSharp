using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;

namespace Xahau.Models.Transactions;

/// <summary>
/// Gives one account several amounts and URI tokens at once, and can mint a URI token for it. The account and the trust lines
/// that the receiver lacks are created, and <b>the sender pays their reserves</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>What it costs</b> beside the fee and the <see cref="Amounts"/>. Each reserve is XAH that goes into the balance of the
/// receiver and stays his: it is not lent and does not come back.
/// </para>
/// <list type="bullet">
/// <item><description>The reserve of an account, when <see cref="Destination"/> has none yet.</description></item>
/// <item><description>
/// The reserve of one object for each token in <see cref="Amounts"/> for which the receiver has no trust line. Also when the
/// receiver issues that token: there is no line of an account to itself, so he gets the XAH and no line is made.
/// </description></item>
/// <item><description>
/// The reserve of one object for each token in <see cref="URITokenIds"/> and for <see cref="MintURIToken"/>, whatever the
/// receiver has already. The sender's own reserve for a token that he hands over becomes free.
/// </description></item>
/// <item><description>The transfer fee of a token that neither side issues, on top of the amount, so that the amount arrives whole.</description></item>
/// </list>
/// <para>
/// <b>All or nothing.</b> If one part fails, the result is a <c>tec</c> code, nothing arrives and the fee is taken. There are no
/// partial payments, paths or exchange: the sender has to hold what he sends.
/// </para>
/// <para>
/// <b>Tokens of a third account</b> move only if its issuer lets them: NoRipple on his side of the line of the sender or of
/// the receiver gives <c>tecPATH_DRY</c>. <see cref="AccountSetAsfFlag.asfDefaultRipple"/>, set before the lines are made,
/// keeps it off them. A freeze and a missing authorization stop the tokens too.
/// </para>
/// <para>
/// <b>What the receiver can do.</b> The node refuses the whole transaction when the receiver has set
/// <see cref="AccountSetAsfFlag.asfDisallowIncomingRemit"/>, has <see cref="AccountSetAsfFlag.asfDepositAuth"/> without a
/// <see cref="DepositPreauth"/> for the sender, asks for a <see cref="DestinationTag"/> that is missing, or has a hook that
/// refuses it. <b>His trust lines do not protect him.</b> The limit of a line does not hold back a <c>Remit</c>: more than the
/// limit arrives on a line that he has, and without a line a new one with the limit 0 is made, also when he has set
/// <see cref="AccountSetAsfFlag.asfDisallowIncomingTrustline"/>.
/// </para>
/// <para>A <c>Remit</c> with none of the three things to hand over creates the account, or else only calls hooks.</para>
/// </remarks>
public sealed record Remit : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.Remit;

    /// <summary>The account that receives. It need not exist. An X-address can carry the <see cref="DestinationTag"/>.</summary>
    public required string Destination { get; init; }

    /// <summary>
    /// The amounts to send, up to 32, one for each asset, each above zero. XAH in it is all that a new account can spend at
    /// once: the reserves cover what was created, and become the receiver's to spend when he gives that object up.
    /// </summary>
    [WrappedList("AmountEntry")]
    public IReadOnlyList<AmountEntry>? Amounts { get; init; }

    /// <summary>
    /// The ids of the URI tokens of the sender to hand over, 1 to 32. <b>An open offer to sell a token is removed.</b>
    /// The issuer of a token that he can burn has a say through his hooks, which can refuse the transaction.
    /// </summary>
    [JsonPropertyName("URITokenIDs")]
    public IReadOnlyList<string>? URITokenIds { get; init; }

    /// <summary>
    /// A URI token to mint for the destination, with the sender as its issuer. The node refuses it with <c>tecDUPLICATE</c>
    /// while a token of the sender with this URI exists. Its id is
    /// <see cref="Utils.LedgerIds.UriToken"/> of the classic address of the sender and the bytes of the URI.
    /// <b>Minting cannot be undone for the sender's account</b>: it can never be deleted, also after the token is burned.
    /// </summary>
    public MintURIToken? MintURIToken { get; init; }

    /// <summary>256 bits in hex of the sender's choice; the node does not act on it.</summary>
    [JsonPropertyName("InvoiceID")]
    public string? InvoiceId { get; init; }

    /// <summary>A number that tells the receiver whom it is for. Some accounts refuse a transaction without one.</summary>
    public uint? DestinationTag { get; init; }

    /// <summary>Data for the hooks, up to 128 KiB in hex; each byte adds a drop to the fee.</summary>
    public string? Blob { get; init; }

    /// <summary>
    /// Another account whose hooks are told: it has to exist, and is neither the sender nor the destination. Its hooks run
    /// after the transaction and cannot refuse it, and only with <see cref="AccountSetAsfFlag.asfTshCollect"/> on the account
    /// and <c>hsfCOLLECT</c> on the hook.
    /// </summary>
    public string? Inform { get; init; }
}
