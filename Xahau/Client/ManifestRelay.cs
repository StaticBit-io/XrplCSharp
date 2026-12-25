using System;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Wallet;

namespace Xahau.Client;

/// <summary>Puts the manifest of a validator or publisher on the ledger with a <c>SetManifest</c>.</summary>
public static class ManifestRelay
{
    /// <summary>Not written yet.</summary>
    public static XahauSignature Build(string manifestBase64, XahauNetwork network, ulong baseFeeDrops)
        => throw new NotImplementedException();

    /// <summary>Not written yet.</summary>
    public static Task<XahauSubmitResult> SubmitAndWait(
        IXahauClient client, string manifestBase64, TimeSpan timeout, CancellationToken cancellationToken)
        => throw new NotImplementedException();

    internal static Task<XahauSubmitResult> SubmitAndWaitAsync(
        IXahauClient client, string manifestBase64, TimeSpan timeout, TimeSpan interval, CancellationToken cancellationToken)
        => throw new NotImplementedException();
}
