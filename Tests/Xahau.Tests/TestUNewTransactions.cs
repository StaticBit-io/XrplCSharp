using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Utils;

namespace Xahau.Tests
{
    /// <summary>
    /// The types that only Xahau has. The vectors of the network lack some of their fields and two of the types, so each
    /// type also has a sample with every field it can have, which <c>TestUInheritedTransactions</c> reads, writes and
    /// encodes.
    /// </summary>
    [TestClass]
    public class TestUNewTransactions
    {
        private const string One = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string Two = "r9AD4Yzwwc5SnTV3FNfabXMJfC9eBqkqLf";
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

        /// <summary>The fields of each type, without those that every transaction has.</summary>
        [TransactionSamples]
        private static readonly Dictionary<XahauTransactionType, string> Fields = new()
        {
            [XahauTransactionType.SetHook] = Hooks,
            [XahauTransactionType.URITokenMint] = $$$"""
                "Flags":1,"URI":"697066733A2F2F61","Digest":"{{{Hash}}}","Amount":{{{Token}}},"Destination":"{{{One}}}"
                """,
            [XahauTransactionType.URITokenBurn] = $$$""" "URITokenID":"{{{Hash}}}" """,
            [XahauTransactionType.URITokenBuy] = $$$"""
                "URITokenID":"{{{Hash}}}","Amount":{{{Token}}}
                """,
            [XahauTransactionType.URITokenCreateSellOffer] = $$$"""
                "URITokenID":"{{{Hash}}}","Amount":"100","Destination":"{{{One}}}"
                """,
            [XahauTransactionType.URITokenCancelSellOffer] = $$$"""
                "URITokenID":"{{{Hash}}}"
                """,
            [XahauTransactionType.Entropy] = $$$"""
                "LedgerSequence":3,"PublicKey":"{{{Key}}}","NextRandomDigest":"{{{Hash}}}","RandomData":"{{{Hash}}}"
                """,
            [XahauTransactionType.SetManifest] = Manifest,
            [XahauTransactionType.Cron] = $$$""" "Owner":"{{{One}}}","LedgerSequence":3 """,
            [XahauTransactionType.CronSet] = """
                "Flags":1,"DelaySeconds":120,"RepeatCount":256,"StartTime":846371051
                """,
            [XahauTransactionType.SetRemarks] = $$$"""
                "ObjectID":"{{{Hash}}}",
                "Remarks":[{"Remark":{"RemarkName":"6E","RemarkValue":"76","Flags":1}},{"Remark":{"RemarkName":"6F"}}]
                """,
            [XahauTransactionType.Remit] = $$$"""
                "Destination":"{{{One}}}","Amounts":[{"AmountEntry":{"Amount":"5"}},{"AmountEntry":{"Amount":{{{Token}}}}}],
                "URITokenIDs":{{{Ids}}},"MintURIToken":{"URI":"697066733A2F2F61","Digest":"{{{Hash}}}","Flags":1},
                "InvoiceID":"{{{Hash}}}","DestinationTag":7,"Blob":"AB","Inform":"{{{Two}}}"
                """,
            [XahauTransactionType.GenesisMint] = $$$"""
                "GenesisMints":[{"GenesisMint":{"Destination":"{{{One}}}","Amount":"100",
                                 "GovernanceFlags":"{{{Hash}}}","GovernanceMarks":"{{{Mask}}}"}}]
                """,
            [XahauTransactionType.Import] = $$$"""
                "Blob":"7B226C6564676572223A7B7D7D","Issuer":"{{{One}}}"
                """,
            [XahauTransactionType.ClaimReward] = $$$"""
                "Flags":1,"Issuer":"{{{One}}}","ClaimCurrency":{"currency":"USD","issuer":"{{{One}}}"}
                """,
            [XahauTransactionType.Invoke] = $$$"""
                "Blob":"AB","Destination":"{{{One}}}","InvoiceID":"{{{Hash}}}","DestinationTag":7
                """,
            [XahauTransactionType.EmitFailure] = $$$"""
                "LedgerSequence":3,"TransactionHash":"{{{Hash}}}"
                """,
            [XahauTransactionType.UNLReport] = $$$"""
                "LedgerSequence":3,"ActiveValidator":{"PublicKey":"{{{Key}}}","Account":"{{{One}}}"},
                "ImportVLKey":{"PublicKey":"{{{Key}}}","Account":"{{{Two}}}"}
                """,
        };

        private static string Signed(XahauTransactionType type)
            => $$$"""
                {"TransactionType":"{{{type}}}","Account":"{{{Two}}}","Fee":"10","Sequence":5,"SigningPubKey":"{{{Key}}}",
                 {{{Fields[type]}}}}
                """;

        private static T Read<T>(XahauTransactionType type)
            where T : XahauTransactionResponse
            => (T)NetworkVectors.Transaction(Signed(type));

        /// <summary>
        /// The two types that no vector has, as the network has them: the only form of a <c>SetManifest</c> the node
        /// takes has no signature of its own and no sequence (<c>SetManifest.cpp</c>), and nobody signs an
        /// <c>EmitFailure</c> (<c>TxQ.cpp</c>).
        /// </summary>
        [TestMethod]
        [DataRow(XahauTransactionType.SetManifest)]
        [DataRow(XahauTransactionType.EmitFailure)]
        public void TestUWithoutVector_ReadsAsTheNetworkHasIt(XahauTransactionType type)
        {
            string json = type == XahauTransactionType.SetManifest
                ? $$$"""
                    {"TransactionType":"SetManifest","Account":"{{{Two}}}","Fee":"2650","Sequence":0,"NetworkID":21337,
                     "SigningPubKey":"","TxnSignature":"",{{{Manifest}}}}
                    """
                : $$$"""
                    {"TransactionType":"EmitFailure","Account":"","Fee":"0","Sequence":0,"SigningPubKey":"",
                     {{{EmitDetails}}},{{{Fields[type]}}}}
                    """;
            List<string> unknown = new();

            XahauTransactionResponse read = JsonSerializer.Deserialize<XahauTransactionResponse>(
                json, XahauJsonOptions.CreateStrict(unknown))!;
            XahauTransactionResponse decoded = XahauBinary.ReadTransaction(XahauBinary.Encode(read));

            Assert.AreEqual("", string.Join(", ", unknown));
            Assert.AreEqual($"{type}Response", decoded.GetType().Name, (decoded as XahauTransactionUnknown)?.DecodeError);
            NetworkVectors.AssertSameFields(json, JsonSerializer.Serialize(decoded, XahauJsonOptions.Default), "bytes");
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

        /// <summary>
        /// Any member alone makes an element change its position, so a member that is added to the class and left out of
        /// <see cref="SetHookEntry.IsEmpty"/> fails here.
        /// </summary>
        [TestMethod]
        public void TestUSetHook_AnElementWithAnyMemberIsNotEmpty()
        {
            Assert.IsTrue(new SetHookEntry().IsEmpty);
            List<PropertyInfo> members = typeof(SetHookEntry).GetProperties().Where(property => property.CanWrite).ToList();
            Assert.AreNotEqual(0, members.Count);
            foreach (PropertyInfo member in members)
            {
                Type type = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;
                object value = type == typeof(string)
                    ? "AB"
                    : type.IsGenericType
                        ? Activator.CreateInstance(typeof(List<>).MakeGenericType(type.GetGenericArguments()))!
                        : Convert.ChangeType(1, type, CultureInfo.InvariantCulture);
                SetHookEntry entry = new();

                member.SetValue(entry, value);

                Assert.IsFalse(entry.IsEmpty, member.Name);
            }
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

        /// <summary>
        /// The node takes <c>tfOptOut</c> only alone, but a transaction that has another flag beside it is still read as
        /// it is.
        /// </summary>
        [TestMethod]
        public void TestUFlags_OfClaimRewardAreReadAsTheyAre()
        {
            ClaimRewardResponse read = (ClaimRewardResponse)NetworkVectors.Transaction(
                """{"TransactionType":"ClaimReward","Flags":2147483649}""");

            Assert.AreEqual(ClaimRewardFlags.tfOptOut | ClaimRewardFlags.tfFullyCanonicalSig, read.TypeFlags);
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

                using JsonDocument proof = JsonDocument.Parse(read.GetBlobText()!);
                Assert.IsTrue(proof.RootElement.TryGetProperty("ledger", out _), vector.ToString());
            }
            Assert.IsNull(new ImportResponse { Blob = "FF" }.GetBlobText());
            Assert.IsNull(new ImportResponse().GetBlobText());
        }

        [TestMethod]
        public void TestURemit_ReadsItsAmounts()
        {
            RemitResponse read = Read<RemitResponse>(XahauTransactionType.Remit);

            Assert.AreEqual(XahauAmount.Native(5), read.Amounts![0].Amount);
            Assert.AreEqual("1.5", read.Amounts[1].Amount!.Value);
        }
    }
}
