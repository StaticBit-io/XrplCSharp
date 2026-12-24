using System;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Types;

namespace XrplTests.BinaryCodecLib.Types;

/// <summary>
/// The zero currency is XRP, which has no issuer. rippled refuses an issued amount in it both as JSON
/// (<c>amountFromJson</c>: "invalid issuer") and as bytes (<c>STAmount(SerialIter&amp;)</c>: "invalid native currency").
/// </summary>
[TestClass]
public class TestUNativeCurrencyWithIssuer
{
    private const string Issuer = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
    private const string IssuerHex = "B5F762798A53D543A014CAF8B297CFF8F2F937E8";
    private const string ZeroCurrency = "0000000000000000000000000000000000000000";
    private const string UsdHex = "0000000000000000000000005553440000000000";
    private const string One = "D4838D7EA4C68000";

    private static JsonObject IssuedAmount(string currency) => new JsonObject
    {
        ["value"] = "1",
        ["currency"] = currency,
        ["issuer"] = Issuer,
    };

    [TestMethod]
    public void FromJson_ZeroCurrencyWithIssuer_Throws()
    {
        Assert.ThrowsExactly<InvalidJsonException>(() => Amount.FromJson(IssuedAmount(ZeroCurrency)));
    }

    [TestMethod]
    public void Encode_ZeroCurrencyWithIssuer_Throws()
    {
        Assert.ThrowsExactly<InvalidJsonException>(
            () => XrplBinaryCodec.Encode(new JsonObject { ["Amount"] = IssuedAmount(ZeroCurrency) }));
    }

    [TestMethod]
    public void Constructor_NativeCurrencyWithIssuer_Throws()
    {
        AccountId issuer = new AccountId(Issuer);

        Assert.ThrowsExactly<BinaryCodecException>(() => new Amount("1", "XRP", issuer));
        Assert.ThrowsExactly<BinaryCodecException>(() => new Amount("1", null, issuer));
        Assert.ThrowsExactly<BinaryCodecException>(() => new Amount(1m, Currency.Xrp, issuer));
        Assert.ThrowsExactly<BinaryCodecException>(() => new Amount("1", new Currency(new byte[20]), issuer));
    }

    [TestMethod]
    public void Constructor_ValueOfTheOtherKind_Throws()
    {
        AccountId issuer = new AccountId(Issuer);

        Assert.ThrowsExactly<BinaryCodecException>(
            () => new Amount(AmountValue.FromString("1", native: true), "USD", issuer),
            "Drops with an issued currency would be written as XRP");
        Assert.ThrowsExactly<BinaryCodecException>(
            () => new Amount(AmountValue.FromString("1"), Currency.Xrp),
            "An issued value with the zero currency is what rippled refuses to read");
    }

    [TestMethod]
    public void Issue_NativeCurrencyWithIssuer_Throws()
    {
        AccountId issuer = new AccountId(Issuer);

        Assert.ThrowsExactly<BinaryCodecException>(() => new Issue(Currency.Xrp, issuer));
        Assert.ThrowsExactly<BinaryCodecException>(() => new Issue(null, issuer));
        Assert.ThrowsExactly<BinaryCodecException>(() => new Issue(new Currency(new byte[20]), issuer));
    }

    [TestMethod]
    public void Issue_NativeCurrencyWithoutIssuer_KeepsItsBytes()
    {
        foreach (Issue issue in new[] { new Issue(), new Issue(Currency.Xrp, null), new Issue(Currency.Xrp, AccountId.Zero) })
        {
            BytesList sink = new BytesList();
            issue.ToBytes(sink);
            Assert.AreEqual(ZeroCurrency, sink.BytesHex());
        }
    }

    [TestMethod]
    [DataRow("XRP")]
    [DataRow(ZeroCurrency)]
    public void Encode_XrpIssueWithIssuer_Throws(string currency)
    {
        JsonObject Issue(string code) => new JsonObject { ["currency"] = code, ["issuer"] = Issuer };

        Assert.ThrowsExactly<InvalidJsonException>(
            () => XrplBinaryCodec.Encode(new JsonObject { ["Asset"] = Issue(currency) }));
        foreach (string member in new[] { "LockingChainIssue", "IssuingChainIssue" })
        {
            JsonObject bridge = new JsonObject
            {
                ["LockingChainDoor"] = Issuer,
                ["LockingChainIssue"] = Issue("USD"),
                ["IssuingChainDoor"] = Issuer,
                ["IssuingChainIssue"] = Issue("USD"),
            };
            bridge[member] = Issue(currency);

            Assert.ThrowsExactly<InvalidJsonException>(
                () => XrplBinaryCodec.Encode(new JsonObject { ["XChainBridge"] = bridge }), member);
        }
    }

    [TestMethod]
    public void IssuedAmount_WithZeroAccountAsIssuer_Throws()
    {
        const string zeroAccount = "rrrrrrrrrrrrrrrrrrrrrhoLvTp";
        JsonObject json = IssuedAmount("USD");
        json["issuer"] = zeroAccount;

        Assert.ThrowsExactly<InvalidJsonException>(() => Amount.FromJson(json));
        Assert.ThrowsExactly<InvalidJsonException>(() => XrplBinaryCodec.Encode(new JsonObject { ["Amount"] = json.DeepClone() }));
        Assert.ThrowsExactly<BinaryCodecException>(() => new Amount("1", "USD", AccountId.Zero));
        Assert.ThrowsExactly<BinaryCodecException>(() => new Amount("1", "USD", zeroAccount));
        Assert.ThrowsExactly<BinaryCodecException>(() => Amount.FromParser(new BufferParser(One + UsdHex + ZeroCurrency)));
        Assert.ThrowsExactly<BinaryCodecException>(() => XrplBinaryCodec.Decode("61" + One + UsdHex + ZeroCurrency));
    }

    [TestMethod]
    public void IssuedAmount_WithAccountOneAsIssuer_RoundTrips()
    {
        // The issuer in the Balance of every trust line.
        const string accountOne = "rrrrrrrrrrrrrrrrrrrrBZbvji";
        const string encoded = "62" + "8000000000000000" + UsdHex + "0000000000000000000000000000000000000001";

        JsonNode decoded = XrplBinaryCodec.Decode(encoded);

        Assert.AreEqual(accountOne, decoded["Balance"]!["issuer"]!.GetValue<string>());
        Assert.AreEqual(encoded, XrplBinaryCodec.Encode(decoded));
        Assert.AreEqual(accountOne, new Amount("0", "USD").Issuer.ToString());
    }

    [TestMethod]
    public void FromParser_IssuedValueWithZeroCurrency_Throws()
    {
        BufferParser parser = new BufferParser(One + ZeroCurrency + IssuerHex);

        Assert.ThrowsExactly<BinaryCodecException>(() => Amount.FromParser(parser));
    }

    [TestMethod]
    public void NativeAmountWithoutIssuer_KeepsItsBytes()
    {
        Assert.AreEqual("4000000000000001", Hex(new Amount("1")));
        Assert.AreEqual("4000000000000001", Hex(new Amount("1", "XRP")));
        Assert.AreEqual("4000000000000001", Hex(new Amount("1", "XRP", AccountId.Zero)), "The zero account is what a native amount reports as its issuer");
        Assert.AreEqual("4000000000000002", Hex(new Amount("1") * 2m));
        Assert.AreEqual("4000000000000007", Hex(new Amount("1").NewValue(7m)));
    }

    [TestMethod]
    public void IssuedAmount_KeepsItsBytes()
    {
        Assert.AreEqual(One + UsdHex + IssuerHex, Hex(Amount.FromJson(IssuedAmount("USD"))));
        Assert.AreEqual(One + UsdHex + IssuerHex, Hex(Amount.FromParser(new BufferParser(One + UsdHex + IssuerHex))));
        Assert.AreEqual(One + UsdHex + IssuerHex, Hex(new Amount("0.5", "USD", Issuer) * 2m));
    }

    private static string Hex(Amount amount)
    {
        BytesList sink = new BytesList();
        amount.ToBytes(sink);
        return sink.BytesHex();
    }
}
