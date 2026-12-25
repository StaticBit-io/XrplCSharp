using System;
using System.Collections.Generic;

using Xahau.Models.Transactions;

namespace Xahau.Json;

/// <summary>
/// The classes that transactions are read into. A class is added with one line here, and nowhere else.
/// </summary>
/// <remarks>
/// <para>
/// A class has the name of the type and <c>Response</c>. A property has the name of the field, except that an <c>ID</c> in it
/// is written <c>Id</c>; the name of the network then goes into <c>[JsonPropertyName]</c>.
/// </para>
/// <para>
/// <c>TestUTransactionModels</c> fails for a class that is missing here, and for a type of the definitions that is
/// neither here nor in its list of types that are read as unknown. It also reads every vector of the types that are here
/// in strict mode, writes it back and encodes it to its bytes.
/// </para>
/// </remarks>
internal static class TransactionModels
{
    internal static IReadOnlyDictionary<XahauTransactionType, Type> All { get; } =
        new Dictionary<XahauTransactionType, Type>
        {
            // In the order of XahauTransactionType.
            { XahauTransactionType.Payment, typeof(PaymentResponse) },
            { XahauTransactionType.EscrowCreate, typeof(EscrowCreateResponse) },
            { XahauTransactionType.EscrowFinish, typeof(EscrowFinishResponse) },
            { XahauTransactionType.AccountSet, typeof(AccountSetResponse) },
            { XahauTransactionType.EscrowCancel, typeof(EscrowCancelResponse) },
            { XahauTransactionType.SetRegularKey, typeof(SetRegularKeyResponse) },
            { XahauTransactionType.OfferCreate, typeof(OfferCreateResponse) },
            { XahauTransactionType.OfferCancel, typeof(OfferCancelResponse) },
            { XahauTransactionType.TicketCreate, typeof(TicketCreateResponse) },
            { XahauTransactionType.SignerListSet, typeof(SignerListSetResponse) },
            { XahauTransactionType.PaymentChannelCreate, typeof(PaymentChannelCreateResponse) },
            { XahauTransactionType.PaymentChannelFund, typeof(PaymentChannelFundResponse) },
            { XahauTransactionType.PaymentChannelClaim, typeof(PaymentChannelClaimResponse) },
            { XahauTransactionType.CheckCreate, typeof(CheckCreateResponse) },
            { XahauTransactionType.CheckCash, typeof(CheckCashResponse) },
            { XahauTransactionType.CheckCancel, typeof(CheckCancelResponse) },
            { XahauTransactionType.DepositPreauth, typeof(DepositPreauthResponse) },
            { XahauTransactionType.TrustSet, typeof(TrustSetResponse) },
            { XahauTransactionType.AccountDelete, typeof(AccountDeleteResponse) },
            { XahauTransactionType.SetHook, typeof(SetHookResponse) },
            { XahauTransactionType.Clawback, typeof(ClawbackResponse) },
            { XahauTransactionType.URITokenMint, typeof(URITokenMintResponse) },
            { XahauTransactionType.URITokenBurn, typeof(URITokenBurnResponse) },
            { XahauTransactionType.URITokenBuy, typeof(URITokenBuyResponse) },
            { XahauTransactionType.URITokenCreateSellOffer, typeof(URITokenCreateSellOfferResponse) },
            { XahauTransactionType.URITokenCancelSellOffer, typeof(URITokenCancelSellOfferResponse) },
            { XahauTransactionType.OracleSet, typeof(OracleSetResponse) },
            { XahauTransactionType.OracleDelete, typeof(OracleDeleteResponse) },
            { XahauTransactionType.Entropy, typeof(EntropyResponse) },
            { XahauTransactionType.SetManifest, typeof(SetManifestResponse) },
            { XahauTransactionType.Cron, typeof(CronResponse) },
            { XahauTransactionType.CronSet, typeof(CronSetResponse) },
            { XahauTransactionType.SetRemarks, typeof(SetRemarksResponse) },
            { XahauTransactionType.Remit, typeof(RemitResponse) },
            { XahauTransactionType.GenesisMint, typeof(GenesisMintResponse) },
            { XahauTransactionType.Import, typeof(ImportResponse) },
            { XahauTransactionType.ClaimReward, typeof(ClaimRewardResponse) },
            { XahauTransactionType.Invoke, typeof(InvokeResponse) },
            { XahauTransactionType.EnableAmendment, typeof(EnableAmendmentResponse) },
            { XahauTransactionType.SetFee, typeof(SetFeeResponse) },
            { XahauTransactionType.UNLModify, typeof(UNLModifyResponse) },
            { XahauTransactionType.EmitFailure, typeof(EmitFailureResponse) },
            { XahauTransactionType.UNLReport, typeof(UNLReportResponse) },
        };
}
