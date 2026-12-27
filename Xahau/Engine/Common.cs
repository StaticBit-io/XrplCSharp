#nullable disable

namespace Xrpl.Models.Common
{
    /// <summary>The twin of the type of the same name of Xrpl, which the files of the engine name.</summary>
    internal static class Common
    {
        /// <summary>A currency with its issuer.</summary>
        internal sealed class IssuedCurrency
        {
            public string Currency { get; set; }

            public string Issuer { get; set; }

            public string MptIssuanceId { get; set; }

            public bool IsXrp() => Issuer is null && MptIssuanceId is null;

            public bool IsMpt() => !string.IsNullOrWhiteSpace(MptIssuanceId);

            public override string ToString() => IsMpt() ? $"MPT:{MptIssuanceId}" : Currency;
        }
    }
}
