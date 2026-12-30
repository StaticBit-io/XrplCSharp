using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Models.Common;
using Xrpl.Models.Transactions;
using Xrpl.Wallet;

namespace Xrpl.X402.Tests.Unit;

[TestClass]
public class WalletSignerTests
{
    /// <summary>Nothing is missing in the payment, so the client needs no connection.</summary>
    [TestMethod]
    public async Task TestUPaymentForXahau_IsNotSigned()
    {
        XrplWallet wallet = XrplWallet.Generate();
        XrplWalletX402Signer signer = new(new XrplClient("ws://127.0.0.1:1"), wallet);
        Payment payment = new()
        {
            Account = wallet.ClassicAddress,
            Destination = XrplWallet.Generate().ClassicAddress,
            Amount = new Currency { CurrencyCode = "XRP", Value = "1000000" },
            Fee = new Currency { CurrencyCode = "XRP", Value = "12" },
            Sequence = 5,
            LastLedgerSequence = 120,
        };
        Assert.IsNotEmpty(await signer.PrepareAndSignAsync(payment));

        payment.NetworkID = 21337;

        await Assert.ThrowsExactlyAsync<ForeignNetworkException>(() => signer.PrepareAndSignAsync(payment));
    }
}
