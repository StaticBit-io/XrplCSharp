using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Amounts;
using Xrpl.Sugar;
using Xrpl.Wallet;

using static Xrpl.Models.Common.Common;

namespace XrplTests.Xrpl.Amounts;

/// <summary>A payment given to the engine as plain values, without the transaction model.</summary>
[TestClass]
public class TestUPaymentOrder
{
    private static readonly IssuedCurrency Xrp = new IssuedCurrency { Currency = "XRP" };

    [TestMethod]
    public void TestUWithoutAFeePayer_TheSenderKeepsTheFeeBesideTheReserve()
    {
        string sender = XrplWallet.Generate().ClassicAddress;
        string destination = XrplWallet.Generate().ClassicAddress;
        DexSnapshot snapshot = new DexSnapshot
        {
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new[]
            {
                new DexAccount { Address = sender, Balance = 11_500_000, Sequence = 1 },
                new DexAccount { Address = destination, Balance = 10_000_000, Sequence = 1 },
            },
        };

        // The sender holds the amount and 1.5 XRP: enough for the reserve of 1 XRP, not for the fee of 2.
        PaymentFlow.PaymentOrder order = new PaymentFlow.PaymentOrder
        {
            Account = sender,
            Destination = destination,
            Amount = XrplAmount.Parse(Xrp, "10000000"),
            Fee = 2_000_000,
            Sequence = 1,
        };

        Assert.AreEqual("tecUNFUNDED_PAYMENT", PaymentFlow.Run(snapshot, order, new LedgerRules()).EngineResult);
    }
}
