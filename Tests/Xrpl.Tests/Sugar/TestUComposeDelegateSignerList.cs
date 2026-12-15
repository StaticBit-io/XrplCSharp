using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec;
using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Models.Ledger;
using Xrpl.Models.Methods;
using Xrpl.Sugar;
using Xrpl.Wallet;

namespace XrplTests.Sugar;

/// <summary>
/// rippled checks tx.Signers against the SignerList of the initiator (<c>STTx::getInitiator</c>, rippled #7064):
/// the <c>Delegate</c> when there is one, otherwise the <c>Account</c>.
/// </summary>
[TestClass]
public class TestUComposeDelegateSignerList
{
    private static readonly XrplWallet AccountWallet = XrplWallet.Generate();
    private static readonly XrplWallet DelegateWallet = XrplWallet.Generate();
    private static readonly XrplWallet DelegateSigner1 = XrplWallet.Generate();
    private static readonly XrplWallet DelegateSigner2 = XrplWallet.Generate();
    private static readonly XrplWallet AccountSigner = XrplWallet.Generate();

    private static Dictionary<string, object> Prepared(bool delegated)
    {
        Dictionary<string, object> tx = new Dictionary<string, object>
        {
            ["TransactionType"] = "AccountSet",
            ["Account"] = AccountWallet.ClassicAddress,
            ["Fee"] = "36",
            ["Sequence"] = 7u,
        };
        if (delegated)
            tx["Delegate"] = DelegateWallet.ClassicAddress;
        return tx;
    }

    private static string[] Parts(Dictionary<string, object> prepared, params XrplWallet[] signers)
    {
        string[] parts = new string[signers.Length];
        for (int i = 0; i < signers.Length; i++)
            parts[i] = signers[i].Sign(new Dictionary<string, object>(prepared), multisign: true).TxBlob;
        return parts;
    }

    private static IXrplClient Ledger() => Node.With(new Dictionary<string, LOSignerList>
    {
        [AccountWallet.ClassicAddress] = List(1, AccountSigner),
        [DelegateWallet.ClassicAddress] = List(2, DelegateSigner1, DelegateSigner2),
    });

    [TestMethod]
    public async Task TestUDelegatedTransactionIsComposedAgainstTheDelegateSignerList()
    {
        SignatureResult composed = await Ledger().ComposeSignatures(Parts(Prepared(delegated: true), DelegateSigner1, DelegateSigner2));

        JsonArray signers = XrplBinaryCodec.Decode(composed.TxBlob)["Signers"].AsArray();
        Assert.AreEqual(2, signers.Count);
    }

    [TestMethod]
    public async Task TestUDelegatedTransactionRejectsASignerOfTheAccountOnly()
    {
        ValidationException error = await Assert.ThrowsExactlyAsync<ValidationException>(
            () => Ledger().ComposeSignatures(Parts(Prepared(delegated: true), AccountSigner)));

        StringAssert.Contains(error.Message, "Delegate's SignerList");
    }

    [TestMethod]
    public async Task TestUDelegatedTransactionChecksTheDelegateQuorum()
    {
        ValidationException error = await Assert.ThrowsExactlyAsync<ValidationException>(
            () => Ledger().ComposeSignatures(Parts(Prepared(delegated: true), DelegateSigner1)));

        StringAssert.Contains(error.Message, "Delegate SignerList");
    }

    [TestMethod]
    public async Task TestUTransactionWithoutDelegateUsesTheAccountSignerList()
    {
        SignatureResult composed = await Ledger().ComposeSignatures(Parts(Prepared(delegated: false), AccountSigner));

        Assert.AreEqual(1, XrplBinaryCodec.Decode(composed.TxBlob)["Signers"].AsArray().Count);
    }

    private static LOSignerList List(uint quorum, params XrplWallet[] signers)
    {
        List<SignerEntryWrapper> entries = new List<SignerEntryWrapper>();
        foreach (XrplWallet signer in signers)
            entries.Add(new SignerEntryWrapper { SignerEntry = new SignerEntry { Account = signer.ClassicAddress, SignerWeight = 1 } });
        return new LOSignerList { SignerQuorum = quorum, SignerEntries = entries };
    }

    /// <summary>Answers <c>account_objects</c> with the SignerList of the requested account.</summary>
    public class Node : DispatchProxy
    {
        private Dictionary<string, LOSignerList> _lists;

        public static IXrplClient With(Dictionary<string, LOSignerList> lists)
        {
            IXrplClient proxy = Create<IXrplClient, Node>();
            ((Node)(object)proxy)._lists = lists;
            return proxy;
        }

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            Assert.AreEqual(nameof(IXrplClient.AccountObjects), targetMethod.Name);

            AccountObjectsRequest request = (AccountObjectsRequest)args[0];
            AccountObjects answer = new AccountObjects { AccountObjectList = [] };
            if (_lists.TryGetValue(request.Account, out LOSignerList list))
                answer.AccountObjectList.Add(list);

            return Task.FromResult(new XrplResponse<AccountObjects>(answer, default, null, null, null, null, false));
        }
    }
}
