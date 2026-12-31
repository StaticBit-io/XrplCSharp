using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Client.Json;
using Xrpl.Models.Common;
using Xrpl.Models.Methods;
using Xrpl.Models.Transactions;
using Xrpl.Utils;

namespace XrplTests.Utils;

/// <summary>
/// MPT balance changes, read from <c>simulate</c> responses of a standalone node
/// (<c>Fixtures/Simulate</c>) and from metadata built to hit the ambiguous case.
/// </summary>
[TestClass]
public class TestUBalanceChangesMpt
{
    private const string Depositor = "rQsTnntg36bd8epF47qzhgAyQzjDLDd6Dc";
    private const string VaultPseudoAccount = "rNLaas7dZix3WviwSq41WDQYxCtvnqyFGQ";
    private const string ShareId = "000000019235C8EA92D9BC14E403C767CFDDC1A7C56AFDDD";

    internal static SimulateResponse LoadSimulate(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Simulate", name);
        return JsonSerializer.Deserialize<SimulateResponse>(File.ReadAllText(path), XrplJsonOptions.Default);
    }

    private static Currency Single(Dictionary<string, List<Currency>> changes, string account, Func<Currency, bool> match)
    {
        Assert.IsTrue(changes.ContainsKey(account), $"no changes for {account}");
        return changes[account].Single(match);
    }

    [TestMethod]
    public void TestUVaultDeposit_CreatedShareToken()
    {
        Dictionary<string, List<Currency>> changes = BalanceChanges.GetBalanceChanges(LoadSimulate("vault-deposit-xrp.json").Meta);

        Assert.AreEqual("10000000", Single(changes, Depositor, c => c.MPTokenIssuanceID == ShareId).Value);
        Assert.AreEqual("-10000012", Single(changes, Depositor, c => c.CurrencyCode == "XRP").Value);
        Assert.AreEqual("-10000000", Single(changes, VaultPseudoAccount, c => c.MPTokenIssuanceID == ShareId).Value);
        Assert.AreEqual("10000000", Single(changes, VaultPseudoAccount, c => c.CurrencyCode == "XRP").Value);
    }

    [TestMethod]
    public void TestUVaultWithdraw_ModifiedShareToken()
    {
        Dictionary<string, List<Currency>> changes = BalanceChanges.GetBalanceChanges(LoadSimulate("vault-withdraw-xrp.json").Meta);

        Assert.AreEqual("-3000000", Single(changes, Depositor, c => c.MPTokenIssuanceID == ShareId).Value);
        Assert.AreEqual("2999988", Single(changes, Depositor, c => c.CurrencyCode == "XRP").Value);
        Assert.AreEqual("3000000", Single(changes, VaultPseudoAccount, c => c.MPTokenIssuanceID == ShareId).Value);
    }

    [TestMethod]
    public void TestUMptAmountAddedToExistingToken_IsResolvedFromOutstandingAmount()
    {
        // The holder's MPToken existed with no amount, so the metadata lists no previous MPTAmount.
        Meta meta = JsonSerializer.Deserialize<Meta>(AmbiguousMeta(outstandingBefore: "5", outstandingAfter: "12"), XrplJsonOptions.Default);

        Dictionary<string, List<Currency>> changes = BalanceChanges.GetBalanceChanges(meta);

        Assert.AreEqual("7", Single(changes, Depositor, c => c.MPTokenIssuanceID == ShareId).Value);
        Assert.AreEqual("-7", Single(changes, VaultPseudoAccount, c => c.MPTokenIssuanceID == ShareId).Value);
    }

    [TestMethod]
    public void TestUMptTokenTouchedWithoutAmountChange_ReportsNothing()
    {
        // Same shape, but the issuance's outstanding amount did not move: the holder's amount did not either.
        Meta meta = JsonSerializer.Deserialize<Meta>(AmbiguousMeta(outstandingBefore: null, outstandingAfter: "12"), XrplJsonOptions.Default);

        Dictionary<string, List<Currency>> changes = BalanceChanges.GetBalanceChanges(meta);

        Assert.IsFalse(changes.ContainsKey(Depositor) && changes[Depositor].Any(c => c.MPTokenIssuanceID == ShareId));
        Assert.IsFalse(changes.ContainsKey(VaultPseudoAccount));
    }

    [TestMethod]
    public void TestUTransferBetweenHolders_RecipientWithoutPreviousAmountIsResolved()
    {
        // A holder-to-holder transfer leaves OutstandingAmount alone, so no issuance node appears;
        // the recipient's MPToken existed empty and lists no previous amount.
        const string recipient = "rUFxPcR7uA1QAd8XXLJhgQwM8qLHyReYJX";
        string json = $@"{{
            ""TransactionIndex"": 0,
            ""TransactionResult"": ""tesSUCCESS"",
            ""AffectedNodes"": [
                {{ ""ModifiedNode"": {{
                    ""LedgerEntryType"": ""MPToken"",
                    ""LedgerIndex"": ""0000000000000000000000000000000000000000000000000000000000000001"",
                    ""PreviousFields"": {{ ""MPTAmount"": ""20"" }},
                    ""FinalFields"": {{ ""Account"": ""{Depositor}"", ""Flags"": 0, ""MPTAmount"": ""10"", ""MPTokenIssuanceID"": ""{ShareId}"", ""OwnerNode"": ""0"" }}
                }} }},
                {{ ""ModifiedNode"": {{
                    ""LedgerEntryType"": ""MPToken"",
                    ""LedgerIndex"": ""0000000000000000000000000000000000000000000000000000000000000002"",
                    ""FinalFields"": {{ ""Account"": ""{recipient}"", ""Flags"": 0, ""MPTAmount"": ""10"", ""MPTokenIssuanceID"": ""{ShareId}"", ""OwnerNode"": ""0"" }}
                }} }}
            ]
        }}";

        Dictionary<string, List<Currency>> changes = BalanceChanges.GetBalanceChanges(JsonSerializer.Deserialize<Meta>(json, XrplJsonOptions.Default));

        Assert.AreEqual("-10", Single(changes, Depositor, c => c.MPTokenIssuanceID == ShareId).Value);
        Assert.AreEqual("10", Single(changes, recipient, c => c.MPTokenIssuanceID == ShareId).Value);
    }

    private const string Recipient = "rUFxPcR7uA1QAd8XXLJhgQwM8qLHyReYJX";
    private const string OtherHolder = "rPT1Sjq2YGrBMTttX4GZHjKu9dyfzbpAYe";

    [TestMethod]
    public void TestUEscrowFinish_RecipientWithoutPreviousAmountIsResolved()
    {
        // unlockEscrowMPT moves the amount from the sender's LockedAmount to the recipient's MPTAmount
        // and leaves OutstandingAmount alone.
        Dictionary<string, List<Currency>> changes = Changes(
            DeletedEscrow(Depositor, Recipient, "40"),
            Holder(Depositor, "60", previous: @"""LockedAmount"": ""40"""),
            Holder(Recipient, "40"),
            Issuance("100", previous: @"""LockedAmount"": ""40"""));

        AssertShares(changes, (Recipient, "40"));
    }

    [TestMethod]
    public void TestUEscrowFinish_SenderLeftWithTheSameAmountIsNotTheRecipient()
    {
        // Both holders end with the amount of the escrow, so only the escrow says who received it.
        Dictionary<string, List<Currency>> changes = Changes(
            DeletedEscrow(Depositor, Recipient, "40"),
            Holder(Depositor, "40", previous: @"""LockedAmount"": ""40"""),
            Holder(Recipient, "40"),
            Issuance("80", previous: @"""LockedAmount"": ""40"""));

        AssertShares(changes, (Recipient, "40"));
    }

    [TestMethod]
    public void TestUEscrowFinish_TransferFeeLeavesTheOutstandingAmount()
    {
        // 40 locked, 39 delivered, 1 burned as the transfer fee; part of the locked amount stays locked.
        Dictionary<string, List<Currency>> changes = Changes(
            DeletedEscrow(Depositor, Recipient, "40"),
            Holder(Depositor, "60", previous: @"""LockedAmount"": ""50""", locked: "10"),
            Holder(Recipient, "39"),
            Issuance("109", previous: @"""LockedAmount"": ""50"", ""OutstandingAmount"": ""110""", locked: "10"));

        AssertShares(changes, (Recipient, "39"), (VaultPseudoAccount, "1"));
    }

    [TestMethod]
    public void TestUEscrowFinish_RecipientWithAPreviousAmount()
    {
        Dictionary<string, List<Currency>> changes = Changes(
            DeletedEscrow(Depositor, Recipient, "40"),
            Holder(Depositor, "60", previous: @"""LockedAmount"": ""40"""),
            Holder(Recipient, "45", previous: @"""MPTAmount"": ""5"""),
            Issuance("105", previous: @"""LockedAmount"": ""40"""));

        AssertShares(changes, (Recipient, "40"));
    }

    [TestMethod]
    public void TestUEscrowFinish_ToTheIssuer()
    {
        Dictionary<string, List<Currency>> changes = Changes(
            DeletedEscrow(Depositor, VaultPseudoAccount, "40"),
            Holder(Depositor, "60", previous: @"""LockedAmount"": ""40"""),
            Issuance("60", previous: @"""LockedAmount"": ""40"", ""OutstandingAmount"": ""100"""));

        AssertShares(changes, (VaultPseudoAccount, "40"));
    }

    [TestMethod]
    public void TestUEscrowCancel_SenderWithoutPreviousAmountIsResolved()
    {
        Dictionary<string, List<Currency>> changes = Changes(
            DeletedEscrow(Depositor, Recipient, "40"),
            Holder(Depositor, "40", previous: @"""LockedAmount"": ""40"""),
            Issuance("40", previous: @"""LockedAmount"": ""40"""));

        AssertShares(changes, (Depositor, "40"));
    }

    [TestMethod]
    public void TestUConfidentialConvertBack_HolderWithoutPreviousAmountIsResolved()
    {
        // The amount returns from ConfidentialOutstandingAmount, which OutstandingAmount includes.
        Dictionary<string, List<Currency>> changes = Changes(
            Holder(Depositor, "40", previous: @"""ConfidentialBalanceVersion"": 1"),
            Issuance("100", previous: @"""ConfidentialOutstandingAmount"": ""100""", confidential: "60"));

        AssertShares(changes, (Depositor, "40"));
    }

    [TestMethod]
    public void TestUSeveralHoldersFromZero_AreResolvedWhenTheirAmountsAddUp()
    {
        Dictionary<string, List<Currency>> changes = Changes(
            Holder(Depositor, "70", previous: @"""MPTAmount"": ""100"""),
            Holder(Recipient, "10"),
            Holder(OtherHolder, "20"));

        AssertShares(changes, (Depositor, "-30"), (Recipient, "10"), (OtherHolder, "20"));
    }

    [TestMethod]
    public void TestUSeveralHoldersWithoutPreviousAmount_AreLeftOutWhenTheirAmountsDoNotAddUp()
    {
        Dictionary<string, List<Currency>> changes = Changes(
            Holder(Depositor, "70", previous: @"""MPTAmount"": ""80"""),
            Holder(Recipient, "10"),
            Holder(OtherHolder, "10"));

        AssertShares(changes, (Depositor, "-10"));
    }

    private static Dictionary<string, List<Currency>> Changes(params string[] nodes) =>
        BalanceChanges.GetBalanceChanges(JsonSerializer.Deserialize<Meta>(
            $@"{{ ""TransactionIndex"": 0, ""TransactionResult"": ""tesSUCCESS"", ""AffectedNodes"": [ {string.Join(",", nodes)} ] }}",
            XrplJsonOptions.Default));

    private static void AssertShares(Dictionary<string, List<Currency>> changes, params (string Account, string Value)[] expected)
    {
        List<string> actual = changes
            .SelectMany(c => c.Value.Where(v => v.MPTokenIssuanceID == ShareId).Select(v => $"{c.Key} {v.Value}"))
            .ToList();
        CollectionAssert.AreEquivalent(expected.Select(e => $"{e.Account} {e.Value}").ToList(), actual, string.Join("; ", actual));
    }

    private static string Holder(string account, string amount, string previous = "", string locked = null) => $@"{{ ""ModifiedNode"": {{
        ""LedgerEntryType"": ""MPToken"",
        ""LedgerIndex"": ""0000000000000000000000000000000000000000000000000000000000000001"",
        ""PreviousFields"": {{ {previous} }},
        ""FinalFields"": {{ ""Account"": ""{account}"", ""Flags"": 0, ""MPTAmount"": ""{amount}"", {Field("LockedAmount", locked)} ""MPTokenIssuanceID"": ""{ShareId}"", ""OwnerNode"": ""0"" }}
    }} }}";

    private static string Issuance(string outstanding, string previous, string locked = null, string confidential = null) => $@"{{ ""ModifiedNode"": {{
        ""LedgerEntryType"": ""MPTokenIssuance"",
        ""LedgerIndex"": ""0000000000000000000000000000000000000000000000000000000000000002"",
        ""PreviousFields"": {{ {previous} }},
        ""FinalFields"": {{ ""Flags"": 56, ""Issuer"": ""{VaultPseudoAccount}"", ""OutstandingAmount"": ""{outstanding}"", {Field("LockedAmount", locked)} {Field("ConfidentialOutstandingAmount", confidential)} ""OwnerNode"": ""0"", ""Sequence"": 1 }}
    }} }}";

    private static string DeletedEscrow(string account, string destination, string amount) => $@"{{ ""DeletedNode"": {{
        ""LedgerEntryType"": ""Escrow"",
        ""LedgerIndex"": ""0000000000000000000000000000000000000000000000000000000000000003"",
        ""FinalFields"": {{ ""Account"": ""{account}"", ""Destination"": ""{destination}"", ""Amount"": {{ ""mpt_issuance_id"": ""{ShareId}"", ""value"": ""{amount}"" }}, ""Flags"": 0, ""OwnerNode"": ""0"" }}
    }} }}";

    private static string Field(string name, string value) => value == null ? string.Empty : $@"""{name}"": ""{value}"",";

    private static string AmbiguousMeta(string outstandingBefore, string outstandingAfter)
    {
        string previous = outstandingBefore == null
            ? string.Empty
            : $@"""PreviousFields"": {{ ""OutstandingAmount"": ""{outstandingBefore}"" }},";

        return $@"{{
            ""TransactionIndex"": 0,
            ""TransactionResult"": ""tesSUCCESS"",
            ""AffectedNodes"": [
                {{ ""ModifiedNode"": {{
                    ""LedgerEntryType"": ""MPToken"",
                    ""LedgerIndex"": ""0000000000000000000000000000000000000000000000000000000000000001"",
                    ""PreviousFields"": {{ ""Flags"": 0 }},
                    ""FinalFields"": {{ ""Account"": ""{Depositor}"", ""Flags"": 2, ""MPTAmount"": ""7"", ""MPTokenIssuanceID"": ""{ShareId}"", ""OwnerNode"": ""0"" }}
                }} }},
                {{ ""ModifiedNode"": {{
                    ""LedgerEntryType"": ""MPTokenIssuance"",
                    ""LedgerIndex"": ""0000000000000000000000000000000000000000000000000000000000000002"",
                    {previous}
                    ""FinalFields"": {{ ""Flags"": 56, ""Issuer"": ""{VaultPseudoAccount}"", ""OutstandingAmount"": ""{outstandingAfter}"", ""OwnerNode"": ""0"", ""Sequence"": 1 }}
                }} }}
            ]
        }}";
    }
}
