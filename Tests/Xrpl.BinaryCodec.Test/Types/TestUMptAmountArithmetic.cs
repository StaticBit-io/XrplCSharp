using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Types;

namespace XrplTests.BinaryCodecLib.Types;

/// <summary>
/// <c>operator *</c> and <c>NewValue</c> of an MPT amount used to return XRP drops without the issuance ID.
/// </summary>
[TestClass]
public class TestUMptAmountArithmetic
{
    private const string MptId = "00000001B5E1A9A0C3A4C9F0A3A1B2C3D4E5F60718293A4B";

    [TestMethod]
    public void Multiply_StaysMptOfTheSameIssuance()
    {
        Assert.AreEqual("60" + "000000000000000A" + MptId, Hex(new MptAmount("5", MptId) * 2m));
        Assert.AreEqual("60" + "0000000000000001" + MptId, Hex(new MptAmount("5", MptId) * 0.2m), "1.0 is a whole number");
        Assert.AreEqual("20" + "000000000000000A" + MptId, Hex(new MptAmount("5", MptId) * -2m));
    }

    [TestMethod]
    public void NewValue_StaysMptOfTheSameIssuance()
    {
        Amount amount = new MptAmount("5", MptId).NewValue(10m);

        Assert.IsInstanceOfType<MptAmount>(amount);
        Assert.AreEqual("60" + "000000000000000A" + MptId, Hex(amount));
        Assert.AreEqual("60" + "7FFFFFFFFFFFFFFF" + MptId, Hex(amount.NewValue(long.MaxValue)));
    }

    [TestMethod]
    public void NotAWholeNumber_Throws()
    {
        Assert.ThrowsExactly<BinaryCodecException>(() => new MptAmount("5", MptId) * 0.5m);
        Assert.ThrowsExactly<BinaryCodecException>(() => new MptAmount("5", MptId).NewValue(1.5m));
    }

    [TestMethod]
    public void OutOfRange_Throws()
    {
        Amount maximum = new MptAmount("9223372036854775807", MptId);

        Assert.ThrowsExactly<BinaryCodecException>(() => maximum * 2m);
        Assert.ThrowsExactly<BinaryCodecException>(() => maximum.NewValue(9223372036854775808m));
    }

    [TestMethod]
    public void NegativeAmountFromBytes_KeepsItsSign()
    {
        string encoded = "20" + "0000000000000005" + MptId;
        Amount amount = Amount.FromParser(new BufferParser(encoded));

        Assert.AreEqual(-5m, amount.DecimalValue());
        Assert.IsTrue(0m > amount);
        Assert.AreEqual(encoded, Hex(amount));
        Assert.AreEqual("20" + "000000000000000A" + MptId, Hex(amount * 2m));
    }

    [TestMethod]
    public void NegativeZeroFromBytes_KeepsItsBytes()
    {
        string encoded = "20" + "0000000000000000" + MptId;

        Assert.AreEqual(encoded, Hex(Amount.FromParser(new BufferParser(encoded))));
    }

    [TestMethod]
    public void IsNative_IsFalse()
    {
        Assert.IsFalse(new MptAmount("5", MptId).IsNative());
        Assert.IsFalse(Amount.FromParser(new BufferParser("60" + "0000000000000005" + MptId)).IsNative());
    }

    private static string Hex(Amount amount)
    {
        BytesList sink = new BytesList();
        amount.ToBytes(sink);
        return sink.BytesHex();
    }
}
