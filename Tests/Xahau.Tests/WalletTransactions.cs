using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xahau.Models.Transactions;

using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary>A transaction as a class, as far as the wallet needs one. The classes of the library come later.</summary>
    internal sealed class TypedTransaction : IXahauTransaction
    {
        private readonly JsonObject _json;

        internal TypedTransaction(JsonObject json, XahauTransactionType type)
        {
            _json = json;
            TransactionType = type;
        }

        public XahauTransactionType TransactionType { get; }

        public JsonObject ToJson() => _json.DeepClone().AsObject();

        public IXahauTransaction WithFilled(XahauFilledFields fields)
        {
            JsonObject json = ToJson();
            json["NetworkID"] = fields.NetworkId;
            json["Sequence"] = fields.Sequence;
            json["LastLedgerSequence"] = fields.LastLedgerSequence;
            json["Fee"] = fields.Fee.Value;
            return new TypedTransaction(json, TransactionType);
        }
    }

    /// <summary>Transactions to sign: one of every type a user signs, with values the node would take.</summary>
    internal static class WalletTransactions
    {
        /// <summary>The entropy of the key that signs the transactions here.</summary>
        internal static readonly byte[] Entropy = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();

        internal const string One = "rHELPaqpMUJZvefad5vPxQvDDSVCPWu6uh";
        internal const string Two = "rvYAfWj5gh67oV6fW32ZzP3Aw4Eubs59B";
        internal const string Genesis = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        internal const string Hash = "1111111111111111111111111111111111111111111111111111111111111111";
        internal const string Mask = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFBFFFFF";
        internal const string Key = "ED8D666DD6C7073873711A837EF1B208D1A949DCBA161C871A6EDC1CC614B9952C";
        internal const string Token = $$$"""{"currency":"USD","issuer":"{{{One}}}","value":"1.5"}""";

        /// <summary>The public key of <see cref="Entropy"/>, which the claim below is signed with.</summary>
        internal static string ClaimKey { get; } = LedgerKey.FromEntropy(Entropy, "ed25519").PublicKey;

        // "CLM\0", the channel and 100 drops as 8 bytes: PayChan.h of the node.
        private static string ClaimSignature { get; } = Convert.ToHexString(LedgerKey.FromEntropy(Entropy, "ed25519")
            .Sign(Convert.FromHexString("434C4D00" + Hash + "0000000000000064")));

        internal static IReadOnlyDictionary<string, string> Fields { get; } = new Dictionary<string, string>
        {
            ["Payment"] = $$$"""
                "Destination":"{{{One}}}","Amount":{{{Token}}},"SendMax":"100","Flags":131072,"DestinationTag":7,
                "Paths":[[{"account":"{{{Two}}}","type":1},{"currency":"USD","issuer":"{{{One}}}","type":48}]],
                "InvoiceID":"{{{Hash}}}","DeliverMin":{"currency":"USD","issuer":"{{{One}}}","value":"0.5"},
                "SourceTag":4294967295,"LastLedgerSequence":900,"Memos":[{"Memo":{"MemoType":"612F62","MemoData":"00FF"}}],
                "HookParameters":[{"HookParameter":{"HookParameterName":"4E","HookParameterValue":"56"}}]
                """,
            ["EscrowCreate"] = $$$"""
                "Destination":"{{{One}}}","Amount":{{{Token}}},"CancelAfter":900,"FinishAfter":800,"DestinationTag":7
                """,
            ["EscrowFinish"] = $$$""" "Owner":"{{{One}}}","OfferSequence":5,"Fulfillment":"A0028000","Condition":"A0258020E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855810100" """,
            ["AccountSet"] = $$$"""
                "EmailHash":"98B4375E4D753221D2C6E8AAB7BD3F24","WalletLocator":"{{{Hash}}}","WalletSize":1,"MessageKey":"{{{Key}}}",
                "Domain":"6578616D706C652E636F6D","TransferRate":1005000000,"SetFlag":8,"ClearFlag":3,"TickSize":5,
                "HookStateScale":4,"AppLoader":""
                """,
            ["EscrowCancel"] = $$$""" "Owner":"{{{One}}}","EscrowID":"{{{Hash}}}" """,
            ["SetRegularKey"] = $$$""" "RegularKey":"{{{One}}}" """,
            ["OfferCreate"] = $$$""" "TakerPays":"100","TakerGets":{{{Token}}},"Expiration":900,"OfferSequence":5,"Flags":65536 """,
            ["OfferCancel"] = """ "OfferSequence":5 """,
            ["TicketCreate"] = """ "TicketCount":250 """,
            ["SignerListSet"] = $$$"""
                "SignerQuorum":3,"SignerEntries":[{"SignerEntry":{"Account":"{{{One}}}","SignerWeight":2}},
                {"SignerEntry":{"Account":"{{{Two}}}","SignerWeight":1,"WalletLocator":"{{{Hash}}}"}}]
                """,
            ["PaymentChannelCreate"] = $$$"""
                "Destination":"{{{One}}}","Amount":"100","SettleDelay":60,"PublicKey":"{{{Key}}}","CancelAfter":900
                """,
            ["PaymentChannelFund"] = $$$""" "Channel":"{{{Hash}}}","Amount":"100","Expiration":900 """,
            ["PaymentChannelClaim"] = $$$"""
                "Channel":"{{{Hash}}}","Amount":"100","Balance":"100","Signature":"{{{ClaimSignature}}}","PublicKey":"{{{ClaimKey}}}",
                "Flags":131072
                """,
            ["CheckCreate"] = $$$""" "Destination":"{{{One}}}","SendMax":{{{Token}}},"Expiration":900,"InvoiceID":"{{{Hash}}}" """,
            ["CheckCash"] = $$$""" "CheckID":"{{{Hash}}}","DeliverMin":"5" """,
            ["CheckCancel"] = $$$""" "CheckID":"{{{Hash}}}" """,
            ["DepositPreauth"] = $$$""" "Authorize":"{{{One}}}" """,
            ["TrustSet"] = $$$"""
                "LimitAmount":{"currency":"0158415500000000C1F76FF6ECB0BAC600000000","issuer":"{{{One}}}","value":"0"},
                "QualityIn":0,"QualityOut":1000000000,"Flags":131072
                """,
            ["SetHook"] = $$$"""
                "Hooks":[{"Hook":{}},
                {"Hook":{"CreateCode":"0061736D01000000","HookNamespace":"{{{Hash}}}","HookApiVersion":0,"Flags":5,
                         "HookOn":"{{{Mask}}}","HookCanEmit":"{{{Mask}}}",
                         "HookGrants":[{"HookGrant":{"HookHash":"{{{Hash}}}","Authorize":"{{{One}}}"}}],
                         "HookParameters":[{"HookParameter":{"HookParameterName":"4E"}}]}},
                {"Hook":{"HookHash":"{{{Hash}}}","HookOnIncoming":"{{{Mask}}}","HookOnOutgoing":"{{{Hash}}}"}},
                {"Hook":{"CreateCode":"","Flags":3}},{"Hook":{"HookNamespace":"{{{Hash}}}","Flags":2}}]
                """,
            ["Clawback"] = $$$""" "Amount":{{{Token}}} """,
            ["URITokenMint"] = $$$"""
                "URI":"697066733A2F2F61","Digest":"{{{Hash}}}","Amount":"0","Destination":"{{{One}}}","Flags":1
                """,
            ["URITokenBurn"] = $$$""" "URITokenID":"{{{Hash}}}" """,
            ["URITokenBuy"] = $$$""" "URITokenID":"{{{Hash}}}","Amount":{{{Token}}} """,
            ["URITokenCreateSellOffer"] = $$$""" "URITokenID":"{{{Hash}}}","Amount":"100","Destination":"{{{One}}}" """,
            ["URITokenCancelSellOffer"] = $$$""" "URITokenID":"{{{Hash}}}" """,
            ["OracleSet"] = """
                "OracleDocumentID":1,"Provider":"70","URI":"75","AssetClass":"63","LastUpdateTime":1735000000,
                "PriceDataSeries":[{"PriceData":{"BaseAsset":"XAH","QuoteAsset":"USD","AssetPrice":"00000000000002E4","Scale":3}},
                {"PriceData":{"BaseAsset":"0158415500000000C1F76FF6ECB0BAC600000000","QuoteAsset":"USD"}}]
                """,
            ["OracleDelete"] = """ "OracleDocumentID":1 """,
            ["CronSet"] = """ "DelaySeconds":120,"RepeatCount":256,"StartTime":0 """,
            ["SetRemarks"] = $$$"""
                "ObjectID":"{{{Hash}}}",
                "Remarks":[{"Remark":{"RemarkName":"6E","RemarkValue":"76","Flags":1}},{"Remark":{"RemarkName":"6F"}}]
                """,
            ["Remit"] = $$$"""
                "Destination":"{{{One}}}","Amounts":[{"AmountEntry":{"Amount":"5"}},{"AmountEntry":{"Amount":{{{Token}}}}}],
                "URITokenIDs":["{{{Hash}}}"],"MintURIToken":{"URI":"697066733A2F2F61","Digest":"{{{Hash}}}","Flags":1},
                "InvoiceID":"{{{Hash}}}","DestinationTag":7,"Blob":"AB","Inform":"{{{Two}}}"
                """,
            // An empty Blob gets a proof for the sender, see Prove.
            ["Import"] = $$$""" "Blob":"","Issuer":"{{{One}}}" """,
            ["ClaimReward"] = $$$""" "Issuer":"{{{Genesis}}}" """,
            ["Invoke"] = $$$""" "Blob":"AB","Destination":"{{{One}}}","InvoiceID":"{{{Hash}}}","DestinationTag":7 """,
        };

        /// <summary>A transaction of a type with the fields above.</summary>
        internal static JsonObject Valid(string type, string account) => Make(type, account, Fields[type]);

        /// <summary>A transaction of a type with other fields.</summary>
        /// <param name="type">The type.</param>
        /// <param name="account">The sender.</param>
        /// <param name="fields">
        /// Members without braces. They replace those that every transaction has here, and <c>null</c> removes one.
        /// </param>
        internal static JsonObject Make(string type, string account, string fields)
        {
            JsonObject transaction = JsonNode.Parse($$"""
                {"TransactionType":"{{type}}","Account":"{{account}}","Fee":"12","Sequence":7,"NetworkID":21337}
                """)!.AsObject();
            return Change(transaction, fields);
        }

        /// <summary>Gives an <c>Import</c> whose <c>Blob</c> is empty a proof for its account.</summary>
        internal static JsonObject Prove(JsonObject transaction)
        {
            if (transaction["TransactionType"] is JsonValue type && type.TryGetValue(out string? name) && name == "Import"
                && transaction["Blob"] is JsonValue blob && blob.TryGetValue(out string? text) && text.Length == 0)
            {
                transaction["Blob"] = ImportProofs.For(transaction["Account"]!.GetValue<string>());
            }
            return transaction;
        }

        internal static JsonObject Change(JsonObject transaction, string fields)
        {
            foreach ((string name, JsonNode? value) in JsonNode.Parse("{" + fields + "}")!.AsObject())
            {
                if (value is null)
                    transaction.Remove(name);
                else
                    transaction[name] = value.DeepClone();
            }
            return Prove(transaction);
        }

        /// <summary>The same as nested dictionaries and lists of plain values.</summary>
        internal static Dictionary<string, object> Dictionary(JsonObject json)
            => json.ToDictionary(member => member.Key, member => Plain(member.Value!));

        private static object Plain(JsonNode node) => node switch
        {
            JsonObject members => Dictionary(members),
            JsonArray items => items.Select(item => Plain(item!)).ToList(),
            _ => node.GetValueKind() == JsonValueKind.String
                ? node.GetValue<string>()
                : long.Parse(node.ToJsonString(), CultureInfo.InvariantCulture),
        };
    }
}
