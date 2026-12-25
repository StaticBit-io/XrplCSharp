using System;

namespace Xahau.Client;

/// <summary>The one network a client works with.</summary>
/// <remarks>
/// There is no default and no "either of the two": an application for tests that reaches mainnet by mistake has to
/// stop. Two networks are equal when their id and <see cref="IsTest"/> are.
/// </remarks>
public sealed record XahauNetwork
{
    // Transactions of the networks up to here carry no NetworkID, so nothing in them would name the network.
    private const uint LastIdWithoutNetworkId = 1024;

    // A node takes every signature in a transaction that names this network (STTx.cpp:339, Transactor.cpp:1098).
    private const uint IdWithoutSignatures = 65535;

    private const uint MainnetId = 21337;
    private const uint TestnetId = 21338;

    private XahauNetwork(uint id, bool isTest)
    {
        Id = id;
        IsTest = isTest;
    }

    /// <summary>Xahau mainnet, 21337.</summary>
    public static XahauNetwork Mainnet { get; } = new(MainnetId, isTest: false);

    /// <summary>The public testnet of Xahau, 21338.</summary>
    public static XahauNetwork Testnet { get; } = new(TestnetId, isTest: true);

    /// <summary>The <c>network_id</c> that a node of the network reports.</summary>
    public uint Id { get; }

    /// <summary>Whether X-addresses for the network carry the flag "test".</summary>
    public bool IsTest { get; }

    // These two ids are registered to Xahau. Any other one a private network of the XRP Ledger can have too.
    internal bool IdProvesXahau => Id is MainnetId or TestnetId;

    /// <summary>Another network with the native currency XAH, such as a private one.</summary>
    /// <remarks>
    /// <para>
    /// The ids of <see cref="Mainnet"/> and <see cref="Testnet"/> are refused, whatever <paramref name="isTest"/> says.
    /// An application that works with one of them has to name it, so that nobody takes mainnet for a network of his own.
    /// A standalone node that runs with the id of mainnet cannot be told from it: use <see cref="Mainnet"/> there.
    /// </para>
    /// <para>
    /// The node has to name XAH as its <c>native_currency_code</c>, because the id alone does not say that it is one of
    /// Xahau. Behind a gateway that drops this member a custom network cannot be used.
    /// </para>
    /// </remarks>
    /// <param name="id">Its id, above 1024 and not 65535.</param>
    /// <param name="isTest">Whether its X-addresses carry the flag "test".</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="id"/> is 1024 or less, 21337, 21338 or 65535. Transactions for ids up to 1024 do not name their network,
    /// so one signed there could be sent to another. On a network with the id 65535 nodes check no signatures.
    /// </exception>
    public static XahauNetwork Custom(uint id, bool isTest) => id switch
    {
        <= LastIdWithoutNetworkId => throw new ArgumentOutOfRangeException(
            nameof(id), id, $"The id of a network has to be above {LastIdWithoutNetworkId}."),
        MainnetId => throw new ArgumentOutOfRangeException(
            nameof(id), id, $"This is Xahau mainnet. Use {nameof(XahauNetwork)}.{nameof(Mainnet)}."),
        TestnetId => throw new ArgumentOutOfRangeException(
            nameof(id), id, $"This is the testnet of Xahau. Use {nameof(XahauNetwork)}.{nameof(Testnet)}."),
        IdWithoutSignatures => throw new ArgumentOutOfRangeException(
            nameof(id), id, "Nodes of the network 65535 check no signatures, so anybody could send for any account."),
        _ => new XahauNetwork(id, isTest),
    };

    /// <summary>The id, and the name if the network has one.</summary>
    public override string ToString() => Id switch
    {
        MainnetId => $"{Id} (Xahau mainnet)",
        TestnetId => $"{Id} (Xahau testnet)",
        _ => $"{Id} (custom{(IsTest ? ", test" : string.Empty)})",
    };
}
