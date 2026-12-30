using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.BinaryCodec;
using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Models.Methods;
using Xrpl.Models.Transactions;
using Xrpl.Sugar;
using Xrpl.Tests;
using Xrpl.Utils.Hashes;
using Xrpl.Wallet;

using static Xrpl.Models.Common.Common;

namespace XrplTests.Xrpl.Sugar;

/// <summary>
/// What a caller is told after a submission: "nothing was submitted" and "expired" only when the transaction cannot be in a
/// ledger, since a caller who believes either one pays again.
/// </summary>
[TestClass]
public class TestUSubmitDoublePayment
{
    private const uint Validated = 100;

    /// <summary>What autofill sets after the validated ledger <see cref="Validated"/>.</summary>
    private const uint Autofilled = Validated + 20;

    private const string LedgerHash = "4BC50C9B0D8515D3EAAE1E74B29A95804346C491EE1A95BF25E4AAB854A6A652";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static readonly XrplWallet Payer = XrplWallet.FromSeed("sEdVJXQmtqNy1pp8uMqsqgxMGL9QdzP");

    private static readonly XrplWallet Other = XrplWallet.Generate();

    private const string Destination = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

    /// <summary>A node whose answers to <c>submit</c>, <c>tx</c>, the ledger reads and <c>transaction_entry</c> the test sets.</summary>
    internal sealed class FakeNode : WebSocketTestServerBase
    {
        /// <summary>The error that <c>submit</c> answers with; a success when null.</summary>
        public string SubmitError { get; set; }

        public bool Forwarded { get; set; }

        public bool SilentSubmit { get; set; }

        public string EngineResult { get; set; } = "tesSUCCESS";

        /// <summary>How many of the first <c>tx</c> requests find nothing.</summary>
        public int NotFound { get; set; }

        public bool SearchedAll { get; set; }

        public string TransactionResult { get; set; } = "tesSUCCESS";

        /// <summary>What the first reads of the validated ledger answer.</summary>
        public uint Early { get; set; } = Validated;

        /// <summary>How many of the first reads of the validated ledger answer <see cref="Early"/>.</summary>
        public int EarlyReads { get; set; } = 1;

        /// <summary>The validated ledger after <see cref="EarlyReads"/>.</summary>
        public uint Later { get; set; } = Validated;

        /// <summary>The error of <c>transaction_entry</c>; it finds the transaction when null.</summary>
        public string EntryError { get; set; } = "transactionNotFound";

        /// <summary>The member <c>validated</c> beside that error.</summary>
        public bool EntryValidated { get; set; } = true;

        public ConcurrentQueue<JsonElement> Requests { get; } = new ConcurrentQueue<JsonElement>();

        public TaskCompletionSource Submitted { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _lookups;
        private int _reads;

        public FakeNode() => StartAccepting();

        public string[] Blobs => Sent("submit").Select(request => request.GetProperty("tx_blob").GetString()).ToArray();

        public JsonElement[] Sent(string command) =>
            Requests.Where(request => request.GetProperty("command").GetString() == command).ToArray();

        protected override async Task ServeAsync(NetworkStream stream)
        {
            while (!Token.IsCancellationRequested)
            {
                string text = await ReadTextFrameAsync(stream).ConfigureAwait(false);
                if (text == null)
                    return;

                using JsonDocument document = JsonDocument.Parse(text);
                JsonElement request = document.RootElement.Clone();
                Requests.Enqueue(request);
                string answer = Answer(request);
                if (answer == null)
                    continue;

                byte[] response = Encoding.UTF8.GetBytes($"{{\"id\":{request.GetProperty("id").GetRawText()},\"type\":\"response\",{answer}}}");
                await WriteFragmentedMessageAsync(stream, response, fragments: 1).ConfigureAwait(false);
            }
        }

        private static string Result(string result) => $"\"status\":\"success\",\"result\":{result}";

        private static string Error(string error, string more = "") => $"\"status\":\"error\",\"error\":\"{error}\"{more}";

        private string Answer(JsonElement request)
        {
            switch (request.GetProperty("command").GetString())
            {
                case "account_info":
                    return Result("{\"account_data\":{\"Account\":\"rG1QQv2nh2gr7RCZ1P8YYcBUKCCN633jCn\",\"Balance\":\"1000000000\",\"Flags\":0,\"LedgerEntryType\":\"AccountRoot\",\"OwnerCount\":0,\"Sequence\":23},\"account_flags\":{\"disableMasterKey\":false},\"ledger_current_index\":101}");
                case "server_info":
                    return Result("{\"info\":{\"load_factor\":1,\"validated_ledger\":{\"base_fee_xrp\":0.00001,\"reserve_base_xrp\":1,\"reserve_inc_xrp\":0.2,\"seq\":100}}}");
                case "ledger":
                    if (request.TryGetProperty("transactions", out JsonElement list) && list.ValueKind == JsonValueKind.True)
                    {
                        string index = request.GetProperty("ledger_index").ToString();
                        return Result($"{{\"ledger\":{{\"closed\":true,\"ledger_index\":\"{index}\",\"ledger_hash\":\"{LedgerHash}\",\"transactions\":[]}},\"ledger_hash\":\"{LedgerHash}\",\"ledger_index\":{index},\"validated\":true}}");
                    }

                    uint validated = Interlocked.Increment(ref _reads) <= EarlyReads ? Early : Later;
                    return Result($"{{\"ledger\":{{\"closed\":true,\"ledger_index\":\"{validated}\"}},\"ledger_index\":{validated},\"validated\":true}}");
                case "submit":
                    Submitted.TrySetResult();
                    if (SilentSubmit)
                        return null;
                    return SubmitError != null
                        ? Error(SubmitError, Forwarded ? ",\"forwarded\":true" : "")
                        : Result($"{{\"engine_result\":\"{EngineResult}\",\"engine_result_code\":0,\"engine_result_message\":\"\"}}");
                case "tx":
                    return Interlocked.Increment(ref _lookups) <= NotFound
                        ? Error("txnNotFound", SearchedAll ? ",\"searched_all\":true" : ",\"searched_all\":false")
                        : Result($"{{\"validated\":true,\"ledger_index\":101,\"meta\":{{\"TransactionResult\":\"{TransactionResult}\"}}}}");
                case "transaction_entry":
                    return EntryError == null
                        ? Result($"{{\"validated\":true,\"ledger_hash\":\"{LedgerHash}\",\"tx_json\":{{}},\"metadata\":{{}}}}")
                        : Error(EntryError, $",\"validated\":{(EntryValidated ? "true" : "false")}");
                default:
                    return Error("unknownCmd");
            }
        }
    }

    private static async Task<XrplClient> ConnectedAsync(FakeNode node)
    {
        XrplClient client = new XrplClient(node.Url);
        await client.Connect();
        return client;
    }

    private static Dictionary<string, object> Payment() => new Dictionary<string, object>
    {
        ["TransactionType"] = "Payment",
        ["Account"] = Payer.ClassicAddress,
        ["Destination"] = Destination,
        ["Amount"] = "1000000",
    };

    private static Dictionary<string, object> Batch() => new Dictionary<string, object>
    {
        ["TransactionType"] = "Batch",
        ["Account"] = Payer.ClassicAddress,
        ["Flags"] = 0x00010000u,
        ["RawTransactions"] = new[] { Payer, Other }.Select(wallet => (object)new Dictionary<string, object>
        {
            ["RawTransaction"] = new Dictionary<string, object>
            {
                ["TransactionType"] = "Payment",
                ["Account"] = wallet.ClassicAddress,
                ["Destination"] = Destination,
                ["Amount"] = "1",
                ["Flags"] = 0x40000000u,
            },
        }).ToList(),
    };

    /// <summary>A payment that is signed with numbers of its own, so that no node is asked for them.</summary>
    private static Dictionary<string, object> Numbered()
    {
        Dictionary<string, object> payment = Payment();
        payment["Fee"] = "12";
        payment["Sequence"] = 23u;
        payment["LastLedgerSequence"] = Autofilled;
        return payment;
    }

    private static Dictionary<string, object> Sponsored()
    {
        Dictionary<string, object> payment = Payment();
        payment["Sponsor"] = Other.ClassicAddress;
        payment["SponsorFlags"] = 1u;
        return payment;
    }

    /// <summary>A client that cancels the token once the validated ledger has been answered.</summary>
    public class CancelsAfterTheLedger : DispatchProxy
    {
        internal IXrplClient Client { get; set; }

        internal CancellationTokenSource Cancel { get; set; }

        protected override object Invoke(MethodInfo targetMethod, object[] args) =>
            targetMethod.Name == nameof(IXrplClient.GetLedgerIndex)
                ? CancelAfterAsync((Task<uint>)targetMethod.Invoke(Client, args))
                : targetMethod.Invoke(Client, args);

        private async Task<uint> CancelAfterAsync(Task<uint> answer)
        {
            uint index = await answer;
            Cancel.Cancel();
            return index;
        }
    }

    [TestMethod]
    public async Task ACancellationBetweenTheLedgerAndTheRequestIsAPlainOne()
    {
        using FakeNode node = new FakeNode();
        XrplClient client = await ConnectedAsync(node);
        using CancellationTokenSource cancel = new CancellationTokenSource();
        IXrplClient proxy = DispatchProxy.Create<IXrplClient, CancelsAfterTheLedger>();
        ((CancelsAfterTheLedger)proxy).Client = client;
        ((CancelsAfterTheLedger)proxy).Cancel = cancel;

        try
        {
            await proxy.SubmitRequestAndWait(Payer.Sign(Numbered()).TxBlob, failHard: false, cancel.Token).WaitAsync(Limit);
            Assert.Fail("The cancelled call succeeded.");
        }
        catch (OperationCanceledException ex)
        {
            Assert.IsNotInstanceOfType<TransactionWaitCanceledException>(ex);
        }

        Assert.IsEmpty(node.Sent("submit"));
        await client.Disconnect();
    }

    /// <summary>
    /// Bytes of the caller can have been submitted before: applied in ledger 101, sent again at 105, and the answer is lost.
    /// A wait that is resumed with ledger 105 would search from there and call the payment expired.
    /// </summary>
    [TestMethod]
    [DataRow("SubmitRequestAndWait")]
    [DataRow("SubmitAndWait")]
    [DataRow("SubmitAndWaitSponsored")]
    public async Task WithoutAResultBytesNotMadeByTheCallGetNoFirstLedger(string method)
    {
        using FakeNode node = new FakeNode { SubmitError = "timeout", NotFound = int.MaxValue, Early = 105, Later = 130 };
        XrplClient client = await ConnectedAsync(node);
        Dictionary<string, object> sponsored = Sponsored();
        sponsored["Fee"] = "12";
        sponsored["Sequence"] = 23u;
        sponsored["LastLedgerSequence"] = Autofilled;

        TransactionOutcomeUnknownException first = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => (method switch
        {
            "SubmitRequestAndWait" => client.SubmitRequestAndWait(Payer.Sign(Numbered()).TxBlob, failHard: false),
            "SubmitAndWait" => client.SubmitAndWait(Numbered(), Payer),
            _ => client.SubmitAndWaitSponsored(sponsored, Payer, Other, autofill: false),
        }).WaitAsync(Limit));
        TransactionOutcomeUnknownException resumed = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(
            () => client.WaitForTransactionOutcome(first.Hash, first.LastLedgerSequence, first.MinLedger).WaitAsync(Limit));

        Assert.AreEqual(0u, first.MinLedger);
        Assert.AreEqual(0u, resumed.MinLedger);
        await client.Disconnect();
    }

    [TestMethod]
    public async Task ACancelledSubmitRequestAndWaitHandsOnNoFirstLedger()
    {
        using FakeNode node = new FakeNode { SilentSubmit = true };
        XrplClient client = await ConnectedAsync(node);
        using CancellationTokenSource cancel = new CancellationTokenSource();

        Task<TransactionSummary> call = client.SubmitRequestAndWait(Payer.Sign(Numbered()).TxBlob, failHard: false, cancel.Token);
        await node.Submitted.Task.WaitAsync(Limit);
        cancel.Cancel();

        TransactionWaitCanceledException canceled =
            await Assert.ThrowsExactlyAsync<TransactionWaitCanceledException>(() => call.WaitAsync(Limit));

        Assert.AreEqual(0u, canceled.MinLedger);
        await client.Disconnect();
    }

    /// <summary>What the call has numbered and signed was not submitted before: it expires, also for a resumed wait.</summary>
    [TestMethod]
    [DataRow("SubmitAndWait")]
    [DataRow("SubmitAndWaitSponsored")]
    public async Task WhatTheCallHasNumberedCanStillBeProvenExpired(string method)
    {
        using FakeNode node = new FakeNode { SubmitError = "timeout", NotFound = int.MaxValue, EarlyReads = 2, Later = 130 };
        XrplClient client = await ConnectedAsync(node);

        TransactionOutcomeUnknownException first = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => (method == "SubmitAndWait"
            ? client.SubmitAndWait(Payment(), Payer)
            : client.SubmitAndWaitSponsored(Sponsored(), Payer, Other)).WaitAsync(Limit));

        Assert.AreEqual(Validated, first.MinLedger);
        await Assert.ThrowsExactlyAsync<TransactionExpiredException>(
            () => client.WaitForTransactionOutcome(first.Hash, first.LastLedgerSequence, first.MinLedger).WaitAsync(Limit));
        await client.Disconnect();
    }

    private static Task<Submit> SubmitBy(IXrplClient client, string method) => method switch
    {
        "Submit" => client.Submit(Payment(), Payer),
        "SubmitMulti" => client.SubmitMulti(Payment(), new[] { Payer, Other }),
        "SubmitMultiBatch" => client.SubmitMultiBatch(Batch(), new[] { Payer, Other }),
        _ => throw new ArgumentOutOfRangeException(nameof(method)),
    };

    [TestMethod]
    [DataRow("timeout")]
    [DataRow("requestError")]
    [DataRow("invalidResponse")]
    [DataRow("connectionError")]
    [DataRow("tooBusy")]
    [DataRow("noCurrent")]
    [DataRow("noNetwork")]
    [DataRow("aNameOfALaterVersion")]
    public void AnErrorOfOneServerAtOneMomentProvesNothing(string error) =>
        Assert.IsFalse(SubmitSugar.WasNotSubmitted(Answered(error)));

    [TestMethod]
    [DataRow("invalidTransaction")]
    [DataRow("invalidParams")]
    public void ARefusalOfTheBytesProvesThatNothingWasSubmitted(string error) =>
        Assert.IsTrue(SubmitSugar.WasNotSubmitted(Answered(error)));

    [TestMethod]
    public void APassedOnAnswerProvesNothing()
    {
        // Rippled servers of different versions behind one gateway can disagree about the same bytes.
        Assert.IsFalse(SubmitSugar.WasNotSubmitted(Answered("invalidTransaction", forwarded: true)));
        Assert.IsFalse(SubmitSugar.WasNotSubmitted(Answered("invalidParams", forwarded: true)));
    }

    [TestMethod]
    public void ARequestRefusedBeforeItIsWrittenWasNotSubmitted()
    {
        Assert.IsTrue(SubmitSugar.WasNotSubmitted(new RequestRefusedException("refused")));
        Assert.IsTrue(SubmitSugar.WasNotSubmitted(new NotConnectingException("no attempt")));
        Assert.IsFalse(SubmitSugar.WasNotSubmitted(new NotConnectedException()));
    }

    [TestMethod]
    public async Task ASubmitOfAClientThatNeverConnectedSaysSo()
    {
        XrplClient client = new XrplClient("ws://127.0.0.1:1");

        await Assert.ThrowsExactlyAsync<NotConnectingException>(
            () => client.SubmitRequest(Payer.Sign(Payment()).TxBlob, failHard: false).WaitAsync(Limit));
    }

    /// <summary>The hash of bytes that the node may read and this library cannot.</summary>
    [TestMethod]
    public async Task BytesThatCannotBeDecodedHereKeepTheUnknownOutcome()
    {
        const string blob = "FFFFFFFFFFFFFFFF";
        using FakeNode node = new FakeNode { SubmitError = "timeout" };
        XrplClient client = await ConnectedAsync(node);

        TransactionOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(
            () => client.SubmitRequest(blob, failHard: false).WaitAsync(Limit));

        byte[] prefixed = Convert.FromHexString("54584E00" + blob);
        Assert.AreEqual(Convert.ToHexString(SHA512.HashData(prefixed), 0, 32), unknown.Hash);
        Assert.AreEqual(0u, unknown.LastLedgerSequence);
        await client.Disconnect();
    }

    [TestMethod]
    public async Task BytesWithoutASignatureKeepTheErrorOfTheNode()
    {
        using FakeNode node = new FakeNode { SubmitError = "timeout" };
        XrplClient client = await ConnectedAsync(node);
        string unsigned = XrplBinaryCodec.Encode(Payment());

        await Assert.ThrowsExactlyAsync<RippledException>(
            () => client.SubmitRequest(unsigned, failHard: false).WaitAsync(Limit));
        await client.Disconnect();
    }

    [TestMethod]
    [DataRow("SubmitRequest", 0u)]
    [DataRow("Submit", Validated)]
    [DataRow("SubmitMulti", Validated)]
    [DataRow("SubmitMultiBatch", Validated)]
    public async Task ACancellationAfterTheRequestSaysWhatToWaitFor(string method, uint minLedger)
    {
        using FakeNode node = new FakeNode { SilentSubmit = true };
        XrplClient client = await ConnectedAsync(node);
        using CancellationTokenSource cancel = new CancellationTokenSource();
        string blob = method == "SubmitRequest" ? (await client.GetSignedTx(Payment(), autofill: true, Payer)).txBlob : null;

        Task<Submit> call = method switch
        {
            "SubmitRequest" => client.SubmitRequest(blob, failHard: false, cancel.Token),
            "Submit" => client.Submit(Payment(), Payer, cancellationToken: cancel.Token),
            "SubmitMulti" => client.SubmitMulti(Payment(), new[] { Payer, Other }, cancellationToken: cancel.Token),
            _ => client.SubmitMultiBatch(Batch(), new[] { Payer, Other }, cancellationToken: cancel.Token),
        };
        await node.Submitted.Task.WaitAsync(Limit);
        cancel.Cancel();

        TransactionWaitCanceledException canceled =
            await Assert.ThrowsExactlyAsync<TransactionWaitCanceledException>(() => call.WaitAsync(Limit));

        Assert.AreEqual(HashLedger.HashSignedTx(node.Blobs.Single()), canceled.Hash);
        Assert.AreEqual(Autofilled, canceled.LastLedgerSequence);
        Assert.AreEqual(minLedger, canceled.MinLedger);
        Assert.AreEqual(cancel.Token, canceled.CancellationToken);
        Assert.IsNotInstanceOfType<TransactionWaitCanceledException>(canceled.InnerException);
        await client.Disconnect();
    }

    [TestMethod]
    public async Task ACancellationBeforeTheRequestIsAPlainOne()
    {
        using FakeNode node = new FakeNode();
        XrplClient client = await ConnectedAsync(node);
        string blob = (await client.GetSignedTx(Payment(), autofill: true, Payer)).txBlob;
        using CancellationTokenSource cancel = new CancellationTokenSource();
        cancel.Cancel();

        try
        {
            await client.SubmitRequest(blob, failHard: false, cancel.Token).WaitAsync(Limit);
            Assert.Fail("The cancelled call succeeded.");
        }
        catch (OperationCanceledException ex)
        {
            Assert.IsNotInstanceOfType<TransactionWaitCanceledException>(ex);
        }

        Assert.IsEmpty(node.Sent("submit"));
        await client.Disconnect();
    }

    [TestMethod]
    public async Task ACancelledSubmitAndWaitSaysItOnce()
    {
        using FakeNode node = new FakeNode { SilentSubmit = true };
        XrplClient client = await ConnectedAsync(node);
        using CancellationTokenSource cancel = new CancellationTokenSource();

        Task<TransactionSummary> call = client.SubmitAndWait(Payment(), Payer, cancellationToken: cancel.Token);
        await node.Submitted.Task.WaitAsync(Limit);
        cancel.Cancel();

        TransactionWaitCanceledException canceled =
            await Assert.ThrowsExactlyAsync<TransactionWaitCanceledException>(() => call.WaitAsync(Limit));

        Assert.AreEqual(Validated, canceled.MinLedger);
        Assert.IsNotInstanceOfType<TransactionWaitCanceledException>(canceled.InnerException);
        await client.Disconnect();
    }

    /// <summary>
    /// A result that may report an earlier copy is not carried by the exception's fields, so the first ledger is not either:
    /// the resumed wait would call a payment expired that was settled before it.
    /// </summary>
    [TestMethod]
    [DataRow("tefPAST_SEQ")]
    [DataRow("tefALREADY")]
    [DataRow("tefNO_TICKET")]
    public async Task AResumedWaitAfterAnEarlierCopyNeverExpires(string result)
    {
        using FakeNode node = new FakeNode { EngineResult = result, NotFound = int.MaxValue, Later = 130, EarlyReads = 2 };
        XrplClient client = await ConnectedAsync(node);

        TransactionOutcomeUnknownException first = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(
            () => client.SubmitAndWait(Payment(), Payer).WaitAsync(Limit));
        TransactionOutcomeUnknownException resumed = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(
            () => client.WaitForTransactionOutcome(first.Hash, first.LastLedgerSequence, first.MinLedger).WaitAsync(Limit));

        Assert.AreEqual(0u, first.MinLedger);
        Assert.AreEqual(0u, resumed.MinLedger);
        await client.Disconnect();
    }

    /// <summary>Nothing was sent, so the call is not one that may have submitted, and its numbers are taken out again.</summary>
    [TestMethod]
    public async Task ACancellationBeforeTheRequestLeavesTheCallUnsubmitted()
    {
        using FakeNode node = new FakeNode();
        XrplClient client = await ConnectedAsync(node);
        using CancellationTokenSource cancel = new CancellationTokenSource();
        Dictionary<string, object> payment = Payment();
        using TransactionsInFlight.Call call = TransactionsInFlight.Of(client).Begin(payment);
        await client.Autofill(payment);
        cancel.Cancel();

        try
        {
            await client.SignAndSubmit(call, isSignedByTheCall: true, payment, autofill: false, failHard: false, Payer, cancel.Token).WaitAsync(Limit);
            Assert.Fail("The cancelled call succeeded.");
        }
        catch (OperationCanceledException ex)
        {
            Assert.IsNotInstanceOfType<TransactionWaitCanceledException>(ex);
        }

        Assert.IsFalse(call.MayBeSubmitted);
        Assert.IsEmpty(node.Sent("submit"));
        await client.Disconnect();
    }

    [TestMethod]
    public void ARequestTooLargeToBeWrittenWasNotSubmitted() =>
        Assert.IsTrue(SubmitSugar.WasNotSubmitted(new RequestTooLargeException(2, 1)));

    private static RippledException Answered(string error, bool forwarded = false) =>
        new RippledException(error, new global::Xrpl.Models.Subscriptions.ErrorResponse { Error = error, Forwarded = forwarded ? true : null });

    [TestMethod]
    [DataRow("Submit")]
    [DataRow("SubmitMulti")]
    [DataRow("SubmitMultiBatch")]
    public async Task AMethodThatSignsAndDoesNotWaitSaysUnknown(string method)
    {
        using FakeNode node = new FakeNode { SubmitError = "timeout" };
        XrplClient client = await ConnectedAsync(node);

        TransactionOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(
            () => SubmitBy(client, method).WaitAsync(Limit));

        Assert.AreEqual(HashLedger.HashSignedTx(node.Blobs.Single()), unknown.Hash);
        Assert.AreEqual(Autofilled, unknown.LastLedgerSequence);
        Assert.AreEqual(Validated, unknown.MinLedger);
        Assert.IsInstanceOfType<RippledException>(unknown.InnerException);
        await client.Disconnect();
    }

    /// <summary>The ledger before the submission is known only when the call has set the <c>LastLedgerSequence</c> itself.</summary>
    [TestMethod]
    public async Task WithALastLedgerSequenceOfTheCallerNoFirstLedgerIsGuessed()
    {
        using FakeNode node = new FakeNode { SubmitError = "timeout" };
        XrplClient client = await ConnectedAsync(node);
        Dictionary<string, object> payment = Payment();
        payment["LastLedgerSequence"] = 500u;

        TransactionOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(
            () => client.Submit(payment, Payer).WaitAsync(Limit));

        Assert.AreEqual(500u, unknown.LastLedgerSequence);
        Assert.AreEqual(0u, unknown.MinLedger);
        await client.Disconnect();
    }

    [TestMethod]
    public async Task ASubmitRequestOfSignedBytesSaysUnknown()
    {
        using FakeNode node = new FakeNode { SubmitError = "timeout" };
        XrplClient client = await ConnectedAsync(node);
        var (blob, _) = await client.GetSignedTx(Payment(), autofill: true, Payer);

        TransactionOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(
            () => client.SubmitRequest(blob, failHard: false).WaitAsync(Limit));

        Assert.AreEqual(HashLedger.HashSignedTx(blob), unknown.Hash);
        Assert.AreEqual(Autofilled, unknown.LastLedgerSequence);
        Assert.AreEqual(0u, unknown.MinLedger);
        await client.Disconnect();
    }

    /// <summary>Said once: not an unknown outcome inside another, and with the ledger that the waiting method has read.</summary>
    [TestMethod]
    public async Task AWaitingMethodSaysUnknownOnce()
    {
        using FakeNode node = new FakeNode { SubmitError = "timeout" };
        XrplClient client = await ConnectedAsync(node);

        TransactionOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(
            () => client.SubmitAndWait(Payment(), Payer).WaitAsync(Limit));

        Assert.IsInstanceOfType<RippledException>(unknown.InnerException);
        Assert.AreEqual(Validated, unknown.MinLedger);
        await client.Disconnect();
    }

    [TestMethod]
    [DataRow("Submit")]
    [DataRow("SubmitMulti")]
    [DataRow("SubmitMultiBatch")]
    public async Task ARefusalOfTheBytesStaysARippledException(string method)
    {
        using FakeNode node = new FakeNode { SubmitError = "invalidTransaction" };
        XrplClient client = await ConnectedAsync(node);

        await Assert.ThrowsExactlyAsync<RippledException>(() => SubmitBy(client, method).WaitAsync(Limit));
        await Assert.ThrowsExactlyAsync<RippledException>(() => client.SubmitAndWait(Payment(), Payer).WaitAsync(Limit));
        await client.Disconnect();
    }

    [TestMethod]
    public async Task ACancellationOfTheCallerStaysACancellation()
    {
        using FakeNode node = new FakeNode { SilentSubmit = true };
        XrplClient client = await ConnectedAsync(node);
        using CancellationTokenSource cancel = new CancellationTokenSource();

        Task<Submit> call = client.Submit(Payment(), Payer, cancellationToken: cancel.Token);
        await node.Submitted.Task.WaitAsync(Limit);
        cancel.Cancel();

        try
        {
            await call.WaitAsync(Limit);
            Assert.Fail("The cancelled call succeeded.");
        }
        catch (OperationCanceledException)
        {
        }

        await client.Disconnect();
    }

    [TestMethod]
    public async Task ASuccessIsReturned()
    {
        using FakeNode node = new FakeNode();
        XrplClient client = await ConnectedAsync(node);

        Submit submitted = await client.Submit(Payment(), Payer).WaitAsync(Limit);
        TransactionSummary summary = await client.SubmitAndWait(Payment(), Payer).WaitAsync(Limit);

        Assert.AreEqual("tesSUCCESS", submitted.EngineResult);
        Assert.IsTrue(summary.Validated);
        await client.Disconnect();
    }

    [TestMethod]
    public async Task ATecIsAFailureThatReachedALedger()
    {
        using FakeNode node = new FakeNode { EngineResult = "tecPATH_DRY", TransactionResult = "tecPATH_DRY" };
        XrplClient client = await ConnectedAsync(node);

        TransactionFailedException failed = await Assert.ThrowsExactlyAsync<TransactionFailedException>(
            () => client.SubmitAndWait(Payment(), Payer).WaitAsync(Limit));

        Assert.IsTrue(failed.ReachedLedger);
        await client.Disconnect();
    }

    [TestMethod]
    public async Task ARefusalUnderFailHardIsReportedAtOnce()
    {
        using FakeNode node = new FakeNode { EngineResult = "tefBAD_AUTH", NotFound = int.MaxValue };
        XrplClient client = await ConnectedAsync(node);

        TransactionFailedException failed = await Assert.ThrowsExactlyAsync<TransactionFailedException>(
            () => client.SubmitAndWait(Payment(), Payer, failHard: true).WaitAsync(Limit));

        Assert.IsFalse(failed.ReachedLedger);
        Assert.HasCount(1, node.Sent("tx"));
        await client.Disconnect();
    }

    /// <summary>Two answers over the one connection of a real client are the proof, without a ledger being asked.</summary>
    [TestMethod]
    public async Task TwoAnswersWithSearchedAllOverOneConnectionExpire()
    {
        using FakeNode node = new FakeNode { NotFound = int.MaxValue, SearchedAll = true, Later = 130 };
        XrplClient client = await ConnectedAsync(node);
        await client.GetLedgerIndex();

        TransactionExpiredException expired = await Assert.ThrowsExactlyAsync<TransactionExpiredException>(
            () => client.WaitForTransactionOutcome(new string('A', 64), 101, 100).WaitAsync(Limit));

        Assert.IsTrue(expired.SearchedAll);
        Assert.HasCount(2, node.Sent("tx"));
        Assert.IsEmpty(node.Sent("transaction_entry"));
        await client.Disconnect();
    }

    /// <summary>
    /// The node can leave the end of a ledger's list of transactions out without a word, so the ledger is asked for the
    /// transaction too.
    /// </summary>
    [TestMethod]
    public async Task ALedgerThatFindsWhatItsListLacksIsNoExpiry()
    {
        // Validated past the last ledger of the transaction, and not so far that the wait gives up.
        using FakeNode node = new FakeNode { NotFound = 1, EntryError = null, Later = 103 };
        XrplClient client = await ConnectedAsync(node);
        await client.GetLedgerIndex();

        TransactionSummary summary = await client.WaitForTransactionOutcome(new string('A', 64), 101, 100).WaitAsync(Limit);

        Assert.IsTrue(summary.Validated);
        await client.Disconnect();
    }

    /// <summary>The ordinary expiry: every ledger of the range is asked, by its hash, and none has the transaction.</summary>
    [TestMethod]
    public async Task ATransactionInNoLedgerOfTheRangeExpires()
    {
        using FakeNode node = new FakeNode { NotFound = int.MaxValue, Later = 130 };
        XrplClient client = await ConnectedAsync(node);
        await client.GetLedgerIndex();

        await Assert.ThrowsExactlyAsync<TransactionExpiredException>(
            () => client.WaitForTransactionOutcome(new string('A', 64), 101, 100).WaitAsync(Limit));

        await client.Disconnect();
    }

    [TestMethod]
    public async Task ALedgerIsAskedForTheTransactionByItsHash()
    {
        using FakeNode node = new FakeNode { NotFound = int.MaxValue, Later = 130 };
        XrplClient client = await ConnectedAsync(node);
        await client.GetLedgerIndex();

        await Assert.ThrowsExactlyAsync<TransactionExpiredException>(
            () => client.WaitForTransactionOutcome(new string('A', 64), 101, 100).WaitAsync(Limit));

        JsonElement[] asked = node.Sent("transaction_entry");
        Assert.HasCount(2, asked);
        Assert.AreEqual(LedgerHash, asked[0].GetProperty("ledger_hash").GetString());
        Assert.IsFalse(asked[0].TryGetProperty("ledger_index", out _));
        await client.Disconnect();
    }

    /// <summary>An answer about a ledger that is not validated there, or that the server does not have, proves nothing.</summary>
    [TestMethod]
    [DataRow("transactionNotFound", false)]
    [DataRow("lgrNotFound", true)]
    [DataRow("unknownCmd", true)]
    public async Task ALedgerThatCannotBeAskedLeavesTheOutcomeUnknown(string error, bool validated)
    {
        using FakeNode node = new FakeNode { NotFound = int.MaxValue, Later = 130, EntryError = error, EntryValidated = validated };
        XrplClient client = await ConnectedAsync(node);
        await client.GetLedgerIndex();

        await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(
            () => client.WaitForTransactionOutcome(new string('A', 64), 101, 100).WaitAsync(Limit));

        await client.Disconnect();
    }
}
