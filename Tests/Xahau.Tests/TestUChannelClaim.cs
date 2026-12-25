using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Wallet;

using Xrpl.BinaryCodec;
using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary>Claims on payment channels, and the classes for channels.</summary>
    [TestClass]
    public class TestUChannelClaim
    {
        private const string Channel = "5DB01B7FFED6B67E6B0414DED11E051D2EE2B7619CE0EAA6286D67A3A4D5BDB3";
        private const string OtherChannel = "1111111111111111111111111111111111111111111111111111111111111111";
        private const string Issuer = WalletTransactions.Genesis;
        private const string OtherIssuer = WalletTransactions.One;

        // The bytes below are written after serializePayChanAuthorization, include/xrpl/protocol/PayChan.h of the node, and not
        // with the codec of this library. "CLM\0" is HashPrefix::paymentChannelClaim; the id of the channel follows.
        private const string Prefix = "434C4D00" + Channel;

        // USD as a currency of 20 bytes, and the 20 bytes of rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh.
        private const string UsdOfIssuer =
            "0000000000000000000000005553440000000000" + "B5F762798A53D543A014CAF8B297CFF8F2F937E8";

        // XAH: the drops as 8 bytes, without the bits that an amount in a transaction has.
        private const string XahBytes = Prefix + "00000000000F4240";

        // A token: mantissa | (exponent + 512 + 256 + 97) << 54, then the currency and the issuer.
        // 10 = 1000000000000000e-14.
        private const string WholeBytes = Prefix + "D4C38D7EA4C68000" + UsdOfIssuer;

        // 12.34 = 1234000000000000e-14.
        private const string FractionBytes = Prefix + "D4C4625103A72000" + UsdOfIssuer;

        // 0.000123 = 1230000000000000e-19.
        private const string SmallBytes = Prefix + "D3845EADB112E000" + UsdOfIssuer;

        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519");
        private static readonly XahauWallet Wallet = new(Key, XahauNetwork.Mainnet);
        private static readonly string Sender = Key.DerivedAddress;

        [RequestSamples]
        private static readonly IReadOnlyList<XahauTransaction> Samples =
        [
            new PaymentChannelCreate
            {
                Account = Sender,
                Destination = OtherIssuer,
                Amount = Xah(1_000_000),
                SettleDelay = 0,
                PublicKey = Key.PublicKey,
                CancelAfter = 900,
                DestinationTag = 0,
            },
            new PaymentChannelFund { Account = Sender, Channel = Channel, Amount = Usd("2"), Expiration = 900 },
            new PaymentChannelClaim
            {
                Account = Sender,
                Channel = Channel,
                Amount = Xah(1_000_000),
                Balance = Xah(5),
                Signature = Signed(XahBytes),
                PublicKey = Key.PublicKey,
                TypeFlags = PaymentChannelClaimFlags.tfClose,
            },
            new PaymentChannelClaim { Account = Sender, Channel = Channel, TypeFlags = PaymentChannelClaimFlags.tfRenew },
        ];

        private static XahauAmount Xah(long drops) => XahauAmount.Native(drops);

        private static XahauAmount Usd(string value, string issuer = Issuer) => XahauAmount.Issued("USD", issuer, value);

        private static string Signed(string bytes) => Convert.ToHexString(Key.Sign(Convert.FromHexString(bytes)));

        private static PayChannelEntry Entry(XahauAmount amount, string? publicKey = null, string id = Channel)
            => new() { Index = id, Amount = amount, PublicKey = publicKey ?? Key.PublicKey };

        private static PayChannelEntry Xahs => Entry(Xah(5_000_000));

        private static PayChannelEntry Tokens => Entry(Usd("100"));

        private static ChannelClaim Claim(XahauAmount amount, string bytes, string channel = Channel)
            => new() { ChannelId = channel, Amount = amount, Signature = Signed(bytes) };

        private static IEnumerable<object[]> Claims =>
        [
            ["1000000", XahBytes],
            ["10", WholeBytes],
            ["12.34", FractionBytes],
            ["0.000123", SmallBytes],
        ];

        private static XahauAmount Read(string value)
            => value == "1000000" ? Xah(1_000_000) : Usd(value);

        [TestMethod]
        [DynamicData(nameof(Claims))]
        public void TestUPreimage_IsTheBytesOfTheNode(string value, string bytes)
        {
            XahauAmount amount = Read(value);
            string encoded = amount.TryGetDrops(out long drops)
                ? XahauProtocol.Codec.EncodeForSigningClaim(Channel, (ulong)drops)
                : XahauProtocol.Codec.EncodeForSigningClaim(Channel, amount.Value, amount.Currency, amount.Issuer!);

            Assert.AreEqual(bytes, encoded);
        }

        /// <summary>
        /// Zero, the largest and the smallest value, and a currency that is not of three characters. The exponent stands above
        /// the mantissa as <c>exponent + 865</c>; zero has no mantissa, no exponent and not the bit of a positive number.
        /// </summary>
        [TestMethod]
        [DataRow("0", "USD", "8000000000000000" + UsdOfIssuer)]
        [DataRow("9999999999999999e80", "USD", "EC6386F26FC0FFFF" + UsdOfIssuer)]
        [DataRow("1000000000000000e-96", "USD", "C0438D7EA4C68000" + UsdOfIssuer)]
        [DataRow(
            "1",
            "0158415500000000C1F76FF6ECB0BAC600000000",
            "D4838D7EA4C68000" + "0158415500000000C1F76FF6ECB0BAC600000000" + "B5F762798A53D543A014CAF8B297CFF8F2F937E8")]
        public void TestUPreimage_OfTheEdgesIsTheBytesOfTheNode(string value, string currency, string bytes)
            => Assert.AreEqual(Prefix + bytes, XahauProtocol.Codec.EncodeForSigningClaim(Channel, value, currency, Issuer));

        /// <summary>A claim allows a total to be taken, and no total is below zero.</summary>
        [TestMethod]
        [DataRow("-1")]
        [DataRow("-9999999999999999e80")]
        public void TestUPreimage_OfATokenIsNotMadeForANegativeValue(string value)
            => Assert.ThrowsExactly<ArgumentException>(
                () => XahauProtocol.Codec.EncodeForSigningClaim(Channel, value, "USD", Issuer));

        /// <summary>The XRP Ledger has no channels in tokens; its claim in XRP has the same bytes as one in XAH.</summary>
        [TestMethod]
        public void TestUPreimage_OfATokenIsNotMadeForTheXrpLedger()
        {
            ProtocolCodec xrpl = new(ProtocolDefinitions.Xrpl);

            Assert.ThrowsExactly<NotSupportedException>(() => xrpl.EncodeForSigningClaim(Channel, "10", "USD", Issuer));
            Assert.AreEqual(XahBytes, xrpl.EncodeForSigningClaim(Channel, 1_000_000));
        }

        [TestMethod]
        public void TestUPreimage_OfATokenIsNotMadeForTheNativeCurrency()
            => Assert.ThrowsExactly<InvalidJsonException>(
                () => XahauProtocol.Codec.EncodeForSigningClaim(Channel, "10", "XAH", Issuer));

        [TestMethod]
        [DynamicData(nameof(Claims))]
        public void TestUSignClaim_SignsTheBytesOfTheNode(string value, string bytes)
        {
            XahauAmount amount = Read(value);
            PayChannelEntry channel = amount.IsNative ? Xahs : Tokens;

            ChannelClaim claim = Wallet.SignClaim(channel, amount);

            Assert.AreEqual(Channel, claim.ChannelId);
            Assert.AreEqual(amount, claim.Amount);
            Assert.IsTrue(LedgerKey.Verify(
                Key.PublicKey, Convert.FromHexString(bytes), Convert.FromHexString(claim.Signature)));
            Assert.IsTrue(XahauWallet.VerifyClaim(channel, claim));
        }

        [TestMethod]
        public void TestUSignClaim_SignsAllOfTheChannelAndNothingAtAll()
        {
            Assert.IsTrue(XahauWallet.VerifyClaim(Xahs, Wallet.SignClaim(Xahs, Xah(5_000_000))));
            Assert.IsTrue(XahauWallet.VerifyClaim(Xahs, Wallet.SignClaim(Xahs, Xah(0))));
            Assert.IsTrue(XahauWallet.VerifyClaim(Tokens, Wallet.SignClaim(Tokens, Usd("100.0"))));
        }

        private static IEnumerable<object[]> Unsignable =>
        [
            ["more than the channel holds", Xahs, Xah(5_000_001)],
            ["more tokens than the channel holds", Tokens, Usd("100.0000000000001")],
            ["a negative amount", Xahs, Xah(-1)],
            ["a negative value", Tokens, Usd("-1")],
            ["XAH from a channel of a token", Tokens, Xah(1)],
            ["a token from a channel of XAH", Xahs, Usd("1")],
            ["another issuer", Tokens, Usd("1", OtherIssuer)],
            ["another currency", Tokens, XahauAmount.Issued("EUR", Issuer, "1")],
            ["a channel of another key", Entry(Xah(5), "ED" + new string('1', 64)), Xah(1)],
            ["a channel without an id", new PayChannelEntry { Amount = Xah(5), PublicKey = Key.PublicKey }, Xah(1)],
            ["a channel without an amount", new PayChannelEntry { Index = Channel, PublicKey = Key.PublicKey }, Xah(1)],
            ["a channel without a key", new PayChannelEntry { Index = Channel, Amount = Xah(5) }, Xah(1)],
            ["an id that is none", Entry(Xah(5), id: "AB"), Xah(1)],
        ];

        [TestMethod]
        [DynamicData(nameof(Unsignable))]
        public void TestUSignClaim_Refuses(string what, PayChannelEntry channel, XahauAmount amount)
        {
            ArgumentException refused = Assert.ThrowsExactly<ArgumentException>(() => Wallet.SignClaim(channel, amount), what);

            Assert.IsTrue(refused.ParamName is "channel" or "amount", refused.ParamName);
        }

        /// <summary>The key and the currency of a channel are compared by what they are, not by how they are written.</summary>
        [TestMethod]
        public void TestUSignClaim_TakesAnotherSpelling()
        {
            PayChannelEntry channel = Entry(
                XahauAmount.Issued("0000000000000000000000005553440000000000", Issuer, "100"), Key.PublicKey.ToLowerInvariant());

            Assert.IsTrue(LedgerKey.Verify(
                Key.PublicKey,
                Convert.FromHexString(WholeBytes),
                Convert.FromHexString(Wallet.SignClaim(channel, Usd("1e1")).Signature)));
        }

        private static IEnumerable<object[]> Wrong =>
        [
            ["another amount", Xahs, Claim(Xah(1_000_001), XahBytes)],
            ["another channel", Entry(Xah(5_000_000), id: OtherChannel), Claim(Xah(1_000_000), XahBytes)],
            ["a claim for another channel", Xahs, Claim(Xah(1_000_000), XahBytes, OtherChannel)],
            ["another value", Tokens, Claim(Usd("11"), WholeBytes)],
            ["another issuer in the claim", Tokens, Claim(Usd("10", OtherIssuer), WholeBytes)],
            ["another issuer in the channel", Entry(Usd("100", OtherIssuer)), Claim(Usd("10"), WholeBytes)],
            ["XAH from a channel of a token", Tokens, Claim(Xah(1_000_000), XahBytes)],
            ["more than the channel holds", Entry(Xah(999_999)), Claim(Xah(1_000_000), XahBytes)],
            ["no signature", Xahs, new ChannelClaim { ChannelId = Channel, Amount = Xah(1_000_000), Signature = "" }],
            ["not hex", Xahs, new ChannelClaim { ChannelId = Channel, Amount = Xah(1_000_000), Signature = "XY" }],
        ];

        [TestMethod]
        [DynamicData(nameof(Wrong))]
        public void TestUVerifyClaim_IsFalseFor(string what, PayChannelEntry channel, ChannelClaim claim)
            => Assert.IsFalse(XahauWallet.VerifyClaim(channel, claim), what);

        /// <summary>A negative amount has no bytes of XAH; it must not be an error of the library.</summary>
        [TestMethod]
        public void TestUVerifyClaim_IsFalseForANegativeAmount()
        {
            Assert.IsFalse(XahauWallet.VerifyClaim(Xahs, Claim(Xah(-1), XahBytes)));
            Assert.IsFalse(XahauWallet.VerifyClaim(Tokens, Claim(Usd("-10"), WholeBytes)));
        }

        /// <summary>The node takes one form of a signature only, so the other one is no claim.</summary>
        [TestMethod]
        public void TestUVerifyClaim_IsFalseForTheOtherFormOfASignature()
        {
            using LedgerKey secp = LedgerKey.FromEntropy(WalletTransactions.Entropy, "secp256k1");
            PayChannelEntry channel = Entry(Xah(5_000_000), secp.PublicKey);
            ChannelClaim claim = new XahauWallet(secp, XahauNetwork.Mainnet).SignClaim(channel, Xah(1_000_000));
            Assert.IsTrue(XahauWallet.VerifyClaim(channel, claim));

            Assert.IsFalse(XahauWallet.VerifyClaim(channel, claim with { Signature = OtherForm(claim.Signature) }));
        }

        /// <summary>(r, n - s) of a secp256k1 signature (r, s) in DER.</summary>
        private static string OtherForm(string signature)
        {
            byte[] der = Convert.FromHexString(signature);
            int rLength = der[3];
            int sStart = 4 + rLength + 2;
            BigInteger s = new(der.AsSpan(sStart, der[sStart - 1]), isUnsigned: true, isBigEndian: true);
            BigInteger order = BigInteger.Parse(
                "0FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEBAAEDCE6AF48A03BBFD25E8CD0364141",
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture);
            byte[] other = (order - s).ToByteArray(isUnsigned: false, isBigEndian: true);
            List<byte> result = [0x30, (byte)(2 + rLength + 2 + other.Length)];
            result.AddRange(der.AsSpan(2, 2 + rLength).ToArray());
            result.Add(0x02);
            result.Add((byte)other.Length);
            result.AddRange(other);
            return Convert.ToHexString(result.ToArray());
        }

        [TestMethod]
        public void TestUVerifyClaim_NeedsTheChannelOfTheLedger()
        {
            ChannelClaim claim = Claim(Xah(1_000_000), XahBytes);

            Assert.ThrowsExactly<ArgumentException>(
                () => XahauWallet.VerifyClaim(new PayChannelEntry { Index = Channel, Amount = Xah(5) }, claim));
            Assert.ThrowsExactly<ArgumentNullException>(() => XahauWallet.VerifyClaim(null!, claim));
            Assert.ThrowsExactly<ArgumentNullException>(() => XahauWallet.VerifyClaim(Xahs, null!));
        }

        /// <summary>A key that is none is a mistake in the channel that was given, and not a claim that is wrong.</summary>
        [TestMethod]
        [DataRow("")]
        [DataRow("AB")]
        [DataRow("ED12")]
        [DataRow("040000000000000000000000000000000000000000000000000000000000000000")]
        [DataRow("EDXY000000000000000000000000000000000000000000000000000000000000000")]
        [DataRow("ED0000000000000000000000000000000000000000000000000000000000000000FF")]
        public void TestUVerifyClaim_NeedsAKeyInTheFormOfOne(string publicKey)
        {
            ArgumentException refused = Assert.ThrowsExactly<ArgumentException>(
                () => XahauWallet.VerifyClaim(Entry(Xah(5_000_000), publicKey), Claim(Xah(1_000_000), XahBytes)));

            Assert.AreEqual("channel", refused.ParamName);
        }

        private static PaymentChannelClaim Transaction(XahauAmount? amount, XahauAmount balance, string bytes) => new()
        {
            Account = OtherIssuer,
            Channel = Channel,
            Amount = amount,
            Balance = balance,
            Signature = Signed(bytes),
            PublicKey = Key.PublicKey,
        };

        private static IEnumerable<object[]> Signable =>
        [
            ["XAH, all of it", Transaction(Xah(1_000_000), Xah(1_000_000), XahBytes)],
            ["XAH, a part of it", Transaction(Xah(1_000_000), Xah(5), XahBytes)],
            ["XAH, without an amount", Transaction(null, Xah(1_000_000), XahBytes)],
            ["a whole value", Transaction(Usd("10"), Usd("2.5"), WholeBytes)],
            ["a fraction, without an amount", Transaction(null, Usd("12.34"), FractionBytes)],
        ];

        [TestMethod]
        [DynamicData(nameof(Signable))]
        public void TestUWallet_TakesAClaimThatIsSigned(string what, PaymentChannelClaim transaction)
        {
            Assert.IsNotNull(what);
            XahauWallet.Check(transaction, XahauNetwork.Mainnet);
        }

        private static IEnumerable<object[]> Forged =>
        [
            ["another amount", Transaction(Xah(2_000_000), Xah(5), XahBytes)],
            ["a balance for the amount", Transaction(null, Xah(5), XahBytes)],
            ["another channel", Transaction(null, Xah(1_000_000), XahBytes) with { Channel = OtherChannel }],
            ["another issuer", Transaction(null, Usd("10", OtherIssuer), WholeBytes)],
            ["another key", Transaction(null, Xah(1_000_000), XahBytes) with { PublicKey = "ED" + new string('1', 64) }],
            ["not a signature", Transaction(null, Xah(1_000_000), XahBytes) with { Signature = "30440220" }],
        ];

        [TestMethod]
        [DynamicData(nameof(Forged))]
        public void TestUWallet_RefusesAClaimThatIsNotSigned(string what, PaymentChannelClaim transaction)
            => AssertRefused(transaction, "Signature", what);

        /// <summary>The node reads <c>Amount</c> only next to a signature and a balance: alone it pays nothing and takes the fee.</summary>
        [TestMethod]
        public void TestUWallet_RefusesAnAmountThatPaysNothing()
            => AssertRefused(
                new PaymentChannelClaim { Account = Sender, Channel = Channel, Amount = Xah(5) }, "Amount", "no balance");

        /// <summary>The sender of the channel pays with a balance alone, and anybody closes an expired channel with a bare claim.</summary>
        [TestMethod]
        public void TestUWallet_TakesAClaimWithoutASignature()
        {
            XahauWallet.Check(new PaymentChannelClaim { Account = Sender, Channel = Channel, Balance = Xah(5) }, XahauNetwork.Mainnet);
            XahauWallet.Check(new PaymentChannelClaim { Account = Sender, Channel = Channel }, XahauNetwork.Mainnet);
        }

        private static void AssertRefused(PaymentChannelClaim transaction, string path, string what)
        {
            XahauTransactionException refused = Assert.ThrowsExactly<XahauTransactionException>(
                () => XahauWallet.Check(transaction, XahauNetwork.Mainnet), what);
            Assert.AreEqual(XahauRefusalReason.Rule, refused.Reason, what);
            Assert.AreEqual(path, refused.Path, what);
        }
    }
}
