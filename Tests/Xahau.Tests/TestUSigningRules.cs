using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Protocol;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.BinaryCodec.Enums;
using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary>What the node refuses before it looks at a ledger, the wallet does not sign.</summary>
    [TestClass]
    public class TestUSigningRules
    {
        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519");
        private static readonly LedgerKey Other = LedgerKey.FromEntropy(WalletTransactions.Entropy, "secp256k1");
        private static readonly XahauWallet Wallet = new(Key, XahauNetwork.Mainnet);
        private static readonly XahauNetwork[] OtherNetworks = { XahauNetwork.Testnet, XahauNetwork.Custom(5000, isTest: false) };

        /// <summary>
        /// A change of the valid transaction of a type, and the field that is refused for it. Single quotes stand for double
        /// ones; <see cref="Expand"/> has the words that begin with <c>@</c>.
        /// </summary>
        private static readonly (string Type, string Change, string Path)[] Refusals =
        {
            ("Invoke", "'Account':'@zero'", "Account"),
            ("Invoke", "'Fee':'-1'", "Fee"),
            ("Invoke", "'Fee':@usd", "Fee"),
            ("Invoke", "'TicketSequence':5", "Sequence"),
            ("Invoke", "'Sequence':0", "Sequence"),
            ("Invoke", "'TicketSequence':0,'Sequence':0", "TicketSequence"),
            ("Import", "'Sequence':0,'Fee':'0'", "Sequence"),
            ("Import", "'Issuer':null,'Sequence':0", "Fee"),
            ("Invoke", "'TicketSequence':5,'Sequence':0,'AccountTxnID':'@hash'", "AccountTxnID"),
            ("Invoke", "'HookParameters':@17[{'HookParameter':{'HookParameterName':'4E','HookParameterValue':'56'}}]", "HookParameters"),
            ("Invoke", "'HookParameters':[{'HookParameter':{'HookParameterName':'@hex33','HookParameterValue':'56'}}]", "HookParameters[0].HookParameter.HookParameterName"),
            ("Invoke", "'HookParameters':[{'HookParameter':{'HookParameterName':'4E','HookParameterValue':'@hex257'}}]", "HookParameters[0].HookParameter.HookParameterValue"),
            ("Invoke", "'HookParameters':[{'HookParameter':{'HookParameterName':'4E'}}]", "HookParameters[0].HookParameter.HookParameterValue"),
            ("Invoke", "'Memos':[{'Memo':{'MemoType':'6120'}}]", "Memos[0].Memo.MemoType"),
            ("Invoke", "'Memos':[{'Memo':{'MemoFormat':'FF'}}]", "Memos[0].Memo.MemoFormat"),
            ("Invoke", "'Memos':[{'Memo':{'MemoData':'@hex1020'}}]", "Memos"),
            ("Invoke", "'Blob':'@hex131073'", "Blob"),

            ("Payment", "'Destination':'@zero'", "Destination"),
            ("Payment", "'Amount':@usd0", "Amount"),
            ("Payment", "'SendMax':'0'", "SendMax"),
            ("Payment", "'SendMax':'-5'", "SendMax"),
            ("Payment", "'Flags':0", "DeliverMin"),
            ("Payment", "'DeliverMin':@eur", "DeliverMin"),
            ("Payment", "'DeliverMin':@usdMore", "DeliverMin"),
            ("Payment", "'DeliverMin':@usd0", "DeliverMin"),
            ("Payment", "'Amount':'5','DeliverMin':null", "SendMax"),
            ("Payment", "'Amount':'5','DeliverMin':null,'SendMax':null", "Paths"),
            ("Payment", "'Amount':'5','DeliverMin':null,'SendMax':null,'Paths':null", "Flags"),
            ("Payment", "'Amount':'5','DeliverMin':null,'SendMax':null,'Paths':null,'Flags':65536", "Flags"),
            ("Payment", "'Amount':'5','DeliverMin':null,'SendMax':null,'Paths':null,'Flags':262144", "Flags"),
            ("Payment", "'Destination':'@self','SendMax':null,'Paths':null", "Destination"),

            ("EscrowCreate", "'Amount':'0'", "Amount"),
            ("EscrowCreate", "'CancelAfter':null,'FinishAfter':null", "CancelAfter"),
            ("EscrowCreate", "'CancelAfter':800", "CancelAfter"),
            ("EscrowCreate", "'FinishAfter':null", "FinishAfter"),
            ("EscrowFinish", "'Condition':null", "Condition"),
            ("EscrowCancel", "'OfferSequence':5", "EscrowID"),
            ("EscrowCancel", "'EscrowID':null", "EscrowID"),

            ("AccountSet", "'ClearFlag':8", "ClearFlag"),
            ("AccountSet", "'SetFlag':1,'Flags':131072", "Flags"),
            ("AccountSet", "'Flags':786432", "Flags"),
            ("AccountSet", "'Flags':1048576", "Flags"),
            ("AccountSet", "'TransferRate':999999999", "TransferRate"),
            ("AccountSet", "'TransferRate':2000000001", "TransferRate"),
            ("AccountSet", "'TickSize':2", "TickSize"),
            ("AccountSet", "'TickSize':17", "TickSize"),
            ("AccountSet", "'MessageKey':'04'", "MessageKey"),
            ("AccountSet", "'Domain':'@hex257'", "Domain"),
            ("AccountSet", "'HookStateScale':0", "HookStateScale"),
            ("AccountSet", "'HookStateScale':17", "HookStateScale"),
            ("SetRegularKey", "'RegularKey':'@self'", "RegularKey"),

            ("OfferCreate", "'Flags':393216", "Flags"),
            ("OfferCreate", "'Expiration':0", "Expiration"),
            ("OfferCreate", "'OfferSequence':0", "OfferSequence"),
            ("OfferCreate", "'OfferID':'@hash'", "OfferID"),
            ("OfferCreate", "'TakerPays':'0'", "TakerPays"),
            ("OfferCreate", "'TakerGets':'5'", "TakerGets"),
            ("OfferCreate", "'TakerPays':@usd", "TakerGets"),
            ("OfferCancel", "'OfferSequence':null", "OfferSequence"),
            ("OfferCancel", "'OfferID':'@hash'", "OfferSequence"),
            ("OfferCancel", "'OfferSequence':0", "OfferSequence"),
            ("TicketCreate", "'TicketCount':0", "TicketCount"),
            ("TicketCreate", "'TicketCount':251", "TicketCount"),

            ("SignerListSet", "'SignerQuorum':0", "SignerEntries"),
            ("SignerListSet", "'SignerEntries':null", "SignerEntries"),
            ("SignerListSet", "'SignerEntries':[]", "SignerEntries"),
            ("SignerListSet", "'SignerQuorum':4", "SignerQuorum"),
            // Nobody can sign for these, so their weight would never be there.
            ("SignerListSet", "'SignerEntries':[{'SignerEntry':{'Account':'rrrrrrrrrrrrrrrrrrrrrhoLvTp','SignerWeight':3}}]", "SignerEntries[0].SignerEntry.Account"),
            ("SignerListSet", "'SignerEntries':[{'SignerEntry':{'Account':'rrrrrrrrrrrrrrrrrrrrBZbvji','SignerWeight':3}}]", "SignerEntries[0].SignerEntry.Account"),
            ("SignerListSet", "'SignerEntries':@2[{'SignerEntry':{'Account':'@one','SignerWeight':3}}]", "SignerEntries[1].SignerEntry.Account"),
            ("SignerListSet", "'SignerEntries':[{'SignerEntry':{'Account':'@self','SignerWeight':3}}]", "SignerEntries[0].SignerEntry.Account"),
            ("SignerListSet", "'SignerEntries':[{'SignerEntry':{'Account':'@one','SignerWeight':0}}]", "SignerEntries[0].SignerEntry.SignerWeight"),
            ("SignerListSet", "'SignerEntries':@33[{'SignerEntry':{'Account':'@one','SignerWeight':3}}]", "SignerEntries"),

            ("PaymentChannelCreate", "'Destination':'@self'", "Destination"),
            ("PaymentChannelCreate", "'PublicKey':'@hex33'", "PublicKey"),
            ("PaymentChannelCreate", "'Amount':'0'", "Amount"),
            ("PaymentChannelFund", "'Amount':'0'", "Amount"),
            ("PaymentChannelCreate", "'Amount':{'currency':'USD','issuer':'@self','value':'1'}", "Amount"),
            ("PaymentChannelCreate", "'SettleDelay':2147483648", "SettleDelay"),
            ("PaymentChannelClaim", "'Balance':'101'", "Balance"),
            ("PaymentChannelClaim", "'Balance':'0'", "Balance"),
            ("PaymentChannelClaim", "'Flags':196608", "Flags"),
            ("PaymentChannelClaim", "'PublicKey':null", "Signature"),
            ("PaymentChannelClaim", "'Balance':null", "Signature"),
            ("CheckCreate", "'Destination':'@self'", "Destination"),
            ("CheckCreate", "'SendMax':'0'", "SendMax"),
            ("CheckCreate", "'Expiration':0", "Expiration"),
            ("CheckCash", "'Amount':'5'", "Amount"),
            ("CheckCash", "'DeliverMin':null", "Amount"),
            ("CheckCash", "'DeliverMin':'0'", "DeliverMin"),
            ("DepositPreauth", "'Unauthorize':'@one'", "Authorize"),
            ("DepositPreauth", "'Authorize':null,'Unauthorize':'@zero'", "Unauthorize"),
            ("DepositPreauth", "'Authorize':null", "Authorize"),
            ("DepositPreauth", "'Authorize':'@self'", "Authorize"),
            ("DepositPreauth", "'Authorize':'@zero'", "Authorize"),
            ("DepositPreauth", "'Authorize':null,'AuthorizeCredentials':[]", "AuthorizeCredentials"),
            ("TrustSet", "'LimitAmount':null", "LimitAmount"),
            ("TrustSet", "'LimitAmount':'5'", "LimitAmount"),
            ("TrustSet", "'LimitAmount':@usdNegative", "LimitAmount"),

            ("SetHook", "'Hooks':[]", "Hooks"),
            ("SetHook", "'Hooks':[{'Hook':{}}]", "Hooks"),
            ("SetHook", "'Hooks':@11[{'Hook':{'Flags':0}}]", "Hooks"),
            ("SetHook", "'Hooks':[{'Hook':{'CreateCode':'@hex65536'}}]", "Hooks[0].Hook.CreateCode"),
            ("SetHook", "'Hooks':[{'Hook':{'CreateCode':'00','HookHash':'@hash'}}]", "Hooks[0].Hook.HookHash"),
            ("SetHook", "'Hooks':[{'Hook':{'HookHash':'@hash','HookOnIncoming':'@mask'}}]", "Hooks[0].Hook.HookOnOutgoing"),
            ("SetHook", "'Hooks':[{'Hook':{'HookHash':'@hash','HookApiVersion':0}}]", "Hooks[0].Hook.HookApiVersion"),
            ("SetHook", "'Hooks':[{'Hook':{'HookHash':'@hash','HookOnIncoming':'@mask','HookOnOutgoing':'@mask'}}]", "Hooks[0].Hook.HookOnOutgoing"),
            ("SetHook", "'Hooks':[{'Hook':{'HookHash':'@hash','HookOn':'@mask','HookOnIncoming':'@mask','HookOnOutgoing':'@hash'}}]", "Hooks[0].Hook.HookOn"),
            ("SetHook", "'Hooks':[{'Hook':{'HookHash':'@hash','HookName':'6E616D65'}}]", "Hooks[0].Hook.HookName"),
            ("SetHook", "'Hooks':[{'Hook':{'CreateCode':'','Flags':2}}]", "Hooks[0].Hook.Flags"),
            ("SetHook", "'Hooks':[{'Hook':{'CreateCode':'','Flags':9}}]", "Hooks[0].Hook.Flags"),
            ("SetHook", "'Hooks':[{'Hook':{'CreateCode':'','Flags':1,'HookOn':'@mask'}}]", "Hooks[0].Hook.HookOn"),
            ("SetHook", "'Hooks':[{'Hook':{'CreateCode':'00','HookApiVersion':0,'HookOn':'@mask'}}]", "Hooks[0].Hook.HookNamespace"),
            ("SetHook", "'Hooks':[{'Hook':{'CreateCode':'00','HookNamespace':'@hash','HookOn':'@mask'}}]", "Hooks[0].Hook.HookApiVersion"),
            ("SetHook", "'Hooks':[{'Hook':{'CreateCode':'00','HookNamespace':'@hash','HookApiVersion':1,'HookOn':'@mask'}}]", "Hooks[0].Hook.HookApiVersion"),
            ("SetHook", "'Hooks':[{'Hook':{'CreateCode':'00','HookNamespace':'@hash','HookApiVersion':0}}]", "Hooks[0].Hook.HookOn"),
            ("SetHook", "'Hooks':[{'Hook':{'HookNamespace':'@hash','Flags':3}}]", "Hooks[0].Hook.Flags"),
            ("SetHook", "'Hooks':[{'Hook':{'HookNamespace':'@hash','Flags':2,'HookOn':'@mask'}}]", "Hooks[0].Hook.HookOn"),
            ("SetHook", "'Hooks':[{'Hook':{'Flags':1}}]", "Hooks[0].Hook.Flags"),
            ("SetHook", "'Hooks':[{'Hook':{'Flags':2}}]", "Hooks[0].Hook.Flags"),
            ("SetHook", "'Hooks':[{'Hook':{'HookParameters':@2[{'HookParameter':{'HookParameterName':'4E'}}]}}]", "Hooks[0].Hook.HookParameters[1].HookParameter.HookParameterName"),
            ("SetHook", "'Hooks':[{'Hook':{'HookGrants':@2[{'HookGrant':{'HookHash':'@hash'}}]}}]", "Hooks[0].Hook.HookGrants[1].HookGrant.HookHash"),
            ("SetHook", "'Hooks':[{'Hook':{'HookGrants':@9[{'HookGrant':{'HookHash':'@hash'}}]}}]", "Hooks[0].Hook.HookGrants"),
            ("SetHook", "'Hooks':[{'Hook':{'HookGrants':[{'HookGrant':{'HookHash':'@hash','Authorize':'@self'}}]}}]", "Hooks[0].Hook.HookGrants[0].HookGrant.Authorize"),

            ("Clawback", "'Amount':'5'", "Amount"),
            ("Clawback", "'Amount':{'currency':'USD','issuer':'@self','value':'1'}", "Amount.issuer"),
            ("Clawback", "'Holder':'@one'", "Holder"),
            ("URITokenMint", "'Destination':null", "Amount"),
            ("URITokenMint", "'Amount':null", "Destination"),
            ("URITokenMint", "'Amount':'-1'", "Amount"),
            ("URITokenMint", "'URI':''", "URI"),
            ("URITokenMint", "'URI':'FF'", "URI"),
            ("URITokenMint", "'URI':'@hex257'", "URI"),
            ("URITokenMint", "'Destination':'@self'", "Destination"),
            ("URITokenMint", "'Flags':2", "Flags"),
            ("URITokenBuy", "'Amount':'-1'", "Amount"),
            ("URITokenBuy", "'Flags':1", "Flags"),
            ("URITokenCreateSellOffer", "'Amount':'0','Destination':null", "Amount"),

            ("OracleSet", "'PriceDataSeries':[]", "PriceDataSeries"),
            ("OracleSet", "'PriceDataSeries':@11[{'PriceData':{'BaseAsset':'XAH','QuoteAsset':'USD'}}]", "PriceDataSeries"),
            ("OracleSet", "'PriceDataSeries':[{'PriceData':{'BaseAsset':'XAH','QuoteAsset':'USD','Scale':0}}]", "PriceDataSeries[0].PriceData.Scale"),
            ("OracleSet", "'PriceDataSeries':[{'PriceData':{'BaseAsset':'xah','QuoteAsset':'USD'}}]", "PriceDataSeries[0].PriceData.BaseAsset"),
            ("OracleSet", "'PriceDataSeries':[{'PriceData':{'BaseAsset':'','QuoteAsset':'USD'}}]", "PriceDataSeries[0].PriceData.BaseAsset"),
            ("OracleSet", "'PriceDataSeries':[{'PriceData':{'BaseAsset':'XAH','QuoteAsset':'USD','AssetPrice':'0x2E4'}}]", "PriceDataSeries[0].PriceData.AssetPrice"),
            ("OracleSet", "'Provider':''", "Provider"),
            ("OracleSet", "'AssetClass':'@hex17'", "AssetClass"),

            ("CronSet", "'Flags':1", "DelaySeconds"),
            ("CronSet", "'StartTime':null", "StartTime"),
            ("CronSet", "'RepeatCount':null", "DelaySeconds"),
            ("CronSet", "'DelaySeconds':31536001", "DelaySeconds"),
            ("CronSet", "'RepeatCount':0", "RepeatCount"),
            ("CronSet", "'RepeatCount':257", "RepeatCount"),
            ("SetRemarks", "'Remarks':[]", "Remarks"),
            ("SetRemarks", "'Remarks':@33[{'Remark':{'RemarkName':'6E'}}]", "Remarks"),
            ("SetRemarks", "'Remarks':@2[{'Remark':{'RemarkName':'6E'}}]", "Remarks[1].Remark.RemarkName"),
            ("SetRemarks", "'Remarks':[{'Remark':{'RemarkName':''}}]", "Remarks[0].Remark.RemarkName"),
            ("SetRemarks", "'Remarks':[{'Remark':{'RemarkName':'6E','Flags':1}}]", "Remarks[0].Remark.Flags"),
            ("SetRemarks", "'Remarks':[{'Remark':{'RemarkName':'6E','RemarkValue':''}}]", "Remarks[0].Remark.RemarkValue"),
            ("SetRemarks", "'Remarks':[{'Remark':{'RemarkName':'6E','RemarkValue':'76','Flags':2}}]", "Remarks[0].Remark.Flags"),

            ("Remit", "'Destination':'@self'", "Destination"),
            ("Remit", "'Destination':'@zero'", "Destination"),
            ("Remit", "'Destination':'rrrrrrrrrrrrrrrrrrrrBZbvji'", "Destination"),
            ("Remit", "'Inform':'@one'", "Inform"),
            ("Remit", "'Inform':'@self'", "Inform"),
            ("Remit", "'Amounts':@33[{'AmountEntry':{'Amount':'5'}}]", "Amounts"),
            ("Remit", "'Amounts':@2[{'AmountEntry':{'Amount':'5'}}]", "Amounts[1].AmountEntry.Amount"),
            ("Remit", "'Amounts':@2[{'AmountEntry':{'Amount':@usd}}]", "Amounts[1].AmountEntry.Amount"),
            ("Remit", "'Amounts':[{'AmountEntry':{'Amount':'0'}}]", "Amounts[0].AmountEntry.Amount"),
            ("Remit", "'URITokenIDs':[]", "URITokenIDs"),
            ("Remit", "'URITokenIDs':['@hash','@hash']", "URITokenIDs"),
            ("Remit", "'MintURIToken':{'Digest':'@hash'}", "MintURIToken.URI"),
            ("Remit", "'MintURIToken':{'URI':'FF'}", "MintURIToken.URI"),
            ("Remit", "'MintURIToken':{'URI':'61','Flags':2}", "MintURIToken.Flags"),
            ("Remit", "'MintURIToken':{'URI':'61','Flags':2147483649}", "MintURIToken.Flags"),
            ("Import", "'Issuer':'@self'", "Issuer"),
            ("Import", "'Blob':'@hex524289'", "Blob"),

            ("ClaimReward", "'Issuer':null", "Issuer"),
            ("ClaimReward", "'Flags':1", "Issuer"),
            ("ClaimReward", "'Issuer':'@one'", "Issuer"),
            ("ClaimReward", "'ClaimCurrency':{'currency':'USD','issuer':'@one'}", "Issuer"),
            ("ClaimReward", "'ClaimCurrency':{'currency':'XAH'}", "ClaimCurrency"),
            ("ClaimReward", "'ClaimCurrency':{'currency':'USD','issuer':'@self'}", "ClaimCurrency"),

            ("Payment", "'Paths':[[]]", "Paths[0]"),
            ("Payment", "'Paths':[@9[{'currency':'USD'}]]", "Paths[0]"),
            ("Payment", "'Paths':[[{'currency':'USD'}],[{'currency':'USD'}],[{'currency':'USD'}],[{'currency':'USD'}],[{'currency':'USD'}],[{'currency':'USD'}],[{'currency':'USD'}]]", "Paths"),
            ("EscrowCreate", "'Amount':'-5'", "Amount"),
            ("EscrowFinish", "'Fulfillment':null", "Condition"),
            ("EscrowFinish", "'OfferSequence':null", "EscrowID"),
            ("EscrowFinish", "'EscrowID':'@hash'", "EscrowID"),
            ("AccountSet", "'SetFlag':18", "SetFlag"),
            ("AccountSet", "'SetFlag':999", "SetFlag"),
            // The node ignores these four and takes the fee, or gives the line to oneself another answer than the caller expects.
            ("AccountSet", "'ClearFlag':6", "ClearFlag"),
            ("AccountSet", "'ClearFlag':17", "ClearFlag"),
            ("TrustSet", "'Flags':393216", "Flags"),
            ("TrustSet", "'LimitAmount':{'currency':'USD','issuer':'@self','value':'1'}", "LimitAmount.issuer"),
            ("AccountSet", "'ClearFlag':999", "ClearFlag"),
            ("AccountSet", "'SetFlag':2,'Flags':524288", "Flags"),
            ("AccountSet", "'ClearFlag':2,'Flags':262144", "Flags"),
            ("AccountSet", "'ClearFlag':1,'Flags':65536", "Flags"),
            ("AccountSet", "'Flags':196608", "Flags"),
            ("AccountSet", "'SetFlag':3,'ClearFlag':null,'Flags':2097152", "Flags"),
            ("AccountSet", "'Flags':3145728,'ClearFlag':null", "Flags"),
            ("OfferCreate", "'TakerGets':@usd0", "TakerGets"),
            ("PaymentChannelFund", "'Amount':'-1'", "Amount"),
            ("PaymentChannelClaim", "'Amount':'0'", "Amount"),
            ("PaymentChannelClaim", "'Balance':@usd", "Balance"),
            ("PaymentChannelClaim", "'PublicKey':'@hex33'", "PublicKey"),
            ("CheckCash", "'Amount':'0','DeliverMin':null", "Amount"),
            ("TrustSet", "'LimitAmount':{'currency':'USD','issuer':'rrrrrrrrrrrrrrrrrrrrBZbvji','value':'1'}", "LimitAmount.issuer"),
            ("Payment", "'Amount':{'currency':'USD','issuer':'rrrrrrrrrrrrrrrrrrrrBZbvji','value':'1'}", "Amount.issuer"),
            ("TrustSet", "'Flags':3145728", "Flags"),
            ("TrustSet", "'Flags':12582912", "Flags"),
            ("TrustSet", "'Flags':9437184", "Flags"),
            ("SetHook", "'Hooks':[{'Hook':{'Flags':8}}]", "Hooks[0].Hook.Flags"),
            ("SetHook", "'Hooks':[{'Hook':{'HookHash':'@hash','Flags':8}}]", "Hooks[0].Hook.Flags"),
            ("SetHook", "'Hooks':[{'Hook':{'HookGrants':[{'HookGrant':{'HookHash':'@hash','Flags':1}}]}}]", "Hooks[0].Hook.HookGrants[0].HookGrant.Flags"),
            ("SetHook", "'Hooks':[{'Hook':{'CreateCode':''}}]", "Hooks[0].Hook.Flags"),
            ("SetHook", "'Hooks':[{'Hook':{'HookOn':'@mask','HookApiVersion':0}}]", "Hooks[0].Hook.HookApiVersion"),
            ("SetHook", "'Hooks':[{'Hook':{'CreateCode':'00','HookNamespace':'@hash','HookApiVersion':0,'HookOnIncoming':'@mask','HookOnOutgoing':'@mask'}}]", "Hooks[0].Hook.HookOnOutgoing"),
            ("SetHook", "'Hooks':[{'Hook':{'CreateCode':'00','HookNamespace':'@hash','HookApiVersion':0,'HookOn':'@mask','HookOnIncoming':'@mask','HookOnOutgoing':'@hash'}}]", "Hooks[0].Hook.HookOn"),
            ("SetHook", "'Hooks':[{'Hook':{'HookParameters':@17[{'HookParameter':{'HookParameterName':'4E'}}]}}]", "Hooks[0].Hook.HookParameters"),
            ("SetHook", "'Hooks':[{'Hook':{'HookParameters':[{'HookParameter':{'HookParameterName':'@hex33'}}]}}]", "Hooks[0].Hook.HookParameters[0].HookParameter.HookParameterName"),
            ("SetHook", "'Hooks':[{'Hook':{'HookParameters':[{'HookParameter':{'HookParameterName':'4E','HookParameterValue':'@hex257'}}]}}]", "Hooks[0].Hook.HookParameters[0].HookParameter.HookParameterValue"),
            ("Clawback", "'Amount':@usd0", "Amount"),
            ("URITokenMint", "'URI':'EFBFBE'", "URI"),
            ("URITokenMint", "'URI':'61EFBFBF'", "URI"),
            ("URITokenCreateSellOffer", "'Amount':'-1'", "Amount"),
            ("URITokenCreateSellOffer", "'Destination':'@self'", "Destination"),
            ("OracleSet", "'Provider':'@hex257'", "Provider"),
            ("OracleSet", "'URI':''", "URI"),
            ("OracleSet", "'URI':'@hex257'", "URI"),
            ("OracleSet", "'AssetClass':''", "AssetClass"),
            ("OracleSet", "'LastUpdateTime':788315200", "LastUpdateTime"),
            ("OracleSet", "'PriceDataSeries':[{'PriceData':{'BaseAsset':'USD','QuoteAsset':'0000000000000000000000005553440000000000'}}]", "PriceDataSeries[0].PriceData.QuoteAsset"),
            ("OracleSet", "'PriceDataSeries':[{'PriceData':{'BaseAsset':'XAH','QuoteAsset':'USD','AssetPrice':1}},{'PriceData':{'BaseAsset':'XAH','QuoteAsset':'USD'}}]", "PriceDataSeries[1].PriceData.BaseAsset"),
            ("OracleSet", "'PriceDataSeries':[{'PriceData':{'BaseAsset':'XAH','QuoteAsset':'USD','AssetPrice':1,'Scale':21}}]", "PriceDataSeries[0].PriceData.Scale"),
            ("OracleSet", "'PriceDataSeries':[{'PriceData':{'BaseAsset':'XAH','QuoteAsset':'USD','Scale':2}}]", "PriceDataSeries[0].PriceData.Scale"),
            ("OracleSet", "'PriceDataSeries':[{'PriceData':{'BaseAsset':'XAH','QuoteAsset':'USD','AssetPrice':'10\\u0000'}}]", "PriceDataSeries[0].PriceData.AssetPrice"),
            ("CronSet", "'Flags':1,'DelaySeconds':null,'RepeatCount':null", "StartTime"),
            ("CronSet", "'Flags':1,'DelaySeconds':null,'StartTime':null", "RepeatCount"),
            ("CronSet", "'DelaySeconds':null", "DelaySeconds"),
            ("SetRemarks", "'Remarks':[{'Remark':{'RemarkName':'@hex257'}}]", "Remarks[0].Remark.RemarkName"),
            ("SetRemarks", "'Remarks':[{'Remark':{'RemarkName':'6E','RemarkValue':'@hex257'}}]", "Remarks[0].Remark.RemarkValue"),
            ("Remit", "'Blob':'@hex131073'", "Blob"),
            ("Remit", "'MintURIToken':{'URI':''}", "MintURIToken.URI"),
            ("Remit", "'MintURIToken':{'URI':'@hex257'}", "MintURIToken.URI"),
            // Different ones, so that it is the number of them that is refused.
            ("Remit", "'URITokenIDs':@33['##@hex31']", "URITokenIDs"),
            ("ClaimReward", "'Issuer':'@self'", "Issuer"),
            ("ClaimReward", "'ClaimCurrency':{'mpt_issuance_id':'@hex24'}", "ClaimCurrency"),
        };

        /// <summary>Changes that stay within the rules, most of them next to a limit above.</summary>
        private static readonly (string Type, string Change)[] Accepted =
        {
            ("Invoke", "'TicketSequence':5,'Sequence':0"),
            ("Import", "'Issuer':null,'Sequence':0,'Fee':'0'"),
            ("Invoke", "'Flags':2147483648"),
            ("Invoke", "'Memos':[{'Memo':{'MemoData':'@hex1019'}}]"),
            ("Invoke", "'Memos':[]"),
            ("Payment", "'Destination':'@self'"),
            ("Payment", "'DeliverMin':@usd"),
            ("AccountSet", "'TransferRate':0,'TickSize':0,'MessageKey':'','Domain':''"),
            ("AccountSet", "'TransferRate':2000000000,'TickSize':16,'HookStateScale':16"),
            ("SignerListSet", "'SignerQuorum':0,'SignerEntries':null"),
            ("DepositPreauth", "'Authorize':null,'Unauthorize':'@one'"),
            ("Remit", "'URITokenIDs':@32['##@hex31']"),
            ("SetRegularKey", "'RegularKey':null"),
            ("SetRegularKey", "'RegularKey':'@zero'"),
            ("EscrowCreate", "'FinishAfter':null,'Condition':'A0258020E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855810100'"),
            ("PaymentChannelClaim", "'Amount':null,'Balance':null,'Signature':null,'PublicKey':null"),
            ("PaymentChannelCreate", "'SettleDelay':2147483647"),
            ("URITokenBuy", "'Amount':'0'"),
            ("OracleSet", "'PriceDataSeries':[{'PriceData':{'BaseAsset':'XAH','QuoteAsset':'USD','AssetPrice':740,'Scale':3}}]"),
            ("CronSet", "'Flags':1,'DelaySeconds':null,'RepeatCount':null,'StartTime':null"),
            ("CronSet", "'DelaySeconds':null,'RepeatCount':null"),
            ("ClaimReward", "'Issuer':null,'Flags':1"),
            ("ClaimReward", "'Flags':2147483648"),
            ("ClaimReward", "'Issuer':'@one','ClaimCurrency':{'currency':'USD','issuer':'@one'}"),
            ("Invoke", "'Flags':1"),
            ("Import", "'Flags':1"),
            ("EscrowFinish", "'OfferSequence':null,'EscrowID':'@hash'"),
            ("Payment", "'Paths':[@8[{'currency':'USD'}],@8[{'currency':'EUR'}],[{'currency':'USD'}],[{'currency':'EUR'}],[{'currency':'USD'}],[{'currency':'USD'}]]"),
            ("AccountSet", "'SetFlag':17"),
            ("AccountSet", "'SetFlag':0,'ClearFlag':0"),
            ("TrustSet", "'Flags':5242880"),
            ("URITokenMint", "'URI':'F09FBFBE'"),
            ("OracleSet", "'PriceDataSeries':[{'PriceData':{'BaseAsset':'XAH','QuoteAsset':'USD','AssetPrice':1,'Scale':20}},{'PriceData':{'BaseAsset':'USD','QuoteAsset':'XAH'}}]"),
            ("OracleSet", "'LastUpdateTime':946684800"),
            ("SetHook", "'Hooks':[{'Hook':{'HookGrants':[{'HookGrant':{'HookHash':'@hash','Flags':0}}],'Flags':4}}]"),
        };

        /// <summary>What waits for an amendment on the main network. Another network may have it, and there the node decides.</summary>
        private static readonly (string Type, string Change, string Path)[] Awaited =
        {
            ("Invoke", "'HookName':'6E616D65'", "HookName"),
            ("AccountSet", "'SetFlag':10,'NFTokenMinter':'@one'", "SetFlag"),
            ("AccountSet", "'ClearFlag':10", "ClearFlag"),
            ("AccountSet", "'NFTokenMinter':'@one'", "NFTokenMinter"),
            ("Invoke", "'Time':'00000000000003E8'", "Time"),
            ("SetHook", "'Hooks':[{'Hook':{'HookHash':'@hash','HookName':'6E616D65'}}]", "Hooks[0].Hook.HookName"),
            ("SetHook", "'Hooks':[{'Hook':{'HookHash':'@hash','HookName':''}}]", "Hooks[0].Hook.HookName"),
            ("Payment", "'CredentialIDs':['@hash']", "CredentialIDs"),
            ("Payment", "'CredentialIDs':@8['##@hex31']", "CredentialIDs"),
            ("EscrowFinish", "'CredentialIDs':['@hash']", "CredentialIDs"),
            ("PaymentChannelClaim", "'CredentialIDs':['@hash']", "CredentialIDs"),
            ("DepositPreauth", "'Authorize':null,'AuthorizeCredentials':[{'Credential':{'Issuer':'@one','CredentialType':'61'}}]", "AuthorizeCredentials"),
            ("DepositPreauth", "'Authorize':null,'UnauthorizeCredentials':[{'Credential':{'Issuer':'@self','CredentialType':'61'}}]", "UnauthorizeCredentials"),
            ("Payment", "'Amount':@mpt,'SendMax':null,'Paths':null,'DeliverMin':null", "Amount"),
            ("Payment", "'Amount':@mpt,'SendMax':@mpt,'Paths':null,'DeliverMin':@mpt", "Amount"),
            ("Clawback", "'Amount':@mpt,'Holder':'@one'", "Amount"),
        };

        /// <summary>What the node refuses there although it has the amendment.</summary>
        private static readonly (string Type, string Change, string Path)[] AwaitedAndWrong =
        {
            ("Invoke", "'HookName':''", "HookName"),
            ("Invoke", "'HookName':'616263'", "HookName"),
            ("Invoke", "'HookName':'@hex17'", "HookName"),
            ("Invoke", "'HookName':'FFFFFFFF'", "HookName"),
            ("SetHook", "'Hooks':[{'Hook':{'HookHash':'@hash','HookName':'616263'}}]", "Hooks[0].Hook.HookName"),
            ("SetHook", "'Hooks':[{'Hook':{'CreateCode':'','Flags':1,'HookName':'6E616D65'}}]", "Hooks[0].Hook.HookName"),
            ("Invoke", "'Time':'0000E59B67503000'", "Time"),
            ("Import", "'Time':'0000000000000001'", "Time"),
            ("Import", "'Issuer':null,'Sequence':0,'Fee':'0','Time':'0000000000000001'", "Time"),
            ("Invoke", "'Time':'00000000000003E8','Sequence':0", "Time"),
            ("Invoke", "'JsonTxDelta':'00'", "JsonTxDelta"),
            ("Payment", "'CredentialIDs':[]", "CredentialIDs"),
            ("Payment", "'CredentialIDs':@9['##@hex31']", "CredentialIDs"),
            ("Payment", "'CredentialIDs':@2['@hash']", "CredentialIDs"),
            ("DepositPreauth", "'AuthorizeCredentials':[{'Credential':{'Issuer':'@one','CredentialType':'61'}}]", "Authorize"),
            ("DepositPreauth", "'Authorize':null,'AuthorizeCredentials':[]", "AuthorizeCredentials"),
            ("DepositPreauth", "'Authorize':null,'AuthorizeCredentials':@9[{'Credential':{'Issuer':'@one','CredentialType':'61'}}]", "AuthorizeCredentials"),
            ("DepositPreauth", "'Authorize':null,'AuthorizeCredentials':@2[{'Credential':{'Issuer':'@one','CredentialType':'61'}}]", "AuthorizeCredentials[1].Credential.CredentialType"),
            ("DepositPreauth", "'Authorize':null,'AuthorizeCredentials':[{'Credential':{'Issuer':'@zero','CredentialType':'61'}}]", "AuthorizeCredentials[0].Credential.Issuer"),
            ("DepositPreauth", "'Authorize':null,'AuthorizeCredentials':[{'Credential':{'Issuer':'@one','CredentialType':''}}]", "AuthorizeCredentials[0].Credential.CredentialType"),
            ("DepositPreauth", "'Authorize':null,'AuthorizeCredentials':[{'Credential':{'Issuer':'@one','CredentialType':'@hex65'}}]", "AuthorizeCredentials[0].Credential.CredentialType"),
            ("Payment", "'Amount':@mpt,'DeliverMin':null", "SendMax"),
            ("Payment", "'Amount':@mpt,'DeliverMin':null,'SendMax':null", "Paths"),
            ("Payment", "'Amount':@mpt,'DeliverMin':null,'SendMax':null,'Paths':null,'Flags':65536", "Flags"),
            ("Payment", "'Amount':@mpt,'DeliverMin':null,'SendMax':null,'Paths':null,'Flags':262144", "Flags"),
            ("Payment", "'Amount':{'mpt_issuance_id':'@hex24','value':'0'},'DeliverMin':null,'SendMax':null,'Paths':null", "Amount"),
            ("Payment", "'Amount':{'mpt_issuance_id':'@hex24','value':'1.5'}", "Amount.value"),
            ("Payment", "'Amount':{'mpt_issuance_id':'@hex23','value':'1'}", "Amount.mpt_issuance_id"),
            ("Clawback", "'Amount':@mpt", "Holder"),
            ("Clawback", "'Amount':@mpt,'Holder':'@self'", "Holder"),
            ("CheckCreate", "'SendMax':@mpt", "SendMax"),
            ("Remit", "'Amounts':[{'AmountEntry':{'Amount':@mpt}}]", "Amounts[0].AmountEntry.Amount"),
        };

        /// <summary>
        /// Writes out a change: <c>@hexN</c> is N bytes of zeros, <c>@N[x]</c> an array with x N times, and the names are
        /// accounts, hashes and amounts.
        /// </summary>
        private static string Expand(string change)
        {
            // In what is repeated, ## is the number of the item.
            string text = Regex.Replace(change, @"@([0-9]+)\[((?:[^\[\]])*)\]", match => "[" + string.Join(
                ',',
                Enumerable.Range(0, int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
                    .Select(i => match.Groups[2].Value.Replace("##", i.ToString("X2", CultureInfo.InvariantCulture)))) + "]");
            // Code of a given size: it begins as a module does.
            text = Regex.Replace(text, "@wasm([0-9]+)", match => "0061736D" + new string(
                '0', 2 * (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) - 4)));
            text = Regex.Replace(text, "@hex([0-9]+)", match => new string(
                '0', 2 * int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)));
            string usd = WalletTransactions.Token;
            return text.Replace('\'', '"')
                .Replace("@usdNegative", usd.Replace("1.5", "-1"))
                .Replace("@usdMore", usd.Replace("1.5", "1.500001"))
                .Replace("@usd0", usd.Replace("1.5", "0"))
                .Replace("@usd", usd)
                .Replace("@eur", usd.Replace("USD", "EUR"))
                .Replace("@mpt", "{\"mpt_issuance_id\":\"" + new string('1', 48) + "\",\"value\":\"5\"}")
                .Replace("@self", Key.DerivedAddress)
                .Replace("@zero", "rrrrrrrrrrrrrrrrrrrrrhoLvTp")
                .Replace("@one", WalletTransactions.One)
                .Replace("@hash", WalletTransactions.Hash)
                .Replace("@mask", WalletTransactions.Mask);
        }

        private static JsonObject Changed(string type, string change)
            => WalletTransactions.Change(WalletTransactions.Valid(type, Key.DerivedAddress), Expand(change));

        [TestMethod]
        public void TestURules_RefuseWhatTheNodeRefuses()
        {
            List<string> wrong = new();
            foreach ((string type, string change, string path) in Refusals)
            {
                try
                {
                    Wallet.Sign(Changed(type, change));
                    wrong.Add($"{type} with {change} was signed");
                }
                catch (XahauTransactionException e)
                {
                    if (e.Path != path)
                        wrong.Add($"{type} with {change}: {e.Path} instead of {path}, {e.Message}");
                }
                catch (Exception e)
                {
                    // Not thrown on, so that one row does not hide the others.
                    wrong.Add($"{type} with {change}: {e.GetType().Name}");
                }
            }
            Assert.AreEqual(0, wrong.Count, string.Join('\n', wrong));
        }

        /// <summary>
        /// No transaction that passes the other rules gets this large, so the check is called by itself.
        /// </summary>
        [TestMethod]
        public void TestUSize_IsAtMostOneMegabyte()
        {
            const int most = 1024 * 1024;
            SigningRules.RequireSize(new string('0', 2 * most));
            Assert.AreEqual(
                XahauRefusalReason.Size,
                Assert.ThrowsExactly<XahauTransactionException>(
                    () => SigningRules.RequireSize(new string('0', 2 * (most + 1)))).Reason);
            Assert.AreEqual(64, CanonicalSignature.MaxLength(LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519").PublicKey));
            Assert.AreEqual(72, CanonicalSignature.MaxLength(Other.PublicKey));
        }

        [TestMethod]
        public void TestUAwaited_IsRefusedForTheMainNetworkOnly()
        {
            List<string> wrong = new();
            foreach ((string type, string change, string path) in Awaited)
            {
                XahauTransactionException error =
                    Assert.ThrowsExactly<XahauTransactionException>(() => Wallet.Sign(Changed(type, change)), change);
                if (error.Path != path || !error.Message.Contains("not enabled"))
                    wrong.Add($"{type} with {change}: {error.Message}");
                foreach (XahauNetwork network in OtherNetworks)
                {
                    try
                    {
                        JsonObject transaction = Changed(type, $"{change},'NetworkID':{network.Id}");
                        new XahauWallet(Key, network).Sign(transaction);
                        // A part is read with the rules of the network it names.
                        XahauWallet.Combine(new XahauWallet(Other, network).SignFor(transaction).Blob);
                    }
                    catch (XahauTransactionException e)
                    {
                        wrong.Add($"{type} with {change} on {network}: {e.Message}");
                    }
                }
            }
            Assert.AreEqual(0, wrong.Count, string.Join('\n', wrong));
        }

        [TestMethod]
        public void TestUAwaited_HasRulesOnOtherNetworksToo()
        {
            List<string> wrong = new();
            foreach ((string type, string change, string path) in AwaitedAndWrong)
            {
                foreach (XahauNetwork network in OtherNetworks)
                {
                    try
                    {
                        new XahauWallet(Key, network).Sign(Changed(type, $"{change},'NetworkID':{network.Id}"));
                        wrong.Add($"{type} with {change} was signed for {network}");
                    }
                    catch (XahauTransactionException e)
                    {
                        if (e.Path != path)
                            wrong.Add($"{type} with {change}: {e.Path} instead of {path}, {e.Message}");
                    }
                }
            }
            Assert.AreEqual(0, wrong.Count, string.Join('\n', wrong));
        }

        /// <summary>The test network has an amendment for some of these types; the library has no rules for them.</summary>
        [TestMethod]
        public void TestUUnknownTypes_AreRefusedOnEveryNetwork()
        {
            foreach (XahauNetwork network in OtherNetworks)
            {
                foreach (XahauTransactionFormat type in XahauTransactionTable.Current.Types
                    .Where(type => type.Category != XahauCategory.Signable))
                {
                    JsonObject transaction = WalletTransactions.Make(
                        type.Name, Key.DerivedAddress, $"\"NetworkID\":{network.Id}");
                    Assert.AreEqual(
                        XahauRefusalReason.TypeCannotBeSent,
                        Assert.ThrowsExactly<XahauTransactionException>(
                            () => new XahauWallet(Key, network).Sign(transaction)).Reason);
                }
            }
        }

        [TestMethod]
        public void TestURules_TakeWhatTheNodeTakes()
        {
            List<string> wrong = new();
            foreach ((string type, string change) in Accepted)
            {
                try
                {
                    Wallet.Sign(Changed(type, change));
                }
                catch (XahauTransactionException e)
                {
                    wrong.Add($"{type} with {change}: {e.Message}");
                }
            }
            Assert.AreEqual(0, wrong.Count, string.Join('\n', wrong));
        }

        [TestMethod]
        public void TestUOptOut_IsExplainedWhenAnotherFlagStandsBesideIt()
        {
            XahauTransactionException error = Assert.ThrowsExactly<XahauTransactionException>(
                () => Wallet.Sign(Changed("ClaimReward", "'Issuer':null,'Flags':2147483649")));

            Assert.AreEqual("Flags", error.Path);
            StringAssert.Contains(error.Message, "exactly 1");
            StringAssert.Contains(error.Message, "tfFullyCanonicalSig");
        }

        [TestMethod]
        public void TestUSize_IsAtMostWhatTheNodeTakes()
        {
            const string hooks = "'Hooks':@10[{'Hook':{'CreateCode':'@wasm65535','HookNamespace':'@hash','HookApiVersion':0,'HookOn':'@mask'}}]";

            // Ten hooks of the largest size stay below a mebibyte.
            Assert.IsTrue(Wallet.Sign(Changed("SetHook", hooks)).Blob.Length / 2 < 1024 * 1024);
            SigningRules.RequireSize(new string('0', 2 * 1024 * 1024));
            Assert.ThrowsExactly<XahauTransactionException>(() => SigningRules.RequireSize(new string('0', 2 * 1024 * 1024 + 2)));
        }

        [TestMethod]
        public void TestUBytes_ThatSayAnotherThingAreNotSigned()
        {
            JsonObject transaction = SigningRules.Check(Changed("Invoke", "'SigningPubKey':''"), XahauNetwork.Mainnet);
            string bytes = XahauBinary.Encode(transaction);
            SigningRules.RequireSame(transaction, bytes);

            transaction["Fee"] = "13";
            Assert.ThrowsExactly<InvalidOperationException>(() => SigningRules.RequireSame(transaction, bytes));
            transaction["Fee"] = "12";
            Assert.ThrowsExactly<InvalidOperationException>(() => SigningRules.RequireSame(transaction, bytes[..^2]));
        }

        /// <summary>The node does not sign the signature of a claim either, so it is compared on its own.</summary>
        [TestMethod]
        public void TestUClaim_TheSignatureInItIsNotAmongTheSignedBytes()
        {
            JsonObject claim = Changed("PaymentChannelClaim", "'SigningPubKey':''");
            JsonObject other = Changed("PaymentChannelClaim", "'SigningPubKey':'','Signature':'30440221'");

            Assert.AreEqual(XahauBinary.EncodeForSigning(claim), XahauBinary.EncodeForSigning(other));
            // The wallet does not sign a claim whose signature is wrong, so the two ids are computed without it.
            Assert.AreNotEqual(
                XahauBinary.TransactionHash(XahauBinary.Encode(claim)), XahauBinary.TransactionHash(XahauBinary.Encode(other)));
        }

        /// <summary>The largest and the smallest value, and one with all its digits.</summary>
        [TestMethod]
        [DataRow("9999999999999999e80")]
        [DataRow("1000000000000000e-96")]
        [DataRow("1234567.890123456")]
        [DataRow("0.0001")]
        [DataRow("100")]
        public void TestUValues_OfTokensAreSignedAsTheyAre(string value)
        {
            JsonObject remit = Changed("Remit", "'Amounts':[{'AmountEntry':{'Amount':{'currency':'USD','issuer':'@one','value':'"
                + value + "'}}}]");

            JsonObject read = XahauBinary.DecodeTransaction(Wallet.Sign(remit).Blob, out _)!;

            JsonObject amount = read["Amounts"]![0]!["AmountEntry"]!["Amount"]!.AsObject();
            Assert.AreEqual(
                XahauAmount.Issued("USD", WalletTransactions.One, value),
                XahauAmount.ReadToken("USD", WalletTransactions.One, amount["value"]!.GetValue<string>()));
        }

        [TestMethod]
        public void TestURules_AreThereForEverySignableType()
            => CollectionAssert.AreEquivalent(
                XahauTransactionTable.Current.Types.Where(t => t.Category == XahauCategory.Signable).Select(t => t.Name).ToList(),
                TypeRules.Types.ToList());

        /// <summary>When a release enables one, what waits for it has to be allowed.</summary>
        [TestMethod]
        public void TestUAwaitedAmendments_AreNotEnabled()
        {
            Assert.IsTrue(TransactionShape.AwaitedAmendments.Count >= 5);
            foreach (string name in TransactionShape.AwaitedAmendments)
            {
                XahauAmendment? amendment = XahauSource.Current.Amendments.SingleOrDefault(a => a.Name == name);
                Assert.IsFalse(amendment is { Enabled: true }, $"{name} is enabled now.");
            }
        }

        /// <summary>Every field that can be sent has a form that is checked, at every depth.</summary>
        [TestMethod]
        public void TestUShape_KnowsEveryFieldThatCanBeSent()
        {
            FieldType[] known =
            {
                FieldType.Uint8, FieldType.Uint16, FieldType.Uint32, FieldType.Uint64, FieldType.Hash128, FieldType.Hash256,
                FieldType.Blob, FieldType.AccountId, FieldType.Amount, FieldType.Currency, FieldType.Issue, FieldType.PathSet,
                FieldType.Vector256, FieldType.StArray, FieldType.StObject,
            };
            Queue<string> names = new(XahauTransactionTable.Current.Types
                .Where(type => type.Category == XahauCategory.Signable)
                .SelectMany(type => type.Fields)
                .Concat(XahauTransactionTable.Current.CommonFields)
                .Select(field => field.Name));
            HashSet<string> seen = new();
            while (names.TryDequeue(out string? name))
            {
                if (TransactionShape.Refused.ContainsKey(name) || !seen.Add(name))
                    continue;
                Assert.IsTrue(XahauProtocol.Definitions.TryGetField(name, out Field field), name);
                Assert.IsTrue(known.Any(type => ReferenceEquals(type, field.Type)), $"{name} is of another type.");
                if (ReferenceEquals(field.Type, FieldType.Uint64))
                    CollectionAssert.DoesNotContain(NodeJson.BaseTen, name, "Its text would be decimal and not hex.");

                bool isArray = ReferenceEquals(field.Type, FieldType.StArray);
                string inner = isArray ? TransactionShape.Elements[name] : name;
                if (inner != "Memo" && (isArray || ReferenceEquals(field.Type, FieldType.StObject)))
                {
                    foreach (XahauField nested in XahauInnerObjectTable.Current.ByName[inner].Fields)
                        names.Enqueue(nested.Name);
                }
            }
            Assert.IsTrue(seen.Count > 60, $"{seen.Count} fields");
        }
    }
}
