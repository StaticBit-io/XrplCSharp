using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Utils;

namespace Xahau.Tests
{
    /// <summary>
    /// The types that Xahau inherited from the XRP Ledger. The vectors of the network have only some of their fields and
    /// none of some types, so each type also has one transaction made by hand with every field it can have.
    /// </summary>
    [TestClass]
    public class TestUInheritedTransactions
    {
        private const string One = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string Two = "r9AD4Yzwwc5SnTV3FNfabXMJfC9eBqkqLf";
        private const string Hash = "987BF468FD2F2DC8BD69C76F58A77BFD830D71370410B65A8089FBF61573FC96";
        private const string Key = "ED63863231670C47D1E073127157F68282A908FEF376D44126961D3472B429F2F7";
        private const string Token = $$$"""{"currency":"USD","issuer":"{{{One}}}","value":"1.5"}""";
        private const string Ids = $$$"""["{{{Hash}}}"]""";
        private const string Credentials = $$$"""[{"Credential":{"Issuer":"{{{One}}}","CredentialType":"4B5943"}}]""";

        /// <summary>The fields of each type, without those that every transaction has.</summary>
        [TransactionSamples]
        private static readonly Dictionary<XahauTransactionType, string> Fields = new()
        {
            [XahauTransactionType.Payment] = $$$"""
                "Destination":"{{{One}}}","Amount":{{{Token}}},"SendMax":"100",
                "Paths":[[{"account":"{{{Two}}}","type":1},{"currency":"USD","issuer":"{{{One}}}","type":48}]],
                "InvoiceID":"{{{Hash}}}","DestinationTag":7,"DeliverMin":{{{Token}}},"CredentialIDs":{{{Ids}}}
                """,
            [XahauTransactionType.EscrowCreate] = $$$"""
                "Destination":"{{{One}}}","Amount":{{{Token}}},"Condition":"A0258020E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855810100","CancelAfter":900,"FinishAfter":800,
                "DestinationTag":7
                """,
            [XahauTransactionType.EscrowFinish] = $$$"""
                "Owner":"{{{One}}}","OfferSequence":5,"EscrowID":"{{{Hash}}}","Fulfillment":"A0028000","Condition":"A0258020E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855810100",
                "CredentialIDs":{{{Ids}}}
                """,
            [XahauTransactionType.AccountSet] = $$$"""
                "EmailHash":"98B4375E4D753221D2C6E8AAB7BD3F24","WalletLocator":"{{{Hash}}}","WalletSize":1,
                "MessageKey":"{{{Key}}}","Domain":"6578616D706C652E636F6D","TransferRate":1005000000,"SetFlag":8,
                "ClearFlag":3,"TickSize":5,"NFTokenMinter":"{{{One}}}","HookStateScale":4,"AppLoader":"7B7D"
                """,
            [XahauTransactionType.EscrowCancel] = $$$"""
                "Owner":"{{{One}}}","OfferSequence":5,"EscrowID":"{{{Hash}}}"
                """,
            [XahauTransactionType.SetRegularKey] = $$$"""
                "RegularKey":"{{{One}}}"
                """,
            [XahauTransactionType.OfferCreate] = $$$"""
                "TakerPays":"100","TakerGets":{{{Token}}},"Expiration":900,"OfferSequence":5,"OfferID":"{{{Hash}}}"
                """,
            [XahauTransactionType.OfferCancel] = $$$"""
                "OfferSequence":5,"OfferID":"{{{Hash}}}"
                """,
            [XahauTransactionType.TicketCreate] = """
                "TicketCount":3
                """,
            [XahauTransactionType.SignerListSet] = $$$"""
                "SignerQuorum":2,
                "SignerEntries":[{"SignerEntry":{"Account":"{{{One}}}","SignerWeight":2,"WalletLocator":"{{{Hash}}}"}}]
                """,
            [XahauTransactionType.PaymentChannelCreate] = $$$"""
                "Destination":"{{{One}}}","Amount":{{{Token}}},"SettleDelay":60,"PublicKey":"{{{Key}}}","CancelAfter":900,
                "DestinationTag":7
                """,
            [XahauTransactionType.PaymentChannelFund] = $$$"""
                "Channel":"{{{Hash}}}","Amount":{{{Token}}},"Expiration":900
                """,
            [XahauTransactionType.PaymentChannelClaim] = $$$"""
                "Channel":"{{{Hash}}}","Amount":{{{Token}}},"Balance":{{{Token}}},"Signature":"30440220","PublicKey":"{{{Key}}}",
                "CredentialIDs":{{{Ids}}}
                """,
            [XahauTransactionType.CheckCreate] = $$$"""
                "Destination":"{{{One}}}","SendMax":{{{Token}}},"Expiration":900,"DestinationTag":7,"InvoiceID":"{{{Hash}}}"
                """,
            [XahauTransactionType.CheckCash] = $$$"""
                "CheckID":"{{{Hash}}}","Amount":{{{Token}}},"DeliverMin":"5"
                """,
            [XahauTransactionType.CheckCancel] = $$$"""
                "CheckID":"{{{Hash}}}"
                """,
            [XahauTransactionType.DepositPreauth] = $$$"""
                "Authorize":"{{{One}}}","Unauthorize":"{{{Two}}}","AuthorizeCredentials":{{{Credentials}}},
                "UnauthorizeCredentials":{{{Credentials}}}
                """,
            [XahauTransactionType.TrustSet] = $$$"""
                "LimitAmount":{{{Token}}},"QualityIn":1000000000,"QualityOut":990000000
                """,
            [XahauTransactionType.AccountDelete] = $$$"""
                "Destination":"{{{One}}}","DestinationTag":7,"CredentialIDs":{{{Ids}}}
                """,
            [XahauTransactionType.Clawback] = $$$"""
                "Amount":{{{Token}}},"Holder":"{{{Two}}}"
                """,
            [XahauTransactionType.OracleSet] = """
                "OracleDocumentID":1,"Provider":"6F6E65","URI":"6F6E65","AssetClass":"63757272656E6379",
                "LastUpdateTime":1797774817,
                "PriceDataSeries":[{"PriceData":{"BaseAsset":"XAH","QuoteAsset":"USD","AssetPrice":"7c38","Scale":6}},
                                   {"PriceData":{"BaseAsset":"EVR","QuoteAsset":"USD"}}]
                """,
            [XahauTransactionType.OracleDelete] = """
                "OracleDocumentID":1
                """,
            [XahauTransactionType.EnableAmendment] = $$$"""
                "LedgerSequence":3,"Amendment":"{{{Hash}}}"
                """,
            [XahauTransactionType.SetFee] = """
                "LedgerSequence":3,"BaseFee":"a","ReferenceFeeUnits":10,"ReserveBase":1000000,"ReserveIncrement":200000,
                "BaseFeeDrops":"10","ReserveBaseDrops":"1000000","ReserveIncrementDrops":"200000"
                """,
            [XahauTransactionType.UNLModify] = $$$"""
                "UNLModifyDisabling":1,"LedgerSequence":3,"UNLModifyValidator":"{{{Key}}}"
                """,
        };

        private static IEnumerable<object[]> Samples
            => TransactionSamples.All.Select(sample => new object[] { sample.Type, sample.Fields });

        private static IEnumerable<object[]> Classes => TransactionModels.All.Keys.Select(type => new object[] { type });

        private static string Json(XahauTransactionType type, string fields, string more = "")
            => $$$"""
                {"TransactionType":"{{{type}}}","Account":"{{{Two}}}","Fee":"10","Sequence":5,"SigningPubKey":"{{{Key}}}",
                 {{{fields}}}{{{more}}}}
                """;

        [TestMethod]
        [DynamicData(nameof(Samples))]
        public void TestUHandMade_HasEveryFieldAndReadsAndWritesItBack(XahauTransactionType type, string fields)
        {
            string json = Json(type, fields);
            CollectionAssert.IsSubsetOf(
                XahauTransactionTable.Current.ByName[type.ToString()].Fields.Select(field => field.Name).ToList(),
                JsonNode.Parse(json)!.AsObject().Select(member => member.Key).ToList(),
                "The sample lacks a field of the table.");
            List<string> unknown = new();

            XahauTransactionResponse read = JsonSerializer.Deserialize<XahauTransactionResponse>(
                json, XahauJsonOptions.CreateStrict(unknown))!;

            Assert.AreEqual("", string.Join(", ", unknown));
            Assert.AreEqual($"{type}Response", read.GetType().Name, (read as XahauTransactionUnknown)?.DecodeError);
            NetworkVectors.AssertSameFields(json, JsonSerializer.Serialize(read, XahauJsonOptions.Default), "JSON");

            string blob = XahauBinary.Encode(read);
            XahauTransactionResponse decoded = XahauBinary.ReadTransaction(blob);

            Assert.AreEqual(read.GetType(), decoded.GetType(), (decoded as XahauTransactionUnknown)?.DecodeError);
            NetworkVectors.AssertSameFields(json, JsonSerializer.Serialize(decoded, XahauJsonOptions.Default), "bytes");
            Assert.AreEqual(blob, XahauBinary.Encode(decoded));
        }

        /// <summary>A member that a transaction need not have, or that the node left out, is <c>null</c>.</summary>
        [TestMethod]
        [DynamicData(nameof(Classes))]
        public void TestURead_DoesNotNeedAnyFieldOfTheType(XahauTransactionType type)
        {
            XahauTransactionResponse read = NetworkVectors.Transaction($$$"""{"TransactionType":"{{{type}}}"}""");

            Assert.AreEqual($"{type}Response", read.GetType().Name, (read as XahauTransactionUnknown)?.DecodeError);
            Assert.AreEqual(
                $$$"""{"TransactionType":"{{{type}}}"}""", JsonSerializer.Serialize(read, XahauJsonOptions.Default));
        }

        [TestMethod]
        public void TestUFlags_KeepBitsWithoutAName()
        {
            TrustSetResponse read = (TrustSetResponse)NetworkVectors.Transaction(
                """{"TransactionType":"TrustSet","Flags":2147614721}""");

            Assert.AreEqual(2147614721u, read.Flags);
            Assert.IsTrue(read.TypeFlags!.Value.HasFlag(TrustSetFlags.tfSetNoRipple));
            Assert.IsTrue(read.TypeFlags!.Value.HasFlag(TrustSetFlags.tfFullyCanonicalSig));
            Assert.AreEqual(2147614721u, (uint)read.TypeFlags.Value);
            Assert.IsNull(((TrustSetResponse)NetworkVectors.Transaction("""{"TransactionType":"TrustSet"}""")).TypeFlags);
        }

        [TestMethod]
        public void TestUFlags_OfAccountSetKeepAValueWithoutAName()
        {
            const string Json = """{"TransactionType":"AccountSet","SetFlag":8,"ClearFlag":999}""";

            AccountSetResponse read = (AccountSetResponse)NetworkVectors.Transaction(Json);

            Assert.AreEqual(AccountSetAsfFlag.asfDefaultRipple, read.SetFlag);
            Assert.AreEqual(999u, (uint)read.ClearFlag!.Value);
            NetworkVectors.AssertSameFields(Json, JsonSerializer.Serialize(read, XahauJsonOptions.Default), "written");
        }

        [TestMethod]
        public void TestUPayment_ReadsTheAmountThatVersion2CallsDeliverMax()
        {
            PaymentResponse read = (PaymentResponse)NetworkVectors.Transaction(
                """{"tx_json":{"TransactionType":"Payment","DeliverMax":"5"},"hash":"AB"}""");

            Assert.AreEqual(XahauAmount.Native(5), read.Amount);
            string written = JsonSerializer.Serialize<XahauTransactionResponse>(read, XahauJsonOptions.Default);
            StringAssert.Contains(written, "\"Amount\":\"5\"");
            Assert.IsFalse(written.Contains("DeliverMax", StringComparison.Ordinal), written);
        }

        [TestMethod]
        // Version 1 has Amount next to the metadata, version 2 has DeliverMax inside tx_json.
        [DataRow(1, "tesSUCCESS", "", "5")]
        [DataRow(2, "tesSUCCESS", "", "5")]
        [DataRow(1, "tesSUCCESS", ",\"delivered_amount\":\"3\",\"DeliveredAmount\":\"3\"", "3")]
        [DataRow(2, "tesSUCCESS", ",\"DeliveredAmount\":\"3\"", "3")]
        [DataRow(1, "tecPATH_PARTIAL", "", null)]
        [DataRow(2, "tecPATH_PARTIAL", "", null)]
        public void TestUPayment_Delivered(int version, string result, string more, string? expected)
        {
            string meta = $$$"""{"TransactionIndex":1,"TransactionResult":"{{{result}}}","AffectedNodes":[]{{{more}}}}""";
            string json = version == 1
                ? $$$"""{"TransactionType":"Payment","Amount":"5","meta":{{{meta}}}}"""
                : $$$"""{"tx_json":{"TransactionType":"Payment","DeliverMax":"5"},"meta":{{{meta}}}}""";

            Assert.AreEqual(expected, Delivered(NetworkVectors.Transaction(json)));
        }

        [TestMethod]
        [DataRow("\"Amount\":\"5\"", "tesSUCCESS", "", "5")]
        [DataRow("\"DeliverMin\":\"2\"", "tesSUCCESS", ",\"DeliveredAmount\":\"3\"", "3")]
        [DataRow("\"DeliverMin\":\"2\"", "tesSUCCESS", "", null)]
        [DataRow("\"Amount\":\"5\"", "tecPATH_PARTIAL", "", null)]
        public void TestUCheckCash_Delivered(string amount, string result, string more, string? expected)
            => Assert.AreEqual(expected, Delivered(NetworkVectors.Transaction(
                $$$"""
                {"TransactionType":"CheckCash",{{{amount}}},
                 "meta":{"TransactionIndex":1,"TransactionResult":"{{{result}}}","AffectedNodes":[]{{{more}}}}}
                """)));

        /// <summary>Binary metadata leaves the amount of a full payment or check out.</summary>
        [TestMethod]
        [DataRow(XahauTransactionType.Payment)]
        [DataRow(XahauTransactionType.CheckCash)]
        public void TestUDelivered_FromBytesIsTheAmountAskedFor(XahauTransactionType type)
        {
            string blob = XahauBinary.Encode(NetworkVectors.Transaction(Json(type, Fields[type])));
            string meta = XahauProtocol.Codec.Encode(JsonNode.Parse(
                """{"TransactionIndex":1,"TransactionResult":"tesSUCCESS","AffectedNodes":[]}""")!);

            XahauTransactionResponse read =
                NetworkVectors.Transaction($$$"""{"tx_blob":"{{{blob}}}","meta":"{{{meta}}}"}""");

            Assert.AreEqual("1.5", Delivered(read));
        }

        private static string? Delivered(XahauTransactionResponse transaction)
            => transaction.DeliveredAmount is XahauDeliveredAmount delivered
                ? delivered.Amount?.Value ?? "unavailable"
                : null;
    }
}
