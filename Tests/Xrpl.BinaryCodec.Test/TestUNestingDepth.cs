using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xrpl.BinaryCodec;

namespace XrplTests.BinaryCodecLib;

/// <summary>
/// Decoding bounds how deep objects and arrays nest, as rippled's <c>STVar</c> and
/// <c>STObject</c> do (<c>depth &gt; 10</c> throws). Without the bound a blob of nothing but
/// object and array headers recursed until the stack overflowed, which no <c>catch</c> stops:
/// one hostile blob ended the process of any service decoding untrusted input.
/// </summary>
/// <remarks>
/// <c>0xEA</c> is the header of <c>Memo</c> (an STObject), <c>0xF9</c> of <c>Memos</c> (an
/// STArray), <c>0xE1</c> and <c>0xF1</c> end an object and an array.
/// </remarks>
[TestClass]
public class TestUNestingDepth
{
    private static string Repeat(string hex, int count) => string.Concat(Enumerable.Repeat(hex, count));

    [TestMethod]
    [DataRow("EA", 4000)]
    [DataRow("F9", 4000)]
    [DataRow("F9EA", 2000)]
    public void TestUHostileNestingThrowsInsteadOfOverflowingTheStack(string unit, int count)
    {
        Assert.ThrowsExactly<BinaryCodecException>(() => XrplBinaryCodec.Decode(Repeat(unit, count)));
    }

    [TestMethod]
    public void TestUTenNestedObjectsDecode()
    {
        var decoded = XrplBinaryCodec.Decode(Repeat("EA", 10) + Repeat("E1", 10));

        var node = decoded;
        for (int i = 0; i < 10; i++)
        {
            node = node["Memo"];
            Assert.IsNotNull(node, $"level {i + 1}");
        }
    }

    [TestMethod]
    public void TestUElevenNestedObjectsThrow()
    {
        Assert.ThrowsExactly<BinaryCodecException>(() => XrplBinaryCodec.Decode(Repeat("EA", 11) + Repeat("E1", 11)));
    }

    /// <summary>
    /// An array element is an object one level below the array, so Memos/Memo pairs reach the
    /// bound in five: the fifth Memo is at depth 10, and its field at 11 is refused.
    /// </summary>
    [TestMethod]
    public void TestUArrayElementsCountAsALevel()
    {
        string fivePairs = Repeat("F9EA", 5) + Repeat("E1F1", 5);
        var decoded = XrplBinaryCodec.Decode(fivePairs);
        Assert.IsNotNull(decoded["Memos"]![0]!["Memo"]!["Memos"]);

        string withAField = Repeat("F9EA", 5) + "F9F1" + Repeat("E1F1", 5);
        Assert.ThrowsExactly<BinaryCodecException>(() => XrplBinaryCodec.Decode(withAField));
    }

    /// <summary>
    /// Two array elements that each reach depth 10: the depth the first one took is given back
    /// before the second is read, so a wide blob is not refused for its total size.
    /// </summary>
    [TestMethod]
    public void TestUDepthIsReleasedBetweenSiblings()
    {
        // Memos at depth 1, each Memo element at 2, eight more nested Memo objects reach 10.
        string element = "EA" + Repeat("EA", 8) + Repeat("E1", 8) + "E1";
        var decoded = XrplBinaryCodec.Decode("F9" + element + element + "F1");

        Assert.HasCount(2, decoded["Memos"]!.AsArray());
    }
}
