using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Json;
using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>
/// A transaction to sign and send, with the fields that every type can have. There is one class for each type, with the name
/// of the type; the classes that end in <c>Response</c> are for reading.
/// </summary>
/// <remarks>
/// <para>
/// <b>Making one.</b> The members a type cannot do without are <c>required</c>. A member that is not set is not sent.
/// <see cref="Client.XahauAutofill"/> fills in <see cref="NetworkId"/>, <see cref="Sequence"/>,
/// <see cref="LastLedgerSequence"/> and <see cref="Fee"/>, and <see cref="Wallet.XahauWallet"/> signs. An object does not
/// change: <c>payment with { SourceTag = 7 }</c> makes another one. It keeps a list that it is given and does not copy it, so
/// do not change that list afterwards.
/// </para>
/// <para>
/// <b>What is checked.</b> Nothing here. The wallet has the rules of the node and refuses a transaction that breaks one, and
/// autofill does so before it asks the node for anything.
/// <see cref="Wallet.XahauWallet.Check(IXahauTransaction, Client.XahauNetwork)"/> applies the same rules without a key.
/// </para>
/// <para>
/// <b>Accounts</b> are classic addresses or X-addresses. The object keeps what it was given; the wallet writes the classic
/// address into what it signs, and the tag of an X-address into <see cref="SourceTag"/> or <c>DestinationTag</c>. It refuses an
/// X-address of another kind of network, a tag that contradicts the one beside it, and a tag where there is no field for it.
/// </para>
/// <para>
/// <b>What is not here.</b> <c>SigningPubKey</c>, <c>TxnSignature</c> and <c>Signers</c> come from the wallet. Fields that wait
/// for an amendment on the main network, and fields that the node ignores, are not offered. Where a network has the amendment,
/// give the wallet the transaction as a <see cref="JsonObject"/>, for example <see cref="ToJson"/> with the field added.
/// </para>
/// <para>
/// Two objects with equal lists are not equal unless it is the same list. To compare what is sent, compare
/// <see cref="ToJson"/>. For the JSON use that method too, and not a serializer with options of your own, which can write
/// members that are not set.
/// </para>
/// </remarks>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
public abstract record XahauTransaction : IXahauTransaction
{
    // The wallet has to have rules for every type.
    private protected XahauTransaction(XahauTransactionType type) => TransactionType = type;

    /// <inheritdoc />
    [JsonConverter(typeof(JsonStringEnumConverter<XahauTransactionType>))]
    public XahauTransactionType TransactionType { get; }

    /// <summary>The sender, who pays the fee.</summary>
    public required string Account { get; init; }

    /// <summary>The fee, in drops of XAH. Filled in by autofill.</summary>
    public XahauAmount? Fee { get; init; }

    /// <summary>
    /// The number of the transaction, the next one of the sender. Filled in by autofill. With a <see cref="TicketSequence"/> it
    /// is 0.
    /// </summary>
    public uint? Sequence { get; init; }

    /// <summary>
    /// A ticket to use in place of a sequence number. A <see cref="TicketCreate"/> has to have made it before, and it can be
    /// used once. Transactions with tickets can be sent in any order.
    /// </summary>
    public uint? TicketSequence { get; init; }

    /// <summary>
    /// The last ledger that can take the transaction. Filled in by autofill. Without one, a transaction that was sent can be
    /// carried out at any later time.
    /// </summary>
    public uint? LastLedgerSequence { get; init; }

    /// <summary>The network the transaction is for. Filled in by autofill.</summary>
    [JsonPropertyName("NetworkID")]
    public uint? NetworkId { get; init; }

    /// <summary>
    /// The flags as a number. A type with flags of its own has them by name in <c>TypeFlags</c>, which is the same value: of
    /// the two, the one that is set last counts. <c>tfFullyCanonicalSig</c> is not needed and never added.
    /// </summary>
    public uint? Flags { get; init; }

    /// <summary>
    /// The hash of the transaction that has to be the sender's previous one; otherwise the node refuses this one. The account
    /// needs the setting <see cref="AccountSetAsfFlag.asfAccountTxnID"/>. Not together with a <see cref="TicketSequence"/>.
    /// </summary>
    [JsonPropertyName("AccountTxnID")]
    public string? AccountTxnId { get; init; }

    /// <summary>A number of the sender's choice, usually for a user or a service behind the account.</summary>
    public uint? SourceTag { get; init; }

    /// <summary>
    /// Notes, which everybody can read. All of them together have at most 1024 bytes, and each byte adds to the fee.
    /// </summary>
    [WrappedList("Memo")]
    public IReadOnlyList<Memo>? Memos { get; init; }

    /// <summary>What the hooks that run on the transaction are told: at most 16 parameters, each with a name and a value.</summary>
    [WrappedList("HookParameter")]
    public IReadOnlyList<HookParameter>? HookParameters { get; init; }

    /// <inheritdoc />
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Memo))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(HookParameter))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(SignerEntry))]
    public JsonObject ToJson()
        => JsonSerializer.SerializeToNode(this, GetType(), XahauJsonOptions.Outgoing)!.AsObject();

    /// <summary>The copy is made by the class of the object, so it has all of its members.</summary>
    IXahauTransaction IXahauTransaction.WithFilled(XahauFilledFields fields) => this with
    {
        NetworkId = fields.NetworkID,
        Sequence = fields.Sequence,
        LastLedgerSequence = fields.LastLedgerSequence,
        Fee = fields.Fee,
    };

    /// <summary>The JSON of <see cref="ToJson"/>.</summary>
    public sealed override string ToString() => ToJson().ToJsonString();
}
