using System;
using System.Text;
using System.Text.Json.Nodes;

using XahauXpopTool;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// Proofs for <c>Import</c> that the stand accepts. They are made when a test runs, because a validator list expires.
    /// </summary>
    internal static class XpopFixtures
    {
        /// <summary>Signs a transaction of the XRP Ledger for <see cref="Create(JsonObject, string)"/>.</summary>
        /// <param name="innerTransaction">
        /// The transaction. The node wants <c>OperationLimit</c> to be its own network id, 21337, no <c>NetworkID</c>, no
        /// ticket, a fee above zero, and a <c>Sequence</c> above that of the last import of the account.
        /// </param>
        /// <param name="secret">The seed that signs the <c>Import</c> too: the node compares the two public keys.</param>
        internal static JsonObject Sign(JsonObject innerTransaction, string secret) => XpopBuilder.Sign(innerTransaction, secret);

        /// <summary>Makes a proof whose validator list is valid for a year from now.</summary>
        /// <param name="innerTransaction">The signed transaction.</param>
        /// <param name="innerResult">Its result on the XRP Ledger, such as <c>tesSUCCESS</c>.</param>
        /// <returns>The proof in hex, as the field <c>Blob</c> takes it.</returns>
        internal static string Create(JsonObject innerTransaction, string innerResult)
            => Create(innerTransaction, innerResult, DateTimeOffset.UtcNow.AddYears(1));

        /// <summary>Makes a proof whose validator list expires at a time of choice.</summary>
        internal static string Create(JsonObject innerTransaction, string innerResult, DateTimeOffset listExpires)
            => Convert.ToHexString(Encoding.UTF8.GetBytes(
                XpopBuilder.Build(innerTransaction, innerResult, listExpires).ToJsonString()));
    }
}
