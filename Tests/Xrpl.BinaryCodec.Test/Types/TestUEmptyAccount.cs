using System;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Types;

namespace XrplTests.BinaryCodecLib.Types;

/// <summary>
/// An empty account is a legitimate value of a length-prefixed AccountID field only. Path steps, bridge
/// doors and issuers are 20 bytes with no length of their own, so written empty they shift what follows.
/// </summary>
[TestClass]
public class TestUEmptyAccount
{
    private const string Account = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

    private static AccountId Empty => AccountId.FromJson(JsonValue.Create(""));

    [TestMethod]
    [DataRow(@"{""issuer"":""""}")]
    [DataRow(@"{""account"":""""}")]
    [DataRow(@"{""currency"":""USD"",""issuer"":""""}")]
    [DataRow(@"{""account"":"""",""currency"":""USD""}")]
    public void Encode_PathStepWithEmptyAccount_Throws(string step)
    {
        JsonNode json = JsonNode.Parse(@"{""Paths"":[[" + step + "]]}");

        Assert.ThrowsExactly<BinaryCodecException>(() => XrplBinaryCodec.Encode(json));
    }

    [TestMethod]
    [DataRow("LockingChainDoor")]
    [DataRow("IssuingChainDoor")]
    public void Encode_BridgeWithEmptyDoor_Throws(string door)
    {
        JsonObject bridge = new JsonObject
        {
            ["LockingChainDoor"] = Account,
            ["LockingChainIssue"] = new JsonObject { ["currency"] = "XRP" },
            ["IssuingChainDoor"] = Account,
            ["IssuingChainIssue"] = new JsonObject { ["currency"] = "XRP" },
        };
        bridge[door] = "";

        Assert.ThrowsExactly<BinaryCodecException>(() => XrplBinaryCodec.Encode(new JsonObject { ["XChainBridge"] = bridge }));
    }

    [TestMethod]
    public void Constructors_WithEmptyAccount_Throw()
    {
        Assert.ThrowsExactly<BinaryCodecException>(() => new Amount("1", "USD", Empty));
        Assert.ThrowsExactly<BinaryCodecException>(() => new Issue("USD", Empty));
        Assert.ThrowsExactly<BinaryCodecException>(() => new PathHop(null, Empty, null));
        Assert.ThrowsExactly<BinaryCodecException>(() => new XChainBridgeType(Empty, new Issue(), Account, new Issue()));
    }

    [TestMethod]
    public void Encode_IssuerEmptyInAmountOrIssue_Throws()
    {
        JsonObject amount = new JsonObject { ["value"] = "1", ["currency"] = "USD", ["issuer"] = "" };
        JsonObject issue = new JsonObject { ["currency"] = "USD", ["issuer"] = "" };

        Assert.Throws<Exception>(() => XrplBinaryCodec.Encode(new JsonObject { ["Amount"] = amount }));
        Assert.Throws<Exception>(() => XrplBinaryCodec.Encode(new JsonObject { ["Asset"] = issue }));
    }

    /// <summary>
    /// Accounts that nobody holds. ACCOUNT_ONE in the place of an issuer is what marks an MPT, so the bytes after it would be
    /// read as part of the asset; the zero account belongs to the native currency. rippled refuses both (<c>issueFromJson</c>).
    /// </summary>
    [TestMethod]
    [DataRow("rrrrrrrrrrrrrrrrrrrrrhoLvTp")]
    [DataRow("rrrrrrrrrrrrrrrrrrrrBZbvji")]
    public void Issue_WithAnIssuerThatCannotBe_Throws(string issuer)
    {
        JsonObject issue = new JsonObject { ["currency"] = "USD", ["issuer"] = issuer };

        Assert.ThrowsExactly<BinaryCodecException>(() => new Issue("USD", new AccountId(issuer)));
        Assert.ThrowsExactly<BinaryCodecException>(() => Issue.FromJson(issue));
        Assert.ThrowsExactly<BinaryCodecException>(() => XrplBinaryCodec.Encode(new JsonObject { ["Asset"] = issue.DeepClone() }));
    }

    [TestMethod]
    public void Encode_EmptyAccountInPrefixedField_KeepsItsBytes()
    {
        string encoded = XrplBinaryCodec.Encode(new JsonObject { ["Account"] = "" });

        Assert.AreEqual("8100", encoded);
        Assert.AreEqual("", XrplBinaryCodec.Decode(encoded)["Account"]!.GetValue<string>());
    }
}
