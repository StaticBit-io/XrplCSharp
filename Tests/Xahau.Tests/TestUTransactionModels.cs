using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Json;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Utils;

namespace Xahau.Tests
{
    /// <summary>Which transaction types have a class, and that every class reads and writes what the network has.</summary>
    [TestClass]
    public class TestUTransactionModels
    {
        /// <summary>
        /// The types that are read as unknown. The change that adds a class removes the type here. In the end only those
        /// stay whose amendment is not enabled (design, section 7).
        /// </summary>
        private const string ReadAsUnknown =
            """
            Payment EscrowCreate EscrowFinish AccountSet EscrowCancel SetRegularKey OfferCreate OfferCancel TicketCreate
            SignerListSet PaymentChannelCreate PaymentChannelFund PaymentChannelClaim CheckCreate CheckCash CheckCancel
            DepositPreauth TrustSet AccountDelete SetHook Clawback
            URITokenMint URITokenBurn URITokenBuy URITokenCreateSellOffer URITokenCancelSellOffer
            OracleSet OracleDelete
            Entropy SetManifest Cron CronSet SetRemarks Remit GenesisMint Import ClaimReward Invoke
            EnableAmendment SetFee UNLModify EmitFailure UNLReport
            NFTokenMint NFTokenBurn NFTokenCreateOffer NFTokenCancelOffer NFTokenAcceptOffer NFTokenModify
            AMMClawback AMMCreate AMMDeposit AMMWithdraw AMMVote AMMBid AMMDelete
            XChainCreateClaimID XChainCommit XChainClaim XChainAccountCreateCommit XChainAddClaimAttestation
            XChainAddAccountCreateAttestation XChainModifyBridge XChainCreateBridge
            DIDSet DIDDelete LedgerStateFix
            MPTokenIssuanceCreate MPTokenIssuanceDestroy MPTokenIssuanceSet MPTokenAuthorize
            CredentialCreate CredentialAccept CredentialDelete PermissionedDomainSet PermissionedDomainDelete
            """;

        private static Dictionary<string, int> Defined()
            => JsonNode.Parse(XahauProtocol.DefinitionsJson)!["TRANSACTION_TYPES"]!.AsObject()
                .Where(type => type.Key != "Invalid")
                .ToDictionary(type => type.Key, type => type.Value!.GetValue<int>());

        [TestMethod]
        public void TestUTypes_AreThoseOfTheDefinitions()
        {
            Dictionary<string, int> listed = Enum.GetValues<XahauTransactionType>()
                .Where(type => type != XahauTransactionType.Unknown)
                .ToDictionary(type => type.ToString(), type => (int)type);

            CollectionAssert.AreEquivalent(Defined().ToList(), listed.ToList());
        }

        [TestMethod]
        public void TestUTypes_EachHasAClassOrIsListedAsUnknown()
        {
            List<string> unknown = ReadAsUnknown.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
            List<string> withClass = TransactionModels.All.Keys.Select(type => type.ToString()).ToList();

            CollectionAssert.AreEquivalent(
                Defined().Keys.ToList(),
                unknown.Concat(withClass).ToList(),
                "Neither with a class nor listed: " + string.Join(", ", Defined().Keys.Except(unknown).Except(withClass))
                    + "; both: " + string.Join(", ", unknown.Intersect(withClass)));
        }

        [TestMethod]
        public void TestUClasses_AreAllRegistered()
        {
            List<Type> classes = typeof(XahauTransactionResponse).Assembly.GetTypes()
                .Where(type => type.IsSubclassOf(typeof(XahauTransactionResponse)) && !type.IsAbstract)
                .Where(type => type != typeof(XahauTransactionUnknown))
                .ToList();

            CollectionAssert.AreEquivalent(
                classes, TransactionModels.All.Values.ToList(), "A class needs its line in TransactionModels.");
        }

        [TestMethod]
        public void TestUClasses_AreNamedAfterTheirTypeAndHaveAContract()
        {
            foreach ((XahauTransactionType type, Type model) in TransactionModels.All)
            {
                Assert.AreEqual($"{type}Response", model.Name);
                // The serializer finds two properties for one name, or a converter for another type, only now.
                Assert.IsNotNull(XahauJsonOptions.Default.GetTypeInfo(model));
            }
        }

        /// <summary>A class gets this test with its registration: it has no part for single types.</summary>
        [TestMethod]
        public void TestUVectors_ReadIntoTheirClassAndWriteBack()
        {
            foreach (NetworkVector vector in NetworkVectors.Transactions)
            {
                List<string> unknownMembers = new();
                XahauTransactionResponse transaction = JsonSerializer.Deserialize<XahauTransactionResponse>(
                    vector.Json, XahauJsonOptions.CreateStrict(unknownMembers))!;

                XahauTransactionType type = Enum.Parse<XahauTransactionType>(vector.Type);
                bool hasClass = TransactionModels.All.TryGetValue(type, out Type? model);
                Assert.AreEqual(type, transaction.TransactionType, vector.ToString());
                Assert.AreEqual(hasClass ? model : typeof(XahauTransactionUnknown), transaction.GetType(), vector.ToString());
                Assert.AreEqual(
                    hasClass ? "" : $"TransactionType={vector.Type}", string.Join(", ", unknownMembers), vector.ToString());
                Assert.IsNull((transaction as XahauTransactionUnknown)?.DecodeError, vector.ToString());

                string written = JsonSerializer.Serialize(transaction, XahauJsonOptions.Default);
                NetworkVectors.AssertSameFields(vector.Json, written, vector.ToString());
                if (hasClass)
                    Assert.AreEqual(vector.Blob, XahauBinary.Encode(transaction), vector.ToString());
            }
        }
    }
}
