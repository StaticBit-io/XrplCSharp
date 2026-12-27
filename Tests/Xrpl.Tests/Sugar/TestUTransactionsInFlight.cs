using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Sugar;

namespace XrplTests.Xrpl.Sugar;

/// <summary>What the calls of a client are remembered by, and for how long.</summary>
[TestClass]
public class TestUTransactionsInFlight
{
    private static void Submit(TransactionsInFlight known, string hash)
    {
        using TransactionsInFlight.Call call = known.Begin();
        call.Claim(hash, mustBeNew: true, lastLedger: null);
        call.MayBeSubmitted = true;
    }

    /// <summary>A call waits for its outcome up to a minute and more; what was sent meanwhile is not kept for it.</summary>
    [TestMethod]
    public void ACallThatWaitsForItsOutcomeHoldsBackNothingButItsOwn()
    {
        TransactionsInFlight known = TransactionsInFlight.Of(new XrplClient("ws://127.0.0.1:1"));
        using TransactionsInFlight.Call waiting = known.Begin();
        waiting.Claim("long", mustBeNew: true, lastLedger: null);

        Submit(known, "first");
        Submit(known, "second");

        Assert.AreEqual(1, known.Count);
    }

    /// <summary>A call that has not signed yet can arrive at the bytes of one that is over.</summary>
    [TestMethod]
    public void WhatACallThatHasNotClaimedOverlapsIsKeptForIt()
    {
        TransactionsInFlight known = TransactionsInFlight.Of(new XrplClient("ws://127.0.0.1:1"));
        using TransactionsInFlight.Call waiting = known.Begin();
        waiting.Claim("long", mustBeNew: true, lastLedger: null);
        using TransactionsInFlight.Call filling = known.Begin();

        Submit(known, "first");

        Assert.AreEqual(2, known.Count);
        Assert.ThrowsExactly<DuplicateTransactionException>(() => filling.Claim("first", mustBeNew: true, lastLedger: null));
    }
}
