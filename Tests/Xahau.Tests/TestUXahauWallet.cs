using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.AddressCodec;
using Xrpl.Core;
using Xrpl.Keypairs;

namespace Xahau.Tests
{
    [TestClass]
    public class TestUXahauWallet
    {
        private const string SignerSeed = "snoPBrXtMeMyMHUVTgbuqAfg1SUTb";

        private static readonly LedgerKey Sender = LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519");
        private static readonly LedgerKey SecpKey = LedgerKey.FromEntropy(WalletTransactions.Entropy, "secp256k1");
        private static readonly LedgerKey Cosigner = LedgerKey.FromSeed(SignerSeed);

        private static readonly XahauWallet Wallet = new(Sender, XahauNetwork.Mainnet);
        private static readonly XahauWallet Other = new(Cosigner, XahauNetwork.Mainnet);

        private static JsonObject Tx(string type, string fields)
            => WalletTransactions.Make(type, Sender.DerivedAddress, fields);

        private static JsonObject Payment(string fields = "")
            => WalletTransactions.Change(
                Tx("Payment", $$$""" "Destination":"{{{WalletTransactions.One}}}","Amount":"1000000" """), fields);

        public static IEnumerable<object[]> SignableTypes()
            => XahauTransactionTable.Current.Types
                .Where(type => type.Category == XahauCategory.Signable)
                .Select(type => new object[] { type.Name });

        /// <summary>Every way into the wallet, for one signer and for several.</summary>
        private static IEnumerable<(string Name, Func<XahauSignature> Sign)> Ways(
            JsonObject transaction, XahauWallet alone, XahauWallet cosigner)
        {
            yield return ("JSON", () => alone.Sign(transaction));
            yield return ("JSON, several", () => cosigner.SignFor(transaction));
            Dictionary<string, object> dictionary = WalletTransactions.Dictionary(transaction);
            yield return ("dictionary", () => alone.Sign(dictionary));
            yield return ("dictionary, several", () => cosigner.SignFor(dictionary));
            XahauTransactionType type = Enum.TryParse(transaction["TransactionType"]?.ToString(), out XahauTransactionType known)
                ? known
                : XahauTransactionType.Payment;
            yield return ("typed", () => alone.Sign(new TypedTransaction(transaction, type)));
            yield return ("typed, several", () => cosigner.SignFor(new TypedTransaction(transaction, type)));
        }

        /// <summary>Checks that every way refuses it, and that the key was not asked for a signature.</summary>
        private static void AssertRefused(JsonObject transaction, string path, string text = "", XahauNetwork? network = null)
        {
            int signatures = 0;
            byte[] Count(byte[] message)
            {
                signatures++;
                return Sender.Sign(message);
            }
            XahauNetwork expected = network ?? XahauNetwork.Mainnet;
            XahauWallet alone = new(LedgerKey.FromExternalSigner(Sender.PublicKey, Count), expected);
            XahauWallet cosigner = new(LedgerKey.FromExternalSigner(Cosigner.PublicKey, Count), expected);

            foreach ((string name, Func<XahauSignature> sign) in Ways(transaction, alone, cosigner))
            {
                XahauTransactionException error = Assert.ThrowsExactly<XahauTransactionException>(() => sign(), name);
                Assert.AreEqual(path, error.Path, $"{name}: {error.Message}");
                StringAssert.Contains(error.Message, path, name);
                StringAssert.Contains(error.Message, text, name);
            }
            Assert.AreEqual(0, signatures);
        }

        [TestMethod]
        [DynamicData(nameof(SignableTypes))]
        public void TestUSign_EveryTypeVerifiesAndReadsAsItWasGiven(string type)
        {
            foreach (LedgerKey key in new[] { Sender, SecpKey })
            {
                XahauWallet wallet = new(key, XahauNetwork.Mainnet);
                JsonObject transaction = WalletTransactions.Valid(type, key.DerivedAddress);
                foreach ((string name, Func<XahauSignature> sign) in Ways(transaction, wallet, Other))
                {
                    XahauSignature signed = sign();
                    JsonObject read = XahauBinary.DecodeTransaction(signed.Blob, out string? error)!;
                    Assert.IsNull(error, name);
                    Assert.AreEqual(XahauBinary.TransactionHash(signed.Blob), signed.Hash);

                    JsonObject expected = transaction.DeepClone().AsObject();
                    bool isPart = read.ContainsKey("Signers");
                    Assert.AreEqual(name.EndsWith("several", StringComparison.Ordinal), isPart, name);
                    expected["SigningPubKey"] = isPart ? string.Empty : key.PublicKey;
                    JsonObject signer = isPart ? read["Signers"]![0]!["Signer"]!.AsObject() : read;
                    string signature = signer["TxnSignature"]!.GetValue<string>();
                    string publicKey = signer["SigningPubKey"]!.GetValue<string>();
                    read.Remove(isPart ? "Signers" : "TxnSignature");
                    NetworkVectors.AssertSameFields(expected.ToJsonString(), read.ToJsonString(), $"{type}, {name}");

                    string message = isPart
                        ? XahauBinary.EncodeForMultiSigning(read, Other.Account)
                        : XahauBinary.EncodeForSigning(read);
                    Assert.AreEqual(isPart ? Other.PublicKey : key.PublicKey, publicKey);
                    Assert.IsTrue(XrplKeypairs.Verify(Convert.FromHexString(message), signature, publicKey), name);
                }
            }
        }

        [TestMethod]
        public void TestUSamples_AreOneOfEveryType()
            => CollectionAssert.AreEquivalent(
                SignableTypes().Select(row => (string)row[0]).ToList(), WalletTransactions.Fields.Keys.ToList());

        private static IEnumerable<NetworkVector> SentByUsers()
            => NetworkVectors.Transactions.Where(vector =>
            {
                JsonObject json = JsonNode.Parse(vector.Json)!.AsObject();
                return XahauTransactionTable.Current.ByName[vector.Type].Category == XahauCategory.Signable
                    && !json.ContainsKey("EmitDetails")
                    // Some transactions in the ledger have none, and the wallet signs no such ones.
                    && json.ContainsKey("NetworkID");
            });

        /// <summary>The signatures in the ledger fit the bytes that are signed here, and the rules refuse none of them.</summary>
        [TestMethod]
        public void TestUNetwork_SignaturesOfTheLedgerFitOurBytes()
        {
            int single = 0;
            int several = 0;
            List<string> wrong = new();
            foreach (NetworkVector vector in SentByUsers())
            {
                try
                {
                    JsonObject fields = SigningRules.CheckDecoded(XahauBinary.DecodeTransaction(vector.Blob, out _)!);
                    JsonArray? signers = fields["Signers"] as JsonArray;
                    string? alone = fields["TxnSignature"]?.GetValue<string>();
                    fields.Remove("Signers");
                    fields.Remove("TxnSignature");
                    if (signers is null)
                    {
                        single++;
                        if (!Verifies(XahauBinary.EncodeForSigning(fields), fields, alone!))
                            wrong.Add($"{vector}: the signature");
                        continue;
                    }
                    several++;
                    foreach (JsonNode? element in signers)
                    {
                        JsonObject signer = element!["Signer"]!.AsObject();
                        string message = XahauBinary.EncodeForMultiSigning(fields, signer["Account"]!.GetValue<string>());
                        if (!Verifies(message, signer, signer["TxnSignature"]!.GetValue<string>()))
                            wrong.Add($"{vector}: the signature of {signer["Account"]}");
                    }
                }
                catch (XahauTransactionException e)
                {
                    wrong.Add($"{vector}: {e.Message}");
                }
            }

            Assert.AreEqual(0, wrong.Count, string.Join('\n', wrong));
            Assert.IsTrue(single > 100, $"{single} with one signature");
            Assert.AreEqual(7, several);
        }

        private static bool Verifies(string message, JsonObject signer, string signature)
            => LedgerKey.Verify(
                signer["SigningPubKey"]!.GetValue<string>(), Convert.FromHexString(message), Convert.FromHexString(signature));

        /// <summary>Taken apart and combined in the other order, the transaction of the ledger comes out byte by byte.</summary>
        [TestMethod]
        public void TestUCombine_GivesTheMultisignedTransactionsOfTheLedger()
        {
            int most = 0;
            foreach (NetworkVector vector in SentByUsers())
            {
                JsonObject fields = XahauBinary.DecodeTransaction(vector.Blob, out _)!;
                if (fields["Signers"] is not JsonArray signers)
                    continue;
                string[] parts = Enumerable.Reverse(signers.ToList()).Select(signer =>
                {
                    JsonObject part = fields.DeepClone().AsObject();
                    part["Signers"] = new JsonArray(signer!.DeepClone());
                    return XahauBinary.Encode(part);
                }).ToArray();

                XahauSignature combined = XahauWallet.Combine(parts);

                Assert.AreEqual(vector.Blob, combined.Blob);
                Assert.AreEqual(vector.Hash, combined.Hash);
                most = Math.Max(most, parts.Length);
            }
            Assert.AreEqual(2, most);
        }

        [TestMethod]
        public void TestUNetworkId_HasToBeThatOfTheWallet()
        {
            AssertRefused(Payment("\"NetworkID\":null"), "NetworkID", "missing");
            AssertRefused(Payment("\"NetworkID\":21338"), "NetworkID", "21338");
            AssertRefused(Payment("\"NetworkID\":12345"), "NetworkID", "12345");
            AssertRefused(Payment("\"NetworkID\":0"), "NetworkID", "network 0");
            AssertRefused(Payment(), "NetworkID", "21338 (Xahau testnet)", XahauNetwork.Testnet);
            AssertRefused(Payment(), "NetworkID", "21339", XahauNetwork.Custom(21339, isTest: true));
        }

        [TestMethod]
        [DataRow("\"21337\"")]
        [DataRow("-21337")]
        [DataRow("4294988633")]
        [DataRow("true")]
        [DataRow("{}")]
        public void TestUNetworkId_HasOneForm(string value)
            => StringAssert.Contains(Refusal(Payment($"\"NetworkID\":{value}")).Message, "NetworkID: The value has to be a whole number");

        [TestMethod]
        [DataRow("21337.0")]
        [DataRow("2.1337e4")]
        [DataRow("21337E0")]
        public void TestUNumbers_ThatAreWrittenAsFractionsAreRefused(string number)
        {
            XahauTransactionException error = Refusal(Payment($"\"NetworkID\":{number}"));

            Assert.AreEqual("NetworkID", error.Path);
            StringAssert.Contains(error.Message, number);
        }

        [TestMethod]
        public void TestUNetworkId_NobodyCanHideASecondOne()
        {
            string text = Payment().ToJsonString();
            JsonObject twice = JsonNode.Parse(text[..^1] + ",\"NetworkID\":21338}")!.AsObject();
            Assert.ThrowsExactly<XahauTransactionException>(() => Wallet.Sign(twice));
            JsonObject nested = JsonNode.Parse(
                text[..^1] + ",\"Memos\":[{\"Memo\":{\"MemoData\":\"00\",\"MemoData\":\"01\"}}]}")!.AsObject();
            Assert.ThrowsExactly<XahauTransactionException>(() => Wallet.Sign(nested));
            using JsonDocument document = JsonDocument.Parse("{\"Memo\":{\"MemoData\":\"00\",\"MemoData\":\"01\"}}");
            Dictionary<string, object> dictionary = WalletTransactions.Dictionary(Payment());
            dictionary["Memos"] = new object[] { document.RootElement };
            AssertPath("Memos[0].Memo.MemoData", () => Wallet.Sign(dictionary), "element");

            AssertRefused(Payment("\"networkID\":21338"), "networkID", "unknown");
        }

        [TestMethod]
        public void TestUNetworks_EachGetsItsOwnTransactions()
        {
            foreach (XahauNetwork network in new[] { XahauNetwork.Testnet, XahauNetwork.Custom(65000, isTest: true) })
            {
                XahauSignature signed = new XahauWallet(Sender, network).Sign(Payment($"\"NetworkID\":{network.Id}"));
                Assert.AreEqual(network.Id, XahauBinary.ReadTransaction(signed.Blob).NetworkId);
            }
        }

        [TestMethod]
        public void TestUTypes_ThatNobodySignsAreRefusedByNameAndByNumber()
        {
            foreach (XahauTransactionFormat type in XahauTransactionTable.Current.Types
                .Where(type => type.Category != XahauCategory.Signable))
            {
                AssertRefused(Tx(type.Name, string.Empty), "TransactionType", type.Name);
                AssertRefused(Tx("Payment", $"\"TransactionType\":{type.Code}"), "TransactionType", type.Name);
            }
            StringAssert.Contains(Refusal(Tx("AccountDelete", string.Empty)).Message, "DeletableAccounts");
            StringAssert.Contains(Refusal(Tx("SetManifest", string.Empty)).Message, "validator");
        }

        [TestMethod]
        [DataRow("\"Paiment\"")]
        [DataRow("\"payment\"")]
        [DataRow("\"0\"")]
        [DataRow("\"Invalid\"")]
        [DataRow("-1")]
        [DataRow("65535")]
        [DataRow("null")]
        [DataRow("{}")]
        public void TestUTypes_ThatDoNotExistAreRefused(string type)
            => AssertRefused(Tx("Payment", $"\"TransactionType\":{type}"), "TransactionType");

        [TestMethod]
        public void TestUTypes_ANumberOfASignableTypeIsItsName()
        {
            string expected = Wallet.Sign(Payment()).Blob;

            Assert.AreEqual(expected, Wallet.Sign(Payment("\"TransactionType\":0")).Blob);
            Dictionary<string, object> dictionary = WalletTransactions.Dictionary(Payment());
            dictionary["TransactionType"] = XahauTransactionType.Payment;
            Assert.AreEqual(expected, Wallet.Sign(dictionary).Blob);
            dictionary["TransactionType"] = XahauTransactionType.Unknown;
            AssertPath("TransactionType", () => Wallet.Sign(dictionary), "unknown");
        }

        [TestMethod]
        public void TestUTyped_TheClassAndItsJsonHaveToAgree()
        {
            TypedTransaction transaction = new(Payment(), XahauTransactionType.Remit);

            AssertPath("TransactionType", () => Wallet.Sign(transaction), "alone");
            AssertPath("TransactionType", () => Other.SignFor(transaction), "several");
        }

        [TestMethod]
        public void TestUResponses_CannotBeGivenToTheWallet()
        {
            foreach (Type type in typeof(XahauTransactionResponse).Assembly.GetTypes()
                .Where(type => typeof(XahauTransactionResponse).IsAssignableFrom(type)))
            {
                Assert.IsFalse(typeof(IXahauTransaction).IsAssignableFrom(type), type.Name);
                Assert.IsFalse(typeof(IReadOnlyDictionary<string, object>).IsAssignableFrom(type), type.Name);
            }
            Dictionary<string, object> dictionary = WalletTransactions.Dictionary(Payment());
            dictionary["Memos"] = new object[] { new Dictionary<string, object> { ["Memo"] = new Memo { MemoData = "00" } } };
            AssertPath("Memos[0].Memo", () => Wallet.Sign(dictionary), "a class for reading");
        }

        [TestMethod]
        [DataRow("\"EmitDetails\":{\"EmitGeneration\":1}", "EmitDetails", "hook")]
        [DataRow("\"FirstLedgerSequence\":5", "FirstLedgerSequence", "hook")]
        [DataRow("\"HookName\":\"6E616D65\"", "HookName", "NamedHooks")]
        [DataRow("\"Time\":\"0\"", "Time", "JsonTx")]
        [DataRow("\"JsonTxDelta\":\"00\"", "JsonTxDelta", "JsonTx")]
        [DataRow("\"CredentialIDs\":[]", "CredentialIDs", "Credentials")]
        [DataRow("\"hash\":\"00\"", "hash", "no such field")]
        [DataRow("\"DeliverMax\":\"1\"", "DeliverMax", "unknown")]
        [DataRow("\"TicketCount\":1", "TicketCount", "no such field")]
        [DataRow("\"Memos\":[{\"Memo\":{\"MemoData\":\"00\",\"MemoText\":\"00\"}}]", "Memos[0].Memo.MemoText", "unknown")]
        [DataRow("\"Memos\":[{\"Memo\":{\"MemoData\":\"00\",\"URI\":\"00\"}}]", "Memos[0].Memo.URI", "no such field")]
        [DataRow("\"Memos\":[{\"Memo\":{}},{\"Meno\":{}}]", "Memos[1].Meno", "Memo")]
        [DataRow("\"Memos\":[{\"Signer\":{}}]", "Memos[0].Signer", "Memo")]
        [DataRow("\"Memos\":[{}]", "Memos[0]", "Memo")]
        [DataRow("\"Memos\":{\"Memo\":{}}", "Memos", "list")]
        [DataRow("\"Memos\":[\"00\"]", "Memos[0]", "object")]
        [DataRow("\"Amount\":{\"currency\":\"USD\",\"issuer\":\"rHELPaqpMUJZvefad5vPxQvDDSVCPWu6uh\",\"value\":\"1\",\"x\":\"1\"}", "Amount.x", "no such member")]
        [DataRow("\"Paths\":[[{\"account\":\"rHELPaqpMUJZvefad5vPxQvDDSVCPWu6uh\",\"x\":1}]]", "Paths[0][0].x", "no such member")]
        [DataRow("\"Paths\":[]", "Paths", "default")]
        [DataRow("\"Fee\":null", "Fee", "needs")]
        [DataRow("\"Sequence\":null", "Sequence", "needs")]
        [DataRow("\"Account\":null", "Account", "needs")]
        [DataRow("\"Amount\":null", "Amount", "needs")]
        [DataRow("\"HookParameters\":[{\"HookParameter\":{\"HookParameterValue\":\"00\"}}]", "HookParameters[0].HookParameter.HookParameterName", "needs")]
        [DataRow("\"Flags\":1", "Flags", "0x00000001")]
        [DataRow("\"Flags\":1048576", "Flags", "0x00100000")]
        public void TestUFields_AreThoseOfTheTable(string fields, string path, string text)
            => AssertRefused(Payment(fields), path, text);

        [TestMethod]
        public void TestUFields_NullIsNotTheSameAsAbsent()
        {
            JsonObject json = Payment();
            json["SourceTag"] = null;
            Assert.AreEqual("SourceTag", Refusal(json).Path);

            Dictionary<string, object> dictionary = WalletTransactions.Dictionary(Payment());
            dictionary["SourceTag"] = null!;
            AssertPath("SourceTag", () => Wallet.Sign(dictionary), "dictionary");
        }

        [TestMethod]
        [DataRow("\"Amount\":1000000", "Amount")]
        [DataRow("\"Amount\":\"1.5\"", "Amount")]
        [DataRow("\"Amount\":\"1e6\"", "Amount")]
        [DataRow("\"Amount\":\"+5\"", "Amount")]
        [DataRow("\"Amount\":\"05\"", "Amount")]
        [DataRow("\"Amount\":\" 5\"", "Amount")]
        [DataRow("\"Amount\":\"\"", "Amount")]
        [DataRow("\"Amount\":\"100000000000000001\"", "Amount")]
        [DataRow("\"Amount\":{\"currency\":\"XAH\",\"issuer\":\"rHELPaqpMUJZvefad5vPxQvDDSVCPWu6uh\",\"value\":\"1\"}", "Amount")]
        [DataRow("\"Amount\":{\"currency\":\"USD\",\"issuer\":\"rHELPaqpMUJZvefad5vPxQvDDSVCPWu6uh\",\"value\":1}", "Amount.value")]
        [DataRow("\"Amount\":{\"currency\":\"USD\",\"value\":\"1\"}", "Amount.issuer")]
        [DataRow("\"Amount\":{\"currency\":\"USD\",\"issuer\":\"\",\"value\":\"1\"}", "Amount.issuer")]
        [DataRow("\"Amount\":{\"currency\":\"USD\",\"issuer\":\"rrrrrrrrrrrrrrrrrrrrrhoLvTp\",\"value\":\"1\"}", "Amount")]
        [DataRow("\"Amount\":{\"currency\":\"xah\",\"issuer\":\"rHELPaqpMUJZvefad5vPxQvDDSVCPWu6uh\",\"value\":\"1\"}", "Amount")]
        [DataRow("\"Amount\":{\"currency\":\"USD\",\"issuer\":\"rHELPaqpMUJZvefad5vPxQvDDSVCPWu6uh\",\"value\":\"12345678901234567\"}", "Amount")]
        [DataRow("\"Amount\":{\"mpt_issuance_id\":\"00\",\"value\":\"1\"}", "Amount")]
        [DataRow("\"Destination\":\"\"", "Destination")]
        [DataRow("\"Destination\":\"rHELPaqpMUJZvefad5vPxQvDDSVCPWu6uH\"", "Destination")]
        [DataRow("\"InvoiceID\":\"11\"", "InvoiceID")]
        [DataRow("\"InvoiceID\":\"0x11111111111111111111111111111111111111111111111111111111111111\"", "InvoiceID")]
        [DataRow("\"DestinationTag\":4294967296", "DestinationTag")]
        [DataRow("\"DestinationTag\":\"7\"", "DestinationTag")]
        [DataRow("\"DestinationTag\":-1", "DestinationTag")]
        [DataRow("\"Memos\":[{\"Memo\":{\"MemoData\":\"ABC\"}}]", "Memos[0].Memo.MemoData")]
        [DataRow("\"Memos\":[{\"Memo\":{\"MemoData\":\"note\"}}]", "Memos[0].Memo.MemoData")]
        [DataRow("\"Paths\":[[{}]]", "Paths[0][0]")]
        [DataRow("\"Paths\":[[{\"account\":\"rHELPaqpMUJZvefad5vPxQvDDSVCPWu6uh\",\"type\":48}]]", "Paths[0][0]")]
        [DataRow("\"Paths\":[[{\"account\":\"rHELPaqpMUJZvefad5vPxQvDDSVCPWu6uh\",\"currency\":\"USD\"}]]", "Paths[0][0]")]
        public void TestUValues_HaveTheFormOfTheNode(string fields, string path) => AssertRefused(Payment(fields), path);

        [TestMethod]
        public void TestUDictionary_RefusesValuesThatMayNotBeTheNumberMeant()
        {
            object[] refused = { 1000000d, 1000000f, 1000000m, (Half)1, new byte[] { 1 }, 'a', TimeSpan.Zero, new object() };
            foreach (object value in refused)
            {
                Dictionary<string, object> dictionary = WalletTransactions.Dictionary(Payment());
                dictionary["Amount"] = value;
                AssertPath("Amount", () => Wallet.Sign(dictionary), value.GetType().Name);

                dictionary["Amount"] = new Dictionary<string, object>
                {
                    ["currency"] = "USD", ["issuer"] = WalletTransactions.One, ["value"] = value,
                };
                AssertPath("Amount.value", () => Wallet.Sign(dictionary), value.GetType().Name);
            }

            // The same inside a JsonObject that a program built. A double without a fraction looks whole in its text.
            JsonObject json = Payment();
            json["DestinationTag"] = JsonValue.Create(7d);
            AssertPath("DestinationTag", () => Wallet.Sign(json), "double");
        }

        [TestMethod]
        public void TestUDictionary_TakesEveryIntegerAndTheValueTypes()
        {
            string expected = Wallet.Sign(Payment("\"DestinationTag\":7")).Blob;
            foreach (object tag in new object[] { (sbyte)7, (byte)7, (short)7, (ushort)7, 7, 7u, 7L, 7UL, JsonValue.Create(7) })
            {
                Dictionary<string, object> dictionary = WalletTransactions.Dictionary(Payment());
                dictionary["DestinationTag"] = tag;
                dictionary["Amount"] = XahauAmount.Native(1_000_000);
                Assert.AreEqual(expected, Wallet.Sign(dictionary).Blob, tag.GetType().Name);
            }

            string token = Wallet.Sign(Payment($"\"Amount\":{WalletTransactions.Token}")).Blob;
            Dictionary<string, object> typed = WalletTransactions.Dictionary(Payment());
            typed["Amount"] = XahauAmount.Issued("USD", WalletTransactions.One, "15e-1");
            Assert.AreEqual(token, Wallet.Sign(typed).Blob);
        }

        [TestMethod]
        public void TestUDictionary_ThatContainsItselfIsAnError()
        {
            Dictionary<string, object> dictionary = WalletTransactions.Dictionary(Payment());
            dictionary["Memos"] = new List<object> { dictionary };

            StringAssert.Contains(
                Assert.ThrowsExactly<XahauTransactionException>(() => Wallet.Sign(dictionary)).Message, "too deeply");
        }

        [TestMethod]
        public void TestUCopy_AChangeDuringSigningChangesNothing()
        {
            JsonObject transaction = Payment();
            string before = Wallet.Sign(transaction).Blob;
            LedgerKey key = LedgerKey.FromExternalSigner(Sender.PublicKey, message =>
            {
                transaction["Amount"] = "999";
                transaction["NetworkID"] = 21338;
                return Sender.Sign(message);
            });

            XahauSignature signed = new XahauWallet(key, XahauNetwork.Mainnet).Sign(transaction);

            Assert.AreEqual(before, signed.Blob);
            Assert.IsFalse(transaction.ContainsKey("TxnSignature"));
        }

        [TestMethod]
        public void TestUCurrency_OneIsWrittenAsFortyDigits()
        {
            const string no = "0000000000000000000000000000000000000001";
            const string fields = """
                "OracleDocumentID":1,"LastUpdateTime":1735000000,
                "PriceDataSeries":[{"PriceData":{"BaseAsset":"@","QuoteAsset":"USD"}}]
                """;

            JsonObject printed = Tx("OracleSet", fields.Replace("@", "1"));
            JsonObject written = Tx("OracleSet", fields.Replace("@", no));

            Assert.AreEqual(XahauBinary.Encode(written), XahauBinary.Encode(printed));
            Assert.AreEqual(Wallet.Sign(written).Blob, Wallet.Sign(printed).Blob);
        }

        [TestMethod]
        public void TestUXAddress_BecomesAnAddressAndATag()
        {
            string sender = XrplAddressCodec.ClassicAddressToXAddress(Sender.DerivedAddress, 5, isTest: false);
            string receiver = XrplAddressCodec.ClassicAddressToXAddress(WalletTransactions.One, uint.MaxValue, isTest: false);
            string issuer = XrplAddressCodec.ClassicAddressToXAddress(WalletTransactions.One, null, isTest: false);
            string token = WalletTransactions.Token.Replace(WalletTransactions.One, issuer);
            string expected = Wallet.Sign(Payment(
                $"\"SourceTag\":5,\"DestinationTag\":4294967295,\"Amount\":{WalletTransactions.Token}")).Blob;
            string fields = $"\"Account\":\"{sender}\",\"Destination\":\"{receiver}\",\"Amount\":{token}";

            Assert.AreEqual(expected, Wallet.Sign(Payment(fields)).Blob);
            // The tag beside the address says the same.
            Assert.AreEqual(expected, Wallet.Sign(Payment(fields + ",\"DestinationTag\":4294967295")).Blob);
        }

        [TestMethod]
        public void TestUXAddress_ContradictionsAreRefused()
        {
            string One(uint? tag, bool isTest = false)
                => XrplAddressCodec.ClassicAddressToXAddress(WalletTransactions.One, tag, isTest);

            AssertRefused(Payment($"\"Destination\":\"{One(1, isTest: true)}\""), "Destination", "test network");
            AssertRefused(
                Payment($"\"Destination\":\"{One(1)}\",\"NetworkID\":21338"), "Destination", "main network", XahauNetwork.Testnet);
            AssertRefused(Payment($"\"Destination\":\"{One(1)}\",\"DestinationTag\":2"), "DestinationTag", "says: 1");
            AssertRefused(Payment($"\"Destination\":\"{One(null)}\",\"DestinationTag\":2"), "DestinationTag", "no tag");
            AssertRefused(
                Tx("URITokenMint", $"\"URI\":\"61\",\"Amount\":\"1\",\"Destination\":\"{One(1)}\""), "Destination", "no field");
            AssertRefused(Tx("SetRegularKey", $"\"RegularKey\":\"{One(1)}\""), "RegularKey", "tag");
            AssertRefused(
                Payment($"\"Amount\":{WalletTransactions.Token.Replace(WalletTransactions.One, One(1))}"), "Amount.issuer", "tag");
        }

        [TestMethod]
        public void TestUAccount_IsTheOneTheWalletIsFor()
        {
            XahauWallet regular = new(Cosigner, XahauNetwork.Mainnet, Sender.DerivedAddress);
            Assert.AreEqual(Sender.DerivedAddress, regular.Account);
            Assert.AreEqual(Cosigner.PublicKey, regular.PublicKey);
            XahauTransactionResponse signed = XahauBinary.ReadTransaction(regular.Sign(Payment()).Blob);
            Assert.AreEqual(Sender.DerivedAddress, signed.Account);
            Assert.AreEqual(Cosigner.PublicKey, signed.SigningPubKey);

            AssertPath("Account", () => Other.Sign(Payment()), "another account");
            AssertPath("Account", () => Wallet.SignFor(Payment()), "its own account");
            AssertPath("Account", () => regular.SignFor(Payment()), "its own account, regular key");
        }

        [TestMethod]
        public void TestUSigned_IsNotSignedAgain()
        {
            JsonObject once = XahauBinary.DecodeTransaction(Wallet.Sign(Payment()).Blob, out _)!;
            JsonObject part = XahauBinary.DecodeTransaction(Other.SignFor(Payment()).Blob, out _)!;

            AssertRefused(once, "TxnSignature", "signed already");
            AssertRefused(part, "Signers", "signed already");
            AssertRefused(Payment("\"TxnSignature\":\"\""), "TxnSignature", "signed already");
            AssertRefused(Payment("\"Signers\":[]"), "Signers", "signed already");
        }

        [TestMethod]
        public void TestUSigningPubKey_MayBeGivenWhenItIsRight()
        {
            Assert.AreEqual(
                Wallet.Sign(Payment()).Blob, Wallet.Sign(Payment($"\"SigningPubKey\":\"{Sender.PublicKey}\"")).Blob);
            Assert.AreEqual(Other.SignFor(Payment()).Blob, Other.SignFor(Payment("\"SigningPubKey\":\"\"")).Blob);

            foreach (string fields in new[] { "\"SigningPubKey\":\"\"", $"\"SigningPubKey\":\"{Cosigner.PublicKey}\"" })
                AssertPath("SigningPubKey", () => Wallet.Sign(Payment(fields)), fields);
            AssertPath(
                "SigningPubKey", () => Other.SignFor(Payment($"\"SigningPubKey\":\"{Cosigner.PublicKey}\"")), "several");
        }

        [TestMethod]
        public void TestUKey_ThatDoesNotFitGivesNoSignature()
        {
            LedgerKey wrong = LedgerKey.FromExternalSigner(Sender.PublicKey, Cosigner.Sign);

            Assert.ThrowsExactly<InvalidOperationException>(() => new XahauWallet(wrong, XahauNetwork.Mainnet).Sign(Payment()));
        }

        [TestMethod]
        public void TestUKey_ThatIsDisposedSignsNoMore()
        {
            LedgerKey key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519");
            XahauWallet wallet = new(key, XahauNetwork.Mainnet);
            key.Dispose();

            Assert.ThrowsExactly<ObjectDisposedException>(() => wallet.Sign(Payment()));
        }

        [TestMethod]
        public void TestUConstructor_RequiresEverything()
        {
            Assert.ThrowsExactly<ArgumentNullException>(() => new XahauWallet(null!, XahauNetwork.Mainnet));
            Assert.ThrowsExactly<ArgumentNullException>(() => new XahauWallet(Sender, null!));
            ArgumentException error = Assert.ThrowsExactly<ArgumentException>(
                () => new XahauWallet(Sender, XahauNetwork.Mainnet, SignerSeed));
            Assert.IsFalse(error.Message.Contains(SignerSeed));
            Assert.ThrowsExactly<ArgumentNullException>(() => Wallet.Sign((JsonObject)null!));
            Assert.ThrowsExactly<ArgumentNullException>(() => Wallet.Sign((IXahauTransaction)null!));
            Assert.ThrowsExactly<ArgumentNullException>(() => Wallet.SignFor((Dictionary<string, object>)null!));
        }

        [TestMethod]
        public void TestUSecrets_AreShownNowhere()
        {
            Assert.AreEqual($"XahauWallet {Other.Account} on 21337 (Xahau mainnet)", Other.ToString());

            Assert.AreEqual(
                """{"Network":{"Id":21337,"IsTest":false},"Account":"@","PublicKey":"#"}"""
                    .Replace("@", Other.Account).Replace("#", Other.PublicKey),
                JsonSerializer.Serialize(Other));

            foreach (MemberInfo member in typeof(XahauWallet).GetMembers())
            {
                Type? given = (member as PropertyInfo)?.PropertyType ?? (member as MethodInfo)?.ReturnType;
                Assert.AreNotEqual(typeof(LedgerKey), given, member.Name);
            }
            Assert.IsNull(typeof(XahauWallet).GetCustomAttribute<DebuggerDisplayAttribute>());

            // Someone may put a secret into the wrong field.
            foreach (string field in new[]
            {
                "Destination", "SigningPubKey", "InvoiceID", "Amount", "DestinationTag", "Memos", "NetworkID", "Paths", "Flags",
            })
            {
                foreach ((string name, Func<XahauSignature> sign) in Ways(Payment($"\"{field}\":\"{SignerSeed}\""), Wallet, Other))
                {
                    XahauTransactionException error = Assert.ThrowsExactly<XahauTransactionException>(() => sign());
                    Assert.IsFalse(error.ToString().Contains(SignerSeed), $"{field}, {name}: {error}");
                }
            }
        }

        private static XahauWallet[] Signers(int count)
            => Enumerable.Range(1, count)
                .Select(i => new XahauWallet(
                    LedgerKey.FromEntropy(Enumerable.Repeat((byte)i, 16).ToArray(), i % 2 == 0 ? "ed25519" : "secp256k1"),
                    XahauNetwork.Mainnet))
                .ToArray();

        [TestMethod]
        public void TestUCombine_SortsTheSignersByTheBytesOfTheirAccounts()
        {
            // One of them signs with a regular key.
            XahauWallet[] signers = Signers(5)
                .Append(new XahauWallet(Cosigner, XahauNetwork.Mainnet, WalletTransactions.Two)).ToArray();
            string[] parts = signers.Select(signer => signer.SignFor(Payment()).Blob).ToArray();

            XahauSignature combined = XahauWallet.Combine(parts);

            string[] accounts = XahauBinary.DecodeTransaction(combined.Blob, out _)!["Signers"]!.AsArray()
                .Select(signer => signer!["Signer"]!["Account"]!.GetValue<string>()).ToArray();
            CollectionAssert.AreEquivalent(signers.Select(signer => signer.Account).ToArray(), accounts);
            string[] bytes = accounts.Select(account => Convert.ToHexString(XrplCodec.DecodeAccountID(account))).ToArray();
            CollectionAssert.AreEqual(bytes.Order(StringComparer.Ordinal).ToArray(), bytes);
            Assert.AreEqual(XahauBinary.TransactionHash(combined.Blob), combined.Hash);

            Assert.AreEqual(combined, XahauWallet.Combine(Enumerable.Reverse(parts.ToList()).ToArray()));
            // Parts that were combined before can be combined again.
            Assert.AreEqual(
                combined,
                XahauWallet.Combine(XahauWallet.Combine(parts[..2]).Blob, XahauWallet.Combine(parts[2..]).Blob));
        }

        [TestMethod]
        [DataRow("\"Fee\":\"13\"", "Fee")]
        [DataRow("\"Amount\":\"1000001\"", "Amount")]
        [DataRow("\"DestinationTag\":1", "DestinationTag")]
        [DataRow("\"Sequence\":8", "Sequence")]
        public void TestUCombine_RefusesPartsOfDifferentTransactions(string fields, string path)
        {
            XahauWallet[] signers = Signers(2);

            AssertPath(
                path,
                () => XahauWallet.Combine(signers[0].SignFor(Payment()).Blob, signers[1].SignFor(Payment(fields)).Blob),
                fields);
        }

        [TestMethod]
        public void TestUCombine_RefusesPartsThatAreNoGoodSignature()
        {
            XahauWallet[] signers = Signers(33);
            string[] all = signers.Select(signer => signer.SignFor(Payment()).Blob).ToArray();
            string part = all[0];

            AssertPath("Signers", () => XahauWallet.Combine(part, part), "twice");
            AssertPath("Signers", () => XahauWallet.Combine(all), "33 signers");
            Assert.IsNotNull(XahauWallet.Combine(all[..32]));
            AssertPath("TxnSignature", () => XahauWallet.Combine(Wallet.Sign(Payment()).Blob), "single");

            JsonObject changed = XahauBinary.DecodeTransaction(part, out _)!;
            changed["Amount"] = "5";
            AssertPath("Signers", () => XahauWallet.Combine(XahauBinary.Encode(changed)), "changed");

            JsonObject own = XahauBinary.DecodeTransaction(part, out _)!;
            own["Signers"]![0]!["Signer"]!["Account"] = Sender.DerivedAddress;
            AssertPath("Signers", () => XahauWallet.Combine(XahauBinary.Encode(own)), "own");

            JsonObject none = XahauBinary.DecodeTransaction(part, out _)!;
            none.Remove("Signers");
            AssertPath("Signers", () => XahauWallet.Combine(XahauBinary.Encode(none)), "none");

            JsonObject noNetwork = XahauBinary.DecodeTransaction(part, out _)!;
            noNetwork.Remove("NetworkID");
            AssertPath("NetworkID", () => XahauWallet.Combine(XahauBinary.Encode(noNetwork)), "no network");

            foreach (string bad in new[] { string.Empty, "zz", part[..^2], part + "00" })
                Assert.ThrowsExactly<XahauTransactionException>(() => XahauWallet.Combine(bad), bad);
            Assert.ThrowsExactly<ArgumentException>(() => XahauWallet.Combine());
            Assert.ThrowsExactly<ArgumentNullException>(() => XahauWallet.Combine(null!));
            Assert.ThrowsExactly<ArgumentNullException>(() => XahauWallet.Combine(part, null!));
        }

        [TestMethod]
        public void TestUWallet_CanBeUsedByManyThreads()
        {
            string expected = Wallet.Sign(Payment()).Blob;

            string[] blobs = Enumerable.Range(0, 200).AsParallel().Select(_ => Wallet.Sign(Payment()).Blob).ToArray();

            Assert.IsTrue(blobs.All(blob => blob == expected));
        }

        [TestMethod]
        public void TestUCulture_ChangesNothing()
        {
            string expected = Wallet.Sign(WalletTransactions.Valid("Payment", Sender.DerivedAddress)).Blob;
            CultureInfo before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
                Assert.AreEqual(expected, Wallet.Sign(WalletTransactions.Valid("Payment", Sender.DerivedAddress)).Blob);
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        private static XahauTransactionException Refusal(JsonObject transaction)
            => Assert.ThrowsExactly<XahauTransactionException>(() => Wallet.Sign(transaction));

        private static void AssertPath(string path, Func<XahauSignature> sign, string what)
        {
            XahauTransactionException error = Assert.ThrowsExactly<XahauTransactionException>(() => sign(), what);
            Assert.AreEqual(path, error.Path, $"{what}: {error.Message}");
        }
    }
}
