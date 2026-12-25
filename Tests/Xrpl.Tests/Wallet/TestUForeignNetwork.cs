#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec;
using Xrpl.Client.Exceptions;
using Xrpl.Client.Json;
using Xrpl.Keypairs;
using Xrpl.Models.Common;
using Xrpl.Models.Transactions;
using Xrpl.Wallet;

namespace Xrpl.Tests.Wallet.Tests
{
    /// <summary>
    /// Everything in the library that makes or assembles a signature refuses a transaction with a network id of Xahau.
    /// </summary>
    [TestClass]
    public class TestUForeignNetwork
    {
        private const uint MainNetwork = 21337;
        private const uint TestNetwork = 21338;

        private static readonly XrplWallet Submitter = XrplWallet.FromSeed("sEdVJXQmtqNy1pp8uMqsqgxMGL9QdzP");
        private static readonly XrplWallet Other = XrplWallet.FromSeed("sEdTTqBarUA64vciRMqd1KwpBguQuXJ");

        private static JsonObject Payment(uint? networkId)
        {
            JsonObject tx = new JsonObject
            {
                ["TransactionType"] = "Payment",
                ["Account"] = Submitter.ClassicAddress,
                ["Destination"] = Other.ClassicAddress,
                ["Amount"] = "1000000",
                ["Sequence"] = 5u,
                ["Fee"] = "12",
            };
            if (networkId is uint id)
                tx["NetworkID"] = id;
            return tx;
        }

        private static JsonObject Sponsored(uint? networkId)
        {
            JsonObject tx = Payment(networkId);
            tx["Sponsor"] = Other.ClassicAddress;
            tx["SponsorFlags"] = 1u;
            tx["SigningPubKey"] = Submitter.PublicKey;
            return tx;
        }

        /// <summary>A sponsored payment that carries both signatures. They are not valid, and nothing here asks.</summary>
        private static string SponsoredBlob(uint? networkId)
        {
            JsonObject tx = Sponsored(networkId);
            tx["TxnSignature"] = "00";
            tx["SponsorSignature"] = new JsonObject { ["SigningPubKey"] = Other.PublicKey, ["TxnSignature"] = "00" };
            return XrplBinaryCodec.Encode(tx);
        }

        private static JsonObject LoanSet(uint? networkId)
        {
            JsonObject tx = Payment(networkId);
            tx.Remove("Destination");
            tx.Remove("Amount");
            tx["TransactionType"] = "LoanSet";
            tx["LoanBrokerID"] = new string('A', 64);
            tx["PrincipalRequested"] = "1000";
            tx["Counterparty"] = Other.ClassicAddress;
            tx["SigningPubKey"] = Submitter.PublicKey;
            return tx;
        }

        private static JsonObject MultiSigned(uint? networkId)
        {
            JsonObject tx = Payment(networkId);
            tx["SigningPubKey"] = "";
            // Made without the wallet, which would refuse it. The composer verifies it.
            string signature = XrplKeypairs.Sign(
                global::Xrpl.AddressCodec.Utils.FromHex(XrplBinaryCodec.EncodeForMultiSigning(tx, Other.ClassicAddress)), Other.PrivateKey);
            tx["Signers"] = new JsonArray(new JsonObject
            {
                ["Signer"] = new JsonObject
                {
                    ["Account"] = Other.ClassicAddress,
                    ["SigningPubKey"] = Other.PublicKey,
                    ["TxnSignature"] = signature,
                },
            });
            return tx;
        }

        private static JsonObject Batch(uint? outerId, uint? innerId)
        {
            JsonArray inners = new JsonArray();
            foreach (XrplWallet owner in new[] { Submitter, Other })
            {
                JsonObject inner = Payment(owner == Other ? innerId : null);
                inner["Account"] = owner.ClassicAddress;
                inner["Destination"] = (owner == Other ? Submitter : Other).ClassicAddress;
                inner["Flags"] = 0x40000000u;
                inner["Fee"] = "0";
                inner["SigningPubKey"] = "";
                inners.Add(new JsonObject { ["RawTransaction"] = inner });
            }

            JsonObject tx = new JsonObject
            {
                ["TransactionType"] = "Batch",
                ["Account"] = Submitter.ClassicAddress,
                ["Flags"] = 0x00010000u,
                ["Fee"] = "100",
                ["Sequence"] = 5u,
                ["SigningPubKey"] = "",
                ["RawTransactions"] = inners,
            };
            if (outerId is uint id)
                tx["NetworkID"] = id;
            return tx;
        }

        private static Dictionary<string, object> Dict(JsonObject tx) =>
            JsonSerializer.Deserialize<Dictionary<string, object>>(tx.ToJsonString(), XrplJsonOptions.Default)!;

        private static Payment Typed(uint? networkId) => new Payment
        {
            Account = Submitter.ClassicAddress,
            Destination = Other.ClassicAddress,
            Amount = new Currency { CurrencyCode = "XRP", Value = "1000000" },
            Sequence = 5,
            Fee = new Currency { CurrencyCode = "XRP", Value = "12" },
            NetworkID = networkId,
        };

        private static XrplSigningKey Key() => XrplSigningKey.FromEntropy(new byte[16]);

        /// <summary>Every way to a signature, by name, for a transaction with the given id.</summary>
        private static Dictionary<string, Action<uint?>> Ways() => new Dictionary<string, Action<uint?>>(StringComparer.Ordinal)
        {
            ["Sign dictionary"] = id => Submitter.Sign(Dict(Payment(id))),
            ["Sign dictionary, multisign"] = id => Submitter.Sign(Dict(Payment(id)), multisign: true),
            ["Sign dictionary, role"] = id => Submitter.Sign(Dict(Payment(id)), false, null, SignatureRole.Transaction),
            ["Sign dictionary, role, multisign"] = id => Submitter.Sign(Dict(Payment(id)), true, null, SignatureRole.Transaction),
            ["Sign typed"] = id => Submitter.Sign(Typed(id)),
            ["Sign typed, role"] = id => Submitter.Sign(Typed(id), false, null, SignatureRole.Transaction),
            ["Sign as sponsor by routing"] = id => Other.Sign(Dict(Sponsored(id))),
            ["SignAsSponsor"] = id => Other.SignAsSponsor(Dict(Sponsored(id))),
            ["SignAsLoanCounterparty"] = id => Other.SignAsLoanCounterparty(Dict(LoanSet(id))),
            ["SignAsBatchPart"] = id => Other.SignAsBatchPart(Dict(Batch(id, null)), false, null),
            ["SignAsBatchPart, id in an inner transaction"] = id => Other.SignAsBatchPart(Dict(Batch(null, id)), false, null),
            ["Sign batch, id in an inner transaction"] = id => Submitter.Sign(Dict(Batch(null, id))),
            ["ComputeSignature"] = id => Submitter.ComputeSignature(Dict(Payment(id)), Submitter.PrivateKey),
            ["XrplSigningKey.Sign dictionary"] = id =>
            {
                using XrplSigningKey key = Key();
                key.Sign(Dict(Payment(id)));
            },
            ["XrplSigningKey.Sign typed, role"] = id =>
            {
                using XrplSigningKey key = Key();
                key.Sign(Typed(id), false, null, SignatureRole.Transaction);
            },
            ["SponsorSigningHelper.SignSponsored"] = id => SponsorSigningHelper.SignSponsored(Sponsored(id), Submitter, Other),
            ["SponsorSigningHelper.SubmitterSign"] = id => SponsorSigningHelper.SubmitterSign(SponsoredBlob(id), Submitter),
            ["SponsorSigningHelper.CombineSponsorSignatures"] = id =>
                SponsorSigningHelper.CombineSponsorSignatures(SponsoredBlob(id), SponsoredBlob(id)),
            ["LoanSigningHelper.SignLoanSet"] = id => LoanSigningHelper.SignLoanSet(LoanSet(id), Submitter, Other),
            ["SignatureComposer.ComposeSignatures"] = id =>
                SignatureComposer.ComposeSignatures(new[] { XrplBinaryCodec.Encode(MultiSigned(id)) }, null, null),
            ["Signer.Multisign blobs"] = id => Signer.Multisign(new[] { XrplBinaryCodec.Encode(MultiSigned(id)) }),
            ["Signer.Multisign dictionaries"] = id => Signer.Multisign(new[] { Dict(MultiSigned(id)) }),
            ["CombineBatchSigners, one blob"] = id => XrplWallet.CombineBatchSigners(XrplBinaryCodec.Encode(Batch(id, null))),
            ["CombineBatchSigners, id in an inner transaction"] = id =>
            {
                string blob = XrplBinaryCodec.Encode(Batch(null, id));
                XrplWallet.CombineBatchSigners(blob, blob);
            },
        };

        private static List<string> NotRefused(uint networkId)
        {
            List<string> wrong = new List<string>();
            foreach ((string name, Action<uint?> sign) in Ways())
            {
                try
                {
                    sign(networkId);
                    wrong.Add($"{name}: no exception");
                }
                catch (ForeignNetworkException refused) when (refused.NetworkId == networkId)
                {
                }
                catch (Exception other)
                {
                    wrong.Add($"{name}: {other.GetType().Name}: {other.Message}");
                }
            }

            return wrong;
        }

        [TestMethod]
        [DataRow(MainNetwork)]
        [DataRow(TestNetwork)]
        public void TestUEveryWayToASignature_IsRefusedForXahau(uint networkId)
        {
            List<string> wrong = NotRefused(networkId);

            Assert.IsEmpty(wrong, string.Join(Environment.NewLine, wrong));
        }

        /// <summary>Without this, a way that fails for some other reason would count as covered.</summary>
        [TestMethod]
        public void TestUTheSameWays_NeverSayForeignForOtherNetworks()
        {
            List<string> wrong = new List<string>();
            foreach (uint? id in new uint?[] { null, 0, 1, 1025, 21336, 21339, uint.MaxValue })
            {
                foreach ((string name, Action<uint?> sign) in Ways())
                {
                    try
                    {
                        sign(id);
                    }
                    catch (Exception error)
                    {
                        wrong.Add($"{name}, {id?.ToString() ?? "no id"}: {error.GetType().Name}: {error.Message}");
                    }
                }
            }

            Assert.IsEmpty(wrong, string.Join(Environment.NewLine, wrong));
        }

        /// <summary>The id counts in every form the codec would write it from.</summary>
        [TestMethod]
        public void TestUNetworkId_IsReadInEveryForm()
        {
            object[] forms =
            {
                21337u, 21337, 21337L, 21337UL, (ushort)21337, 21337m, 21337d, "21337",
                JsonDocument.Parse("21337").RootElement, JsonDocument.Parse("\"21337\"").RootElement,
                JsonDocument.Parse("21337.0").RootElement, JsonValue.Create(21337), JsonNode.Parse("21337")!,
            };
            foreach (object form in forms)
            {
                Dictionary<string, object> tx = Dict(Payment(null));
                tx["NetworkID"] = form;

                Assert.ThrowsExactly<ForeignNetworkException>(() => Submitter.Sign(tx), $"{form.GetType().Name} {form}");
            }
        }

        [TestMethod]
        public void TestUMessage_NamesTheNetworkThePackageAndWhatToDo()
        {
            ForeignNetworkException refused =
                Assert.ThrowsExactly<ForeignNetworkException>(() => Submitter.Sign(Dict(Payment(MainNetwork))));

            StringAssert.Contains(refused.Message, "21337");
            StringAssert.Contains(refused.Message, "NuGet package Xahau");
            StringAssert.Contains(refused.Message, "XahauWallet");
            StringAssert.Contains(refused.Message, "XahauClient");
            Assert.IsInstanceOfType<XrplException>(refused);
        }

        /// <summary>The id of Xahau in a field that is not the network id means nothing.</summary>
        [TestMethod]
        public void TestUOtherFieldsWithTheNumber_AreNoNetwork()
        {
            Dictionary<string, object> tx = Dict(Payment(null));
            tx["OperationLimit"] = MainNetwork;
            tx["SourceTag"] = MainNetwork;
            tx["DestinationTag"] = TestNetwork;

            string blob = Submitter.Sign(tx).TxBlob;

            Assert.AreEqual(MainNetwork, XrplBinaryCodec.Decode(blob).AsObject()["SourceTag"]!.GetValue<uint>());
        }
    }
}
