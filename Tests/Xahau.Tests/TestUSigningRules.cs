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
        private static readonly XahauWallet Wallet = new(Key, XahauNetwork.Mainnet);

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
            ("TicketCreate", "'TicketCount':0", "TicketCount"),
            ("TicketCreate", "'TicketCount':251", "TicketCount"),

            ("SignerListSet", "'SignerQuorum':0", "SignerEntries"),
            ("SignerListSet", "'SignerEntries':null", "SignerEntries"),
            ("SignerListSet", "'SignerEntries':[]", "SignerEntries"),
            ("SignerListSet", "'SignerQuorum':4", "SignerQuorum"),
            ("SignerListSet", "'SignerEntries':@2[{'SignerEntry':{'Account':'@one','SignerWeight':3}}]", "SignerEntries[1].SignerEntry.Account"),
            ("SignerListSet", "'SignerEntries':[{'SignerEntry':{'Account':'@self','SignerWeight':3}}]", "SignerEntries[0].SignerEntry.Account"),
            ("SignerListSet", "'SignerEntries':[{'SignerEntry':{'Account':'@one','SignerWeight':0}}]", "SignerEntries[0].SignerEntry.SignerWeight"),
            ("SignerListSet", "'SignerEntries':@33[{'SignerEntry':{'Account':'@one','SignerWeight':3}}]", "SignerEntries"),

            ("PaymentChannelCreate", "'Destination':'@self'", "Destination"),
            ("PaymentChannelCreate", "'PublicKey':'@hex33'", "PublicKey"),
            ("PaymentChannelCreate", "'Amount':'0'", "Amount"),
            ("PaymentChannelFund", "'Amount':'0'", "Amount"),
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
            ("Import", "'Issuer':'@self'", "Issuer"),
            ("Import", "'Blob':'@hex524289'", "Blob"),

            ("ClaimReward", "'Issuer':null", "Issuer"),
            ("ClaimReward", "'Flags':1", "Issuer"),
            ("ClaimReward", "'Issuer':'@one'", "Issuer"),
            ("ClaimReward", "'ClaimCurrency':{'currency':'USD','issuer':'@one'}", "Issuer"),
            ("ClaimReward", "'ClaimCurrency':{'currency':'XAH'}", "ClaimCurrency"),
            ("ClaimReward", "'ClaimCurrency':{'currency':'USD','issuer':'@self'}", "ClaimCurrency"),
        };

        /// <summary>Changes that stay within the rules, most of them next to a limit above.</summary>
        private static readonly (string Type, string Change)[] Accepted =
        {
            ("Invoke", "'TicketSequence':5,'Sequence':0"),
            ("Invoke", "'Flags':2147483648"),
            ("Invoke", "'Memos':[{'Memo':{'MemoData':'@hex1019'}}]"),
            ("Invoke", "'Memos':[]"),
            ("Payment", "'Destination':'@self'"),
            ("Payment", "'DeliverMin':@usd"),
            ("AccountSet", "'TransferRate':0,'TickSize':0,'MessageKey':'','Domain':''"),
            ("AccountSet", "'TransferRate':2000000000,'TickSize':16,'HookStateScale':16"),
            ("SignerListSet", "'SignerQuorum':0,'SignerEntries':null"),
            ("SetRegularKey", "'RegularKey':null"),
            ("SetRegularKey", "'RegularKey':'@zero'"),
            ("EscrowCreate", "'FinishAfter':null,'Condition':'A0258020'"),
            ("PaymentChannelClaim", "'Amount':null,'Balance':null,'Signature':null,'PublicKey':null"),
            ("URITokenBuy", "'Amount':'0'"),
            ("OracleSet", "'PriceDataSeries':[{'PriceData':{'BaseAsset':'XAH','QuoteAsset':'USD','AssetPrice':740,'Scale':3}}]"),
            ("CronSet", "'Flags':1,'DelaySeconds':null,'RepeatCount':null,'StartTime':null"),
            ("CronSet", "'DelaySeconds':null,'RepeatCount':null"),
            ("ClaimReward", "'Issuer':null,'Flags':1"),
            ("ClaimReward", "'Flags':2147483648"),
            ("ClaimReward", "'Issuer':'@one','ClaimCurrency':{'currency':'USD','issuer':'@one'}"),
        };

        /// <summary>
        /// Writes out a change: <c>@hexN</c> is N bytes of zeros, <c>@N[x]</c> an array with x N times, and the names are
        /// accounts, hashes and amounts.
        /// </summary>
        private static string Expand(string change)
        {
            string text = Regex.Replace(change, @"@([0-9]+)\[((?:[^\[\]])*)\]", match => "[" + string.Join(
                ',', Enumerable.Repeat(match.Groups[2].Value, int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))) + "]");
            text = Regex.Replace(text, "@hex([0-9]+)", match => new string(
                '0', 2 * int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)));
            string usd = WalletTransactions.Token;
            return text.Replace('\'', '"')
                .Replace("@usdNegative", usd.Replace("1.5", "-1"))
                .Replace("@usdMore", usd.Replace("1.5", "1.500001"))
                .Replace("@usd0", usd.Replace("1.5", "0"))
                .Replace("@usd", usd)
                .Replace("@eur", usd.Replace("USD", "EUR"))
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
            }
            Assert.AreEqual(0, wrong.Count, string.Join('\n', wrong));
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
            const string hooks = "'Hooks':@10[{'Hook':{'CreateCode':'@hex65535','HookNamespace':'@hash','HookApiVersion':0,'HookOn':'@mask'}}]";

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
            claim.Remove("SigningPubKey");
            other.Remove("SigningPubKey");
            Assert.AreNotEqual(Wallet.Sign(claim).Hash, Wallet.Sign(other).Hash);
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
            Assert.IsTrue(TransactionShape.AwaitedAmendments.Count > 0);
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
