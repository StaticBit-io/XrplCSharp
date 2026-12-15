using System.Collections.Generic;
using System.Text.Json;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Client.Exceptions;
using Xrpl.Models.Methods;
using Xrpl.Models.Transactions;

namespace XrplTests.Xrpl.Models
{
    /// <summary>
    /// rippled 3.5.0 preflight rejections of a zero 256-bit id and the LedgerStateFix field rules.
    /// </summary>
    [TestClass]
    public class TestUZeroIdAndFormats
    {
        private const string Zero = "0000000000000000000000000000000000000000000000000000000000000000";
        private const string NonZero = "C1AE6DDDEEC05CF2978C0BAD6FE302948E9533691DC749DCDD3B9E5992CA6198";
        private const string Account = "rf1BiGeXwwQoi8Z2ueFYTEXSwuJYfV2Jpn";
        private const string Other = "rfkE1aSy9G8Upk4JssnwBxhEv5p4mn2KTy";

        private static Dictionary<string, object> Payment(string domainId) => new()
        {
            { "TransactionType", "Payment" },
            { "Account", Account },
            { "Amount", "1234" },
            { "Destination", Other },
            { "DomainID", domainId },
        };

        [TestMethod]
        public void Payment_ZeroDomainId_Throws()
        {
            Helper.ThrowsException<ValidationException>(() => Validation.ValidatePayment(Payment(Zero)), "PaymentTransaction: DomainID must not be zero");
        }

        [TestMethod]
        public void Payment_NonZeroDomainId_Valid()
        {
            Validation.ValidatePayment(Payment(NonZero));
        }

        private static Dictionary<string, object> OfferCreate(string domainId) => new()
        {
            { "TransactionType", "OfferCreate" },
            { "Account", Account },
            { "TakerGets", "1000000" },
            { "TakerPays", new Dictionary<string, object> { { "currency", "USD" }, { "issuer", Other }, { "value", "10" } } },
            { "DomainID", domainId },
        };

        [TestMethod]
        public void OfferCreate_ZeroDomainId_Throws()
        {
            Helper.ThrowsException<ValidationException>(() => Validation.ValidateOfferCreate(OfferCreate(Zero)), "OfferCreate: DomainID must not be zero");
        }

        [TestMethod]
        public void OfferCreate_NonZeroDomainId_Valid()
        {
            Validation.ValidateOfferCreate(OfferCreate(NonZero));
        }

        private static Dictionary<string, object> NFTokenCancelOffer(params object[] offers) => new()
        {
            { "TransactionType", "NFTokenCancelOffer" },
            { "Account", Account },
            { "NFTokenOffers", new List<object>(offers) },
        };

        [TestMethod]
        public void NFTokenCancelOffer_ZeroOfferId_Throws()
        {
            Helper.ThrowsException<ValidationException>(
                () => Validation.ValidateNFTokenCancelOffer(NFTokenCancelOffer(NonZero, Zero)),
                "NFTokenCancelOffer: NFTokenOffers must not contain a zero offer id");
        }

        [TestMethod]
        public void NFTokenCancelOffer_NonZeroOfferIds_Valid()
        {
            Validation.ValidateNFTokenCancelOffer(NFTokenCancelOffer(NonZero));
        }

        private static Dictionary<string, object> ChannelClaim(string channel) => new()
        {
            { "TransactionType", "PaymentChannelClaim" },
            { "Account", Account },
            { "Channel", channel },
        };

        [TestMethod]
        public void PaymentChannelClaim_ZeroChannel_Throws()
        {
            Helper.ThrowsException<ValidationException>(() => Validation.ValidatePaymentChannelClaim(ChannelClaim(Zero)), "PaymentChannelClaim: Channel must not be zero");
        }

        [TestMethod]
        public void PaymentChannelClaim_NonZeroChannel_Valid()
        {
            Validation.ValidatePaymentChannelClaim(ChannelClaim(NonZero));
        }

        private static Dictionary<string, object> ChannelFund(string channel) => new()
        {
            { "TransactionType", "PaymentChannelFund" },
            { "Account", Account },
            { "Amount", "200000" },
            { "Channel", channel },
        };

        [TestMethod]
        public void PaymentChannelFund_ZeroChannel_Throws()
        {
            Helper.ThrowsException<ValidationException>(() => Validation.ValidatePaymentChannelFund(ChannelFund(Zero)), "PaymentChannelFund: Channel must not be zero");
        }

        [TestMethod]
        public void PaymentChannelFund_NonZeroChannel_Valid()
        {
            Validation.ValidatePaymentChannelFund(ChannelFund(NonZero));
        }

        [TestMethod]
        public void CheckCash_ZeroCheckId_Throws()
        {
            Dictionary<string, object> tx = new() { { "TransactionType", "CheckCash" }, { "Account", Account }, { "Amount", "100" }, { "CheckID", Zero } };
            Helper.ThrowsException<ValidationException>(() => Validation.ValidateCheckCash(tx), "CheckCash: CheckID must not be zero");
            tx["CheckID"] = NonZero;
            Validation.ValidateCheckCash(tx);
        }

        [TestMethod]
        public void CheckCancel_ZeroCheckId_Throws()
        {
            Dictionary<string, object> tx = new() { { "TransactionType", "CheckCancel" }, { "Account", Account }, { "CheckID", Zero } };
            Helper.ThrowsException<ValidationException>(() => Validation.ValidateCheckCancel(tx), "CheckCancel: CheckID must not be zero");
            tx["CheckID"] = NonZero;
            Validation.ValidateCheckCancel(tx);
        }

        private static Dictionary<string, object> StateFix(params (string Key, object Value)[] fields)
        {
            Dictionary<string, object> tx = new() { { "TransactionType", "LedgerStateFix" }, { "Account", Account } };
            foreach ((string key, object value) in fields)
                tx[key] = value;
            return tx;
        }

        [TestMethod]
        public void LedgerStateFix_NFTokenPageLink_RequiresOwner()
        {
            Validation.ValidateLedgerStateFix(StateFix(("LedgerFixType", (ushort)1), ("Owner", Other)));
            Helper.ThrowsException<ValidationException>(
                () => Validation.ValidateLedgerStateFix(StateFix(("LedgerFixType", (ushort)1))),
                "LedgerStateFix: missing field Owner for LedgerFixType 1");
        }

        [TestMethod]
        public void LedgerStateFix_BookExchangeRate_RequiresBookDirectory()
        {
            Validation.ValidateLedgerStateFix(StateFix(("LedgerFixType", (ushort)2), ("BookDirectory", NonZero)));
            Helper.ThrowsException<ValidationException>(
                () => Validation.ValidateLedgerStateFix(StateFix(("LedgerFixType", (ushort)2))),
                "LedgerStateFix: missing field BookDirectory for LedgerFixType 2");
            Helper.ThrowsException<ValidationException>(
                () => Validation.ValidateLedgerStateFix(StateFix(("LedgerFixType", (ushort)2), ("BookDirectory", Zero))),
                "LedgerStateFix: BookDirectory must not be zero");
        }

        [TestMethod]
        public void LedgerStateFix_ForeignFixField_Throws()
        {
            Helper.ThrowsException<ValidationException>(
                () => Validation.ValidateLedgerStateFix(StateFix(("LedgerFixType", (ushort)1), ("Owner", Other), ("BookDirectory", NonZero))),
                "LedgerStateFix: BookDirectory must not be set for LedgerFixType 1");
            Helper.ThrowsException<ValidationException>(
                () => Validation.ValidateLedgerStateFix(StateFix(("LedgerFixType", (ushort)2), ("BookDirectory", NonZero), ("Owner", Other))),
                "LedgerStateFix: Owner must not be set for LedgerFixType 2");
        }

        [TestMethod]
        public void LedgerStateFix_UnknownFixType_Throws()
        {
            Helper.ThrowsException<ValidationException>(
                () => Validation.ValidateLedgerStateFix(StateFix(("LedgerFixType", (ushort)3), ("Owner", Other))),
                "LedgerStateFix: invalid LedgerFixType 3");
        }

        private const string DefinitionsJson = """
        {
          "TRANSACTION_FORMATS": {
            "common": [ { "name": "Account", "optionality": 0 }, { "name": "Memos", "optionality": 1 } ],
            "Payment": [ { "name": "Destination", "optionality": 0 }, { "name": "DomainID", "optionality": 1 } ]
          },
          "LEDGER_ENTRY_FORMATS": {
            "common": [ { "name": "LedgerIndex", "optionality": 1 } ],
            "AccountRoot": [ { "name": "Account", "optionality": 0 }, { "name": "Domain", "optionality": 1 } ]
          },
          "TRANSACTION_FLAGS": { "Payment": { "tfPartialPayment": 131072, "tfLimitQuality": 262144 }, "universal": { "tfFullyCanonicalSig": 2147483648 } },
          "LEDGER_ENTRY_FLAGS": { "AccountRoot": { "lsfPasswordSpent": 65536 } },
          "ACCOUNT_SET_FLAGS": { "asfRequireDest": 1, "asfAuthorizedNFTokenMinter": 10 },
          "hash": "ABCD"
        }
        """;

        [TestMethod]
        public void ServerDefinitions_NewSections_Deserialize()
        {
            ServerDefinitionsResponse defs = JsonSerializer.Deserialize<ServerDefinitionsResponse>(DefinitionsJson);

            Assert.AreEqual(2, defs.TransactionFormats["common"].Count);
            Assert.AreEqual("Account", defs.TransactionFormats["common"][0].Name);
            Assert.AreEqual(ServerDefinitionsOptionality.Required, defs.TransactionFormats["common"][0].Optionality);
            Assert.AreEqual(ServerDefinitionsOptionality.Optional, defs.TransactionFormats["Payment"][1].Optionality);
            Assert.AreEqual("Domain", defs.LedgerEntryFormats["AccountRoot"][1].Name);
            Assert.AreEqual(131072u, defs.TransactionFlags["Payment"]["tfPartialPayment"]);
            Assert.AreEqual(2147483648u, defs.TransactionFlags["universal"]["tfFullyCanonicalSig"]);
            Assert.AreEqual(65536u, defs.LedgerEntryFlags["AccountRoot"]["lsfPasswordSpent"]);
            Assert.AreEqual(10u, defs.AccountSetFlags["asfAuthorizedNFTokenMinter"]);
            Assert.AreEqual("ABCD", defs.Hash);
        }

        [TestMethod]
        public void ServerDefinitions_OlderNode_LeavesNewSectionsNull()
        {
            ServerDefinitionsResponse defs = JsonSerializer.Deserialize<ServerDefinitionsResponse>("{\"hash\":\"AB\"}");

            Assert.IsNull(defs.TransactionFormats);
            Assert.IsNull(defs.AccountSetFlags);
        }
    }
}
