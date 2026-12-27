using Xrpl.Utils;
using Xrpl.Utils.Hashes;

namespace Xrpl.Amounts
{
    /// <summary>The ids the engine computes, with the functions of this library.</summary>
    internal static class DexIds
    {
        internal static string Offer(string account, uint sequence) => Hashes.HashOfferId(account, sequence);

        internal static string Credential(string subject, string issuer, string typeHex) =>
            Hashes.HashCredential(subject, issuer, typeHex);

        internal static string MptIssuer(string mptIssuanceId) => mptIssuanceId.ParseMPTokenIssuanceID().Issuer;
    }
}
