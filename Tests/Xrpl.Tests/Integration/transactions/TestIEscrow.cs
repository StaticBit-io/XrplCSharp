using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Models;
using Xrpl.Models.Common;
using Xrpl.Models.Ledger;
using Xrpl.Models.Methods;
using Xrpl.Models.Transactions;
using Xrpl.Sugar;
using Xrpl.Utils;
using Xrpl.Wallet;

namespace XrplTests.Xrpl.ClientLib.Integration;

[TestClass]
public class TestIEscrow
{
    public TestContext TestContext { get; set; }
    public static IXrplClient client;

    private static TestNodeType nodeType = IntegrationTestConfig.CurrentNodeType;

    /// <summary>
    /// How far ahead of the last validated close time an escrow's <c>FinishAfter</c> is placed.
    /// </summary>
    /// <remarks>
    /// rippled rejects an <c>EscrowCreate</c> whose <c>FinishAfter</c> already sits behind the
    /// close time of the parent of the ledger it lands in — <c>tecNO_PERMISSION</c>, verified
    /// against the stand. The close time this is measured from is read one round trip earlier, and
    /// the standalone stand closes a ledger every 4 seconds (see the ledger-acceptor loop in
    /// .ci-config/docker-compose.ci.yml), so any margin at or below one ledger interval makes the
    /// create a coin flip. This is three intervals, which covers the read, the autofill and the
    /// submit with room left over.
    /// </remarks>
    private static readonly TimeSpan FinishAfterMargin = TimeSpan.FromSeconds(12);

    /// <summary>
    /// Same idea for <c>CancelAfter</c>, which rippled requires to be later than
    /// <see cref="FinishAfterMargin"/> and which the cancel tests wait out in full.
    /// </summary>
    private static readonly TimeSpan CancelAfterMargin = TimeSpan.FromSeconds(24);

    /// <summary>
    /// How long <see cref="WaitForLedgerCloseTime"/> sleeps between polls.
    /// </summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
    //static XrplWallet walletIssuer = XrplWallet.Generate();
    //static XrplWallet walletHolder1 = XrplWallet.Generate();

    [ClassInitialize]
    public static async Task MyClassInitializeAsync(TestContext testContext)
    {
        client = await IntegrationTestConfig.CreateClientAsync(nodeType);
    }

    [ClassCleanup]
    public static void AfterAllTests()
    {
        client.Dispose();
    }

    #region XRP Escrow Tests

    [TestMethod]
    public async Task TestXrpEscrowCreate_AndFinish()
    {
        var walletIssuer = XrplWallet.Generate();
        var walletHolder1 = XrplWallet.Generate();
        var walletHolder2 = XrplWallet.Generate();
        await IntegrationTestConfig.TryFundWalletAsync(client, walletIssuer, nodeType);
        await IntegrationTestConfig.TryFundWalletAsync(client, walletHolder1, nodeType);
        await IntegrationTestConfig.TryFundWalletAsync(client, walletHolder2, nodeType);

        LedgerRequest ledgerReq = new LedgerRequest() { LedgerIndex = new LedgerIndex(LedgerIndexType.Validated) };
        LOLedger ledgerResponse = await client.Ledger(ledgerReq).Typed();
        LedgerEntity ledgerEntity = (LedgerEntity)ledgerResponse.LedgerEntity;
        var closeTime = ledgerEntity.CloseTime;

        var escrowCreateTx = new EscrowCreate
        {
            Account = walletHolder1.ClassicAddress,
            Amount = new Currency { ValueAsXrp = 1 },
            Destination = walletHolder2.ClassicAddress,
            FinishAfter = closeTime + FinishAfterMargin,
        };
        escrowCreateTx = await client.Autofill(escrowCreateTx);
        uint escrowSequence = (uint)escrowCreateTx.Sequence;
        var escrowCreateResult = await client.SubmitAndWait(escrowCreateTx, walletHolder1, true);
        ValidateResult(escrowCreateResult);

        AccountObjectsRequest objReq = new AccountObjectsRequest(walletHolder1.ClassicAddress) { Type = LedgerEntryType.Escrow };
        AccountObjects objResp = await client.AccountObjects(objReq).Typed();
        Assert.IsTrue(objResp.AccountObjectList.Count >= 1, "At least one escrow should exist after creation");

        await WaitForLedgerCloseTime(client, closeTime.Value + FinishAfterMargin);

        EscrowFinish finishTx = new EscrowFinish
        {
            Account = walletHolder1.ClassicAddress,
            Owner = walletHolder1.ClassicAddress,
            OfferSequence = escrowSequence,
        };
        finishTx = await client.Autofill(finishTx);
        var finishResult = await client.SubmitAndWait(finishTx, walletHolder1, true);
        ValidateResult(finishResult);
    }

    [TestMethod]
    public async Task TestXrpEscrowCreate_AndCancel()
    {
        var walletIssuer = XrplWallet.Generate();
        var walletHolder1 = XrplWallet.Generate();
        var walletHolder2 = XrplWallet.Generate();
        await IntegrationTestConfig.TryFundWalletAsync(client, walletIssuer, nodeType);
        await IntegrationTestConfig.TryFundWalletAsync(client, walletHolder1, nodeType);
        await IntegrationTestConfig.TryFundWalletAsync(client, walletHolder2, nodeType);

        LedgerRequest ledgerReq = new LedgerRequest() { LedgerIndex = new LedgerIndex(LedgerIndexType.Validated) };
        LOLedger ledgerResponse = await client.Ledger(ledgerReq).Typed();
        LedgerEntity ledgerEntity = (LedgerEntity)ledgerResponse.LedgerEntity;
        var closeTime = ledgerEntity.CloseTime;

        var cancelAfterTime = closeTime + CancelAfterMargin;
        var escrowCreateTx = new EscrowCreate
        {
            Account = walletHolder1.ClassicAddress,
            Amount = new Currency { ValueAsXrp = 1 },
            Destination = walletHolder2.ClassicAddress,
            CancelAfter = cancelAfterTime,
            FinishAfter = closeTime + FinishAfterMargin,
        };
        escrowCreateTx = await client.Autofill(escrowCreateTx);
        uint escrowSequence = (uint)escrowCreateTx.Sequence;
        var escrowCreateResult = await client.SubmitAndWait(escrowCreateTx, walletHolder1, true);
        ValidateResult(escrowCreateResult);

        AccountObjectsRequest objReq = new AccountObjectsRequest(walletHolder1.ClassicAddress) { Type = LedgerEntryType.Escrow };
        AccountObjects objResp = await client.AccountObjects(objReq).Typed();
        Assert.IsTrue(objResp.AccountObjectList.Count >= 1, "At least one escrow should exist after creation");

        await WaitForLedgerCloseTime(client, cancelAfterTime.Value);

        EscrowCancel cancelTx = new EscrowCancel
        {
            Account = walletHolder1.ClassicAddress,
            Owner = walletHolder1.ClassicAddress,
            OfferSequence = escrowSequence,
        };
        cancelTx = await client.Autofill(cancelTx);
        var cancelResult = await client.SubmitAndWait(cancelTx, walletHolder1, true);
        ValidateResult(cancelResult);
    }

    #endregion

    #region IOU Escrow Tests

    [TestMethod]
    public async Task TestIOUEscrowCreate_AndFinish()
    {
        var walletIssuer = XrplWallet.Generate();
        var walletHolder1 = XrplWallet.Generate();
        var walletHolder2 = XrplWallet.Generate();
        await IntegrationTestConfig.TryFundWalletAsync(client, walletIssuer, nodeType);
        await IntegrationTestConfig.TryFundWalletAsync(client, walletHolder1, nodeType);
        await IntegrationTestConfig.TryFundWalletAsync(client, walletHolder2, nodeType);

        var accountSetTx = new AccountSet
        {
            Account = walletIssuer.ClassicAddress,
            SetFlag = AccountSetAsfFlags.asfAllowTrustLineLocking,
        };
        accountSetTx = await client.Autofill(accountSetTx);
        var accountSetResult = await client.SubmitAndWait(accountSetTx, walletIssuer, true);
        ValidateResult(accountSetResult);

        var trustSetHolder1 = new TrustSet
        {
            Account = walletHolder1.ClassicAddress,
            LimitAmount = new Currency { CurrencyCode = "USD", Issuer = walletIssuer.ClassicAddress, Value = "10000000" },
        };
        trustSetHolder1 = await client.Autofill(trustSetHolder1);
        var trustResult1 = await client.SubmitAndWait(trustSetHolder1, walletHolder1, true);
        ValidateResult(trustResult1);

        var paymentTx = new Payment
        {
            Account = walletIssuer.ClassicAddress,
            Destination = walletHolder1.ClassicAddress,
            Amount = new Currency { CurrencyCode = "USD", Issuer = walletIssuer.ClassicAddress, Value = "1000" },
        };
        paymentTx = await client.Autofill(paymentTx);
        var payResult = await client.SubmitAndWait(paymentTx, walletIssuer, true);
        ValidateResult(payResult);

        var trustSetHolder2 = new TrustSet
        {
            Account = walletHolder2.ClassicAddress,
            LimitAmount = new Currency { CurrencyCode = "USD", Issuer = walletIssuer.ClassicAddress, Value = "10000000" },
        };
        trustSetHolder2 = await client.Autofill(trustSetHolder2);
        var trustResult2 = await client.SubmitAndWait(trustSetHolder2, walletHolder2, true);
        ValidateResult(trustResult2);

        LedgerRequest ledgerReq = new LedgerRequest() { LedgerIndex = new LedgerIndex(LedgerIndexType.Validated) };
        LOLedger ledgerResponse = await client.Ledger(ledgerReq).Typed();
        LedgerEntity ledgerEntity = (LedgerEntity)ledgerResponse.LedgerEntity;
        var closeTime = ledgerEntity.CloseTime;

        var escrowCreateTx = new EscrowCreate
        {
            Account = walletHolder1.ClassicAddress,
            Amount = new Currency { CurrencyCode = "USD", Issuer = walletIssuer.ClassicAddress, Value = "100" },
            Destination = walletHolder2.ClassicAddress,
            FinishAfter = closeTime + FinishAfterMargin,
        };
        escrowCreateTx = await client.Autofill(escrowCreateTx);
        uint escrowSequence = (uint)escrowCreateTx.Sequence;
        var escrowCreateResult = await client.SubmitAndWait(escrowCreateTx, walletHolder1, true);
        ValidateResult(escrowCreateResult);

        AccountObjectsRequest objReq = new AccountObjectsRequest(walletHolder1.ClassicAddress) { Type = LedgerEntryType.Escrow };
        AccountObjects objResp = await client.AccountObjects(objReq).Typed();
        Assert.IsTrue(objResp.AccountObjectList.Count >= 1, "At least one escrow should exist after creation");

        await WaitForLedgerCloseTime(client, closeTime.Value + FinishAfterMargin);

        EscrowFinish finishTx = new EscrowFinish
        {
            Account = walletHolder1.ClassicAddress,
            Owner = walletHolder1.ClassicAddress,
            OfferSequence = escrowSequence,
        };
        finishTx = await client.Autofill(finishTx);
        var finishResult = await client.SubmitAndWait(finishTx, walletHolder1, true);
        ValidateResult(finishResult);
    }

    [TestMethod]
    public async Task TestIOUEscrowCreate_AndCancel()
    {
        var walletIssuer = XrplWallet.Generate();
        var walletHolder1 = XrplWallet.Generate();
        var walletHolder2 = XrplWallet.Generate();
        await IntegrationTestConfig.TryFundWalletAsync(client, walletIssuer, nodeType);
        await IntegrationTestConfig.TryFundWalletAsync(client, walletHolder1, nodeType);
        await IntegrationTestConfig.TryFundWalletAsync(client, walletHolder2, nodeType);

        var accountSetTx = new AccountSet
        {
            Account = walletIssuer.ClassicAddress,
            SetFlag = AccountSetAsfFlags.asfAllowTrustLineLocking,
        };
        accountSetTx = await client.Autofill(accountSetTx);
        var accountSetResult = await client.SubmitAndWait(accountSetTx, walletIssuer, true);
        ValidateResult(accountSetResult);

        var trustSetHolder1 = new TrustSet
        {
            Account = walletHolder1.ClassicAddress,
            LimitAmount = new Currency { CurrencyCode = "USD", Issuer = walletIssuer.ClassicAddress, Value = "10000000" },
        };
        trustSetHolder1 = await client.Autofill(trustSetHolder1);
        var trustResult1 = await client.SubmitAndWait(trustSetHolder1, walletHolder1, true);
        ValidateResult(trustResult1);

        var paymentTx = new Payment
        {
            Account = walletIssuer.ClassicAddress,
            Destination = walletHolder1.ClassicAddress,
            Amount = new Currency { CurrencyCode = "USD", Issuer = walletIssuer.ClassicAddress, Value = "1000" },
        };
        paymentTx = await client.Autofill(paymentTx);
        var payResult = await client.SubmitAndWait(paymentTx, walletIssuer, true);
        ValidateResult(payResult);

        var trustSetHolder2 = new TrustSet
        {
            Account = walletHolder2.ClassicAddress,
            LimitAmount = new Currency { CurrencyCode = "USD", Issuer = walletIssuer.ClassicAddress, Value = "10000000" },
        };
        trustSetHolder2 = await client.Autofill(trustSetHolder2);
        var trustResult2 = await client.SubmitAndWait(trustSetHolder2, walletHolder2, true);
        ValidateResult(trustResult2);

        LedgerRequest ledgerReq = new LedgerRequest() { LedgerIndex = new LedgerIndex(LedgerIndexType.Validated) };
        LOLedger ledgerResponse = await client.Ledger(ledgerReq).Typed();
        LedgerEntity ledgerEntity = (LedgerEntity)ledgerResponse.LedgerEntity;
        var closeTime = ledgerEntity.CloseTime;

        var cancelAfterTime = closeTime + CancelAfterMargin;
        var escrowCreateTx = new EscrowCreate
        {
            Account = walletHolder1.ClassicAddress,
            Amount = new Currency { CurrencyCode = "USD", Issuer = walletIssuer.ClassicAddress, Value = "100" },
            Destination = walletHolder2.ClassicAddress,
            CancelAfter = cancelAfterTime,
            FinishAfter = closeTime + FinishAfterMargin,
        };
        escrowCreateTx = await client.Autofill(escrowCreateTx);
        uint escrowSequence = (uint)escrowCreateTx.Sequence;
        var escrowCreateResult = await client.SubmitAndWait(escrowCreateTx, walletHolder1, true);
        ValidateResult(escrowCreateResult);

        AccountObjectsRequest objReq = new AccountObjectsRequest(walletHolder1.ClassicAddress) { Type = LedgerEntryType.Escrow };
        AccountObjects objResp = await client.AccountObjects(objReq).Typed();
        Assert.IsTrue(objResp.AccountObjectList.Count >= 1, "At least one escrow should exist after creation");

        await WaitForLedgerCloseTime(client, cancelAfterTime.Value);

        EscrowCancel cancelTx = new EscrowCancel
        {
            Account = walletHolder1.ClassicAddress,
            Owner = walletHolder1.ClassicAddress,
            OfferSequence = escrowSequence,
        };
        cancelTx = await client.Autofill(cancelTx);
        var cancelResult = await client.SubmitAndWait(cancelTx, walletHolder1, true);
        ValidateResult(cancelResult);
    }

    #endregion

    #region MPT Escrow Tests

    [TestMethod]
    public async Task TestMPTEscrowCreate_AndFinish()
    {
        var walletIssuer = XrplWallet.Generate();
        var walletHolder1 = XrplWallet.Generate();
        var walletHolder2 = XrplWallet.Generate();
        await IntegrationTestConfig.TryFundWalletAsync(client, walletIssuer, nodeType);
        await IntegrationTestConfig.TryFundWalletAsync(client, walletHolder1, nodeType);
        await IntegrationTestConfig.TryFundWalletAsync(client, walletHolder2, nodeType);

        var createTx = new MPTokenIssuanceCreate
        {
            Account = walletIssuer.ClassicAddress,
            Flags = MPTokenIssuanceCreateFlags.tfMPTCanTransfer | MPTokenIssuanceCreateFlags.tfMPTCanEscrow,
        };
        createTx = await client.Autofill(createTx);
        var createResult = await client.SubmitAndWait(createTx, walletIssuer, true);
        ValidateResult(createResult);

        var issuanceId = GetMPTokenIssuanceIdFromMeta(createResult);
        Assert.IsNotNull(issuanceId, "MPTokenIssuanceID should be returned in metadata");

        var accountSetTx = new AccountSet
        {
            Account = walletIssuer.ClassicAddress,
            SetFlag = AccountSetAsfFlags.asfAllowTrustLineLocking,
        };
        accountSetTx = await client.Autofill(accountSetTx);
        var accountSetResult = await client.SubmitAndWait(accountSetTx, walletIssuer, true);
        ValidateResult(accountSetResult);

        var authTx = new MPTokenAuthorize
        {
            Account = walletHolder1.ClassicAddress,
            MPTokenIssuanceID = issuanceId,
        };
        authTx = await client.Autofill(authTx);
        var authResult = await client.SubmitAndWait(authTx, walletHolder1, true);
        ValidateResult(authResult);

        var paymentTx = new Payment
        {
            Account = walletIssuer.ClassicAddress,
            Destination = walletHolder1.ClassicAddress,
            Amount = new Currency { MPTokenIssuanceID = issuanceId, Value = "10000" },
        };
        paymentTx = await client.Autofill(paymentTx);
        var payResult = await client.SubmitAndWait(paymentTx, walletIssuer, true);
        ValidateResult(payResult);

        var authHolder2 = new MPTokenAuthorize
        {
            Account = walletHolder2.ClassicAddress,
            MPTokenIssuanceID = issuanceId,
        };
        authHolder2 = await client.Autofill(authHolder2);
        var authResult2 = await client.SubmitAndWait(authHolder2, walletHolder2, true);
        ValidateResult(authResult2);

        LedgerRequest ledgerReq = new LedgerRequest() { LedgerIndex = new LedgerIndex(LedgerIndexType.Validated) };
        LOLedger ledgerResponse = await client.Ledger(ledgerReq).Typed();
        LedgerEntity ledgerEntity = (LedgerEntity)ledgerResponse.LedgerEntity;
        var closeTime = ledgerEntity.CloseTime;

        var escrowCreateTx = new EscrowCreate
        {
            Account = walletHolder1.ClassicAddress,
            Amount = new Currency { MPTokenIssuanceID = issuanceId, Value = "1000" },
            Destination = walletHolder2.ClassicAddress,
            FinishAfter = closeTime + FinishAfterMargin,
        };

        escrowCreateTx = await client.Autofill(escrowCreateTx);
        uint escrowSequence = (uint)escrowCreateTx.Sequence;
        var escrowCreateResult = await client.SubmitAndWait(escrowCreateTx, walletHolder1, true);
        ValidateResult(escrowCreateResult);

        AccountObjectsRequest objReq = new AccountObjectsRequest(walletHolder1.ClassicAddress) { Type = LedgerEntryType.Escrow };
        AccountObjects objResp = await client.AccountObjects(objReq).Typed();
        Assert.IsTrue(objResp.AccountObjectList.Count >= 1, "At least one escrow should exist after creation");

        await WaitForLedgerCloseTime(client, closeTime.Value + FinishAfterMargin);


        EscrowFinish finishTx = new EscrowFinish
        {
            Account = walletHolder1.ClassicAddress,
            Owner = walletHolder1.ClassicAddress,
            OfferSequence = escrowSequence,
        };
        finishTx = await client.Autofill(finishTx);
        var finishResult = await client.SubmitAndWait(finishTx, walletHolder1, true);
        ValidateResult(finishResult);

        // The recipient had none, so the node lists no previous amount for either holder.
        Dictionary<string, List<Currency>> changes = BalanceChanges.GetBalanceChanges(finishResult.Meta);
        Assert.AreEqual("1000", changes[walletHolder2.ClassicAddress].Single(v => v.MPTokenIssuanceID == issuanceId).Value);
        Assert.IsFalse(changes[walletHolder1.ClassicAddress].Any(v => v.MPTokenIssuanceID == issuanceId), "the sender's amount did not change");
    }

    [TestMethod]
    public async Task TestMPTEscrowCreate_AndCancel()
    {
        var walletIssuer = XrplWallet.Generate();
        var walletHolder1 = XrplWallet.Generate();
        var walletHolder2 = XrplWallet.Generate();
        await IntegrationTestConfig.TryFundWalletAsync(client, walletIssuer, nodeType);
        await IntegrationTestConfig.TryFundWalletAsync(client, walletHolder1, nodeType);
        await IntegrationTestConfig.TryFundWalletAsync(client, walletHolder2, nodeType);

        var createTx = new MPTokenIssuanceCreate
        {
            Account = walletIssuer.ClassicAddress,
            Flags = MPTokenIssuanceCreateFlags.tfMPTCanTransfer | MPTokenIssuanceCreateFlags.tfMPTCanEscrow,
        };
        createTx = await client.Autofill(createTx);
        var createResult = await client.SubmitAndWait(createTx, walletIssuer, true);
        ValidateResult(createResult);

        var issuanceId = GetMPTokenIssuanceIdFromMeta(createResult);
        Assert.IsNotNull(issuanceId, "MPTokenIssuanceID should be returned in metadata");

        var accountSetTx = new AccountSet
        {
            Account = walletIssuer.ClassicAddress,
            SetFlag = AccountSetAsfFlags.asfAllowTrustLineLocking,
        };
        accountSetTx = await client.Autofill(accountSetTx);
        var accountSetResult = await client.SubmitAndWait(accountSetTx, walletIssuer, true);
        ValidateResult(accountSetResult);

        var authTx = new MPTokenAuthorize
        {
            Account = walletHolder1.ClassicAddress,
            MPTokenIssuanceID = issuanceId,
        };
        authTx = await client.Autofill(authTx);
        var authResult = await client.SubmitAndWait(authTx, walletHolder1, true);
        ValidateResult(authResult);

        var paymentTx = new Payment
        {
            Account = walletIssuer.ClassicAddress,
            Destination = walletHolder1.ClassicAddress,
            Amount = new Currency { MPTokenIssuanceID = issuanceId, Value = "10000" },
        };
        paymentTx = await client.Autofill(paymentTx);
        var payResult = await client.SubmitAndWait(paymentTx, walletIssuer, true);
        ValidateResult(payResult);

        LedgerRequest ledgerReq = new LedgerRequest() { LedgerIndex = new LedgerIndex(LedgerIndexType.Validated) };
        LOLedger ledgerResponse = await client.Ledger(ledgerReq).Typed();
        LedgerEntity ledgerEntity = (LedgerEntity)ledgerResponse.LedgerEntity;
        var closeTime = ledgerEntity.CloseTime;

        var cancelAfterTime = closeTime + CancelAfterMargin;
        var escrowCreateTx = new EscrowCreate
        {
            Account = walletHolder1.ClassicAddress,
            Amount = new Currency { MPTokenIssuanceID = issuanceId, Value = "10000" },
            Destination = walletHolder2.ClassicAddress,
            CancelAfter = cancelAfterTime,
            FinishAfter = closeTime + FinishAfterMargin,
        };
        escrowCreateTx = await client.Autofill(escrowCreateTx);
        uint escrowSequence = (uint)escrowCreateTx.Sequence;
        var escrowCreateResult = await client.SubmitAndWait(escrowCreateTx, walletHolder1, true);
        ValidateResult(escrowCreateResult);

        AccountObjectsRequest objReq = new AccountObjectsRequest(walletHolder1.ClassicAddress) { Type = LedgerEntryType.Escrow };
        AccountObjects objResp = await client.AccountObjects(objReq).Typed();
        Assert.IsTrue(objResp.AccountObjectList.Count >= 1, "At least one escrow should exist after creation");

        await WaitForLedgerCloseTime(client, cancelAfterTime.Value);

        EscrowCancel cancelTx = new EscrowCancel
        {
            Account = walletHolder1.ClassicAddress,
            Owner = walletHolder1.ClassicAddress,
            OfferSequence = escrowSequence,
        };
        cancelTx = await client.Autofill(cancelTx);
        var cancelResult = await client.SubmitAndWait(cancelTx, walletHolder1, true);
        ValidateResult(cancelResult);

        // The whole balance was locked, so the sender had none before the cancel.
        Dictionary<string, List<Currency>> changes = BalanceChanges.GetBalanceChanges(cancelResult.Meta);
        Assert.AreEqual("10000", changes[walletHolder1.ClassicAddress].Single(v => v.MPTokenIssuanceID == issuanceId).Value);
    }

    #endregion

    #region Helper Methods

    /// <summary>
    /// Waits until the validated ledger's close time passes <paramref name="targetTime"/>.
    /// </summary>
    /// <remarks>
    /// Close time on the standalone stand tracks the wall clock almost second for second, in steps
    /// that round up to multiples of ten - measured, not assumed: over 94 seconds of real time it
    /// advanced 92 seconds, in a repeating +1, +1, +8 pattern. So a target one margin ahead is
    /// reached in about that margin plus one rounding step, and a budget of a minute is generous
    /// for the 24-second margin these tests use.
    /// <para>
    /// When it nonetheless runs out, the reason matters and the old message did not carry it: it
    /// named the target and nothing else, so a failure could not be told apart from a close time
    /// that never arrived, one that arrived null, or a node that stopped answering. It also
    /// reported a number of seconds that was not the one it waited - the loop ran
    /// <c>maxWaitSeconds + 10</c>. Both fixed here; what the failure says is now enough to act on.
    /// </para>
    /// </remarks>
    private static async Task WaitForLedgerCloseTime(IXrplClient client, DateTime targetTime, int maxWaitSeconds = 60)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        DateTime? lastCloseTime = null;
        int polls = 0;
        string lastError = null;
        string acceptError = null;

        while (true)
        {
            // The budget is a budget, not a starting gun: checking it before a fixed delay let a
            // poll begin just under the limit and then run its requests past it, so the helper
            // could overrun the number it reports. What is left decides both whether to wait and
            // for how long.
            TimeSpan remaining = TimeSpan.FromSeconds(maxWaitSeconds) - sw.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            await Task.Delay(remaining < PollInterval ? remaining : PollInterval);
            polls++;

            try
            {
                // Closing the ledger is an optimisation, not the measurement, and its failure must
                // not cost the poll. Inside the same try it did: an unavailable or unauthorised
                // ledger_accept threw past the query below, so the helper stopped looking at the
                // chain entirely and timed out even while someone else kept closing ledgers - the
                // very fallback the comment below claimed to preserve.
                await client.AnyRequest(new BaseRequest { Command = "ledger_accept" });
            }
            catch (Exception error)
            {
                acceptError = $"{error.GetType().Name}: {error.Message}";
            }

            try
            {
                LedgerRequest req = new LedgerRequest() { LedgerIndex = new LedgerIndex(LedgerIndexType.Validated) };
                LOLedger resp = await client.Ledger(req).Typed();
                LedgerEntity entity = (LedgerEntity)resp.LedgerEntity;
                lastCloseTime = entity.CloseTime;
                if (lastCloseTime > targetTime)
                    return;
            }
            catch (Exception error)
            {
                // Kept and reported rather than thrown: one refused round trip under load should
                // not end the wait, but a wait that ended having only ever seen errors must say so.
                lastError = $"{error.GetType().Name}: {error.Message}";
            }
        }

        Assert.Fail(
            $"Ledger close time did not pass {targetTime:O} within {maxWaitSeconds}s. " +
            $"Last close time seen: {(lastCloseTime.HasValue ? lastCloseTime.Value.ToString("O") : "never read")}" +
            $"{(lastCloseTime.HasValue ? $" (short by {(targetTime - lastCloseTime.Value).TotalSeconds:F1}s)" : string.Empty)}, " +
            $"polls: {polls}, last read error: {lastError ?? "none"}, " +
            $"last ledger_accept error: {acceptError ?? "none"}");
    }

    private static void ValidateResult(Submit res)
    {
        if (res is not { EngineResult: "tesSUCCESS" or "terQUEUED" })
        {
            throw new RippleException($"Transaction failed: {res.EngineResult}");
        }
    }

    private static void ValidateResult(TransactionSummary res)
    {
        if (res is not { Meta: { TransactionResult: "tesSUCCESS" or "terQUEUED" } })
        {
            throw new RippleException($"Transaction failed: {res.Meta?.TransactionResult}");
        }
    }

    private static string GetMPTokenIssuanceIdFromMeta(TransactionSummary result)
    {
        return result.Meta?.MptIssuanceId;
    }

    #endregion
}
