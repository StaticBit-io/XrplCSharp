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
    /// The types that only Xahau has. The vectors of the network lack some of their fields and two of the types, so each
    /// type also has one transaction made by hand with every field it can have.
    /// </summary>
    [TestClass]
    public class TestUNewTransactions
    {
        private const string One = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string Two = "r9AD4Yzwwc5SnTV3FNfabXMJfC9eBqkqLf";
        private const string Zero = "rrrrrrrrrrrrrrrrrrrrrhoLvTp";
        private const string Hash = "987BF468FD2F2DC8BD69C76F58A77BFD830D71370410B65A8089FBF61573FC96";
        private const string Key = "ED63863231670C47D1E073127157F68282A908FEF376D44126961D3472B429F2F7";
        private const string Mask = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFBFFFFF";
        private const string Token = $$$"""{"currency":"USD","issuer":"{{{One}}}","value":"1.5"}""";
        private const string Ids = $$$"""["{{{Hash}}}"]""";

        /// <summary>A WebAssembly header, then nothing.</summary>
        private const string Code = "0061736D01000000";

        /// <summary>Four positions: left alone, a new hook, an installation by hash and a deletion.</summary>
        private const string Hooks = $$$"""
            "Hooks":[
              {"Hook":{}},
              {"Hook":{"CreateCode":"{{{Code}}}","HookNamespace":"{{{Hash}}}","HookApiVersion":0,"Flags":5,
                       "HookOn":"{{{Mask}}}","HookCanEmit":"{{{Mask}}}","HookName":"6E616D65",
                       "HookGrants":[{"HookGrant":{"HookHash":"{{{Hash}}}","Authorize":"{{{One}}}","Flags":1}}],
                       "HookParameters":[{"HookParameter":{"HookParameterName":"4E","HookParameterValue":"56"}}]}},
              {"Hook":{"HookHash":"{{{Hash}}}","HookOnIncoming":"{{{Mask}}}","HookOnOutgoing":"{{{Hash}}}"}},
              {"Hook":{"CreateCode":"","Flags":3}}
            ]
            """;

        private const string Manifest = $$$"""
            "Manifest":{"Version":0,"Sequence":4294967295,"PublicKey":"{{{Key}}}","SigningPubKey":"{{{Key}}}",
                        "Signature":"AB","MasterSignature":"CD","Domain":"6578616D706C652E636F6D"}
            """;

        private const string EmitDetails = $$$"""
            "EmitDetails":{"EmitGeneration":1,"EmitBurden":"1","EmitParentTxnID":"{{{Hash}}}","EmitNonce":"{{{Hash}}}",
                           "EmitHookHash":"{{{Hash}}}"}
            """;

        /// <summary>Each type as the network has it, with every field of the type.</summary>
        private static readonly Dictionary<XahauTransactionType, string> Samples = new()
        {
            [XahauTransactionType.SetHook] = Signed("SetHook", Hooks),
            [XahauTransactionType.URITokenMint] = Signed("URITokenMint", $$$"""
                "Flags":1,"URI":"697066733A2F2F61","Digest":"{{{Hash}}}","Amount":{{{Token}}},"Destination":"{{{One}}}"
                """),
            [XahauTransactionType.URITokenBurn] = Signed("URITokenBurn", $$$""" "URITokenID":"{{{Hash}}}" """),
            [XahauTransactionType.URITokenBuy] = Signed("URITokenBuy", $$$"""
                "URITokenID":"{{{Hash}}}","Amount":{{{Token}}}
                """),
            [XahauTransactionType.URITokenCreateSellOffer] = Signed("URITokenCreateSellOffer", $$$"""
                "URITokenID":"{{{Hash}}}","Amount":"100","Destination":"{{{One}}}"
                """),
            [XahauTransactionType.URITokenCancelSellOffer] = Signed("URITokenCancelSellOffer", $$$"""
                "URITokenID":"{{{Hash}}}"
                """),
            [XahauTransactionType.Entropy] = Pseudo("Entropy", "", $$$"""
                "LedgerSequence":3,"PublicKey":"{{{Key}}}","NextRandomDigest":"{{{Hash}}}","RandomData":"{{{Hash}}}"
                """),
            // The one form the node takes: no signature of its own, and no sequence (SetManifest.cpp).
            [XahauTransactionType.SetManifest] = $$$"""
                {"TransactionType":"SetManifest","Account":"{{{Two}}}","Fee":"2650","Sequence":0,"NetworkID":21337,
                 "SigningPubKey":"","TxnSignature":"",{{{Manifest}}}}
                """,
            [XahauTransactionType.Cron] = Pseudo("Cron", Zero, $$$""" "Owner":"{{{One}}}","LedgerSequence":3 """),
            [XahauTransactionType.CronSet] = Signed("CronSet", """
                "Flags":1,"DelaySeconds":120,"RepeatCount":256,"StartTime":846371051
                """),
            [XahauTransactionType.SetRemarks] = Signed("SetRemarks", $$$"""
                "ObjectID":"{{{Hash}}}",
                "Remarks":[{"Remark":{"RemarkName":"6E","RemarkValue":"76","Flags":1}},{"Remark":{"RemarkName":"6F"}}]
                """),
            [XahauTransactionType.Remit] = Signed("Remit", $$$"""
                "Destination":"{{{One}}}","Amounts":[{"AmountEntry":{"Amount":"5"}},{"AmountEntry":{"Amount":{{{Token}}}}}],
                "URITokenIDs":{{{Ids}}},"MintURIToken":{"URI":"697066733A2F2F61","Digest":"{{{Hash}}}","Flags":1},
                "InvoiceID":"{{{Hash}}}","DestinationTag":7,"Blob":"AB","Inform":"{{{Two}}}"
                """),
            [XahauTransactionType.GenesisMint] = Pseudo("GenesisMint", One, $$$"""
                {{{EmitDetails}}},
                "GenesisMints":[{"GenesisMint":{"Destination":"{{{One}}}","Amount":"100",
                                 "GovernanceFlags":"{{{Hash}}}","GovernanceMarks":"{{{Mask}}}"}}]
                """),
            [XahauTransactionType.Import] = Signed("Import", $$$"""
                "Blob":"7B226C6564676572223A7B7D7D","Issuer":"{{{One}}}"
                """),
            [XahauTransactionType.ClaimReward] = Signed("ClaimReward", $$$"""
                "Flags":1,"Issuer":"{{{One}}}","ClaimCurrency":{"currency":"USD","issuer":"{{{One}}}"}
                """),
            [XahauTransactionType.Invoke] = Signed("Invoke", $$$"""
                "Blob":"AB","Destination":"{{{One}}}","InvoiceID":"{{{Hash}}}","DestinationTag":7
                """),
            [XahauTransactionType.EmitFailure] = Pseudo("EmitFailure", "", $$$"""
                {{{EmitDetails}}},"LedgerSequence":3,"TransactionHash":"{{{Hash}}}"
                """),
            [XahauTransactionType.UNLReport] = Pseudo("UNLReport", "", $$$"""
                "LedgerSequence":3,"ActiveValidator":{"PublicKey":"{{{Key}}}","Account":"{{{One}}}"},
                "ImportVLKey":{"PublicKey":"{{{Key}}}","Account":"{{{Two}}}"}
                """),
        };

        private static IEnumerable<object[]> Types => Samples.Keys.Select(type => new object[] { type });

        private static string Signed(string type, string fields)
            => $$$"""
                {"TransactionType":"{{{type}}}","Account":"{{{Two}}}","Fee":"10","Sequence":5,"SigningPubKey":"{{{Key}}}",
                 {{{fields}}}}
                """;

        /// <summary>A transaction that nobody signs: no fee, sequence or key.</summary>
        private static string Pseudo(string type, string account, string fields)
            => $$$"""
                {"TransactionType":"{{{type}}}","Account":"{{{account}}}","Fee":"0","Sequence":0,"SigningPubKey":"",
                 {{{fields}}}}
                """;

        private static T Read<T>(XahauTransactionType type)
            where T : XahauTransactionResponse
            => (T)NetworkVectors.Transaction(Samples[type]);

        [TestMethod]
        [DynamicData(nameof(Types))]
        public void TestUHandMade_HasEveryFieldAndReadsAndWritesItBack(XahauTransactionType type)
        {
            string json = Samples[type];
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
        [DynamicData(nameof(Types))]
        public void TestURead_DoesNotNeedAnyFieldOfTheType(XahauTransactionType type)
        {
            XahauTransactionResponse read = NetworkVectors.Transaction($$$"""{"TransactionType":"{{{type}}}"}""");

            Assert.AreEqual($"{type}Response", read.GetType().Name, (read as XahauTransactionUnknown)?.DecodeError);
            Assert.AreEqual(
                $$$"""{"TransactionType":"{{{type}}}"}""", JsonSerializer.Serialize(read, XahauJsonOptions.Default));
        }

        /// <summary>
        /// The place of an element of <c>Hooks</c> is the position of the hook on the account, so an element that changes
        /// nothing has to stay where it is.
        /// </summary>
        [TestMethod]
        public void TestUSetHook_KeepsThePositionsItLeavesAlone()
        {
            SetHookResponse read = Read<SetHookResponse>(XahauTransactionType.SetHook);

            SetHookResponse decoded = (SetHookResponse)XahauBinary.ReadTransaction(XahauBinary.Encode(read));

            Assert.AreEqual(4, decoded.Hooks!.Count);
            CollectionAssert.AreEqual(
                new[] { true, false, false, false }, decoded.Hooks.Select(hook => hook.IsEmpty).ToArray());
            StringAssert.Contains(
                JsonSerializer.Serialize(decoded, XahauJsonOptions.Default), "\"Hooks\":[{\"Hook\":{}},");
        }

        [TestMethod]
        public void TestUSetHook_GivesTheCodeAsBytesAndTheFlagsByName()
        {
            IReadOnlyList<SetHookEntry> hooks = Read<SetHookResponse>(XahauTransactionType.SetHook).Hooks!;

            CollectionAssert.AreEqual(new byte[] { 0, 0x61, 0x73, 0x6D, 1, 0, 0, 0 }, hooks[1].GetCreateCode());
            Assert.AreEqual(HookSetFlags.hsfOVERRIDE | HookSetFlags.hsfCOLLECT, hooks[1].EntryFlags);
            Assert.AreEqual(Mask, hooks[1].HookOn);
            Assert.AreEqual(One, hooks[1].HookGrants!.Single().Authorize);
            Assert.AreEqual("56", hooks[1].HookParameters!.Single().HookParameterValue);

            // An empty code deletes the hook, which is not the same as no code.
            Assert.AreEqual(0, hooks[3].GetCreateCode()!.Length);
            Assert.AreEqual(HookSetFlags.hsfOVERRIDE | HookSetFlags.hsfNSDELETE, hooks[3].EntryFlags);
            Assert.IsNull(hooks[2].GetCreateCode());
            Assert.IsNull(hooks[2].EntryFlags);
            Assert.IsNull(new SetHookEntry { CreateCode = "no hex" }.GetCreateCode());
        }

        [TestMethod]
        public void TestUFlags_OfTheNestedObjects()
        {
            Assert.AreEqual(
                URITokenMintFlags.tfBurnable,
                Read<RemitResponse>(XahauTransactionType.Remit).MintURIToken!.EntryFlags);
            IReadOnlyList<Remark> remarks = Read<SetRemarksResponse>(XahauTransactionType.SetRemarks).Remarks!;
            Assert.AreEqual(RemarkFlags.Immutable, remarks[0].EntryFlags);
            Assert.IsNull(remarks[1].EntryFlags);
            Assert.IsNull(remarks[1].RemarkValue);
        }

        /// <summary>The proof of an import is JSON; the class gives its text and does not look into it.</summary>
        [TestMethod]
        public void TestUImport_GivesTheTextOfTheProof()
        {
            List<NetworkVector> vectors =
                NetworkVectors.Transactions.Where(vector => vector.Type == "Import").ToList();
            Assert.AreNotEqual(0, vectors.Count);
            foreach (NetworkVector vector in vectors)
            {
                ImportResponse read = (ImportResponse)NetworkVectors.Transaction(vector.Json);

                using JsonDocument proof = JsonDocument.Parse(read.BlobText!);
                Assert.IsTrue(proof.RootElement.TryGetProperty("ledger", out _), vector.ToString());
            }
            Assert.IsNull(new ImportResponse { Blob = "FF" }.BlobText);
            Assert.IsNull(new ImportResponse().BlobText);
        }

        [TestMethod]
        public void TestURemit_ReadsItsAmounts()
        {
            RemitResponse read = Read<RemitResponse>(XahauTransactionType.Remit);

            Assert.AreEqual(XahauAmount.Native(5), read.Amounts![0].Amount);
            Assert.AreEqual("1.5", read.Amounts[1].Amount!.Value.Value);
        }
    }
}
