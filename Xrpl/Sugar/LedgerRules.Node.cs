using System;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;
using Xrpl.Models.Methods;

namespace Xrpl.Sugar
{
    public sealed partial class LedgerRules
    {
        /// <summary>The rules of a call that was given none: the newest ones.</summary>
        internal static LedgerRules WhenNotGiven() => new LedgerRules();

        /// <summary>Reads the amendments from the node.</summary>
        /// <remarks>
        /// The rules come from the <c>feature</c> command, which reports the amendments the
        /// ledger's <c>Amendments</c> object records. A node can also apply amendments listed in
        /// the <c>[features]</c> stanza of its config: they act as presets of its rules without
        /// being enabled on the ledger, and <c>feature</c> reports them as disabled. A standalone
        /// test node started that way runs amendments this method sees as off, and the engine
        /// then differs from it; build the <see cref="LedgerRules"/> by hand for such a node, or
        /// enable the amendments at genesis through the <c>[amendments]</c> stanza. Mainnet,
        /// testnet and devnet enable amendments on the ledger.
        /// </remarks>
        public static async Task<LedgerRules> FromNodeAsync(IXrplClient client, CancellationToken cancellationToken = default)
        {
            if (client == null)
                throw new ArgumentNullException(nameof(client));

            ServerFeatures features = await client
                .ServerFeatures(cancellationToken: cancellationToken)
                .Typed()
                .ConfigureAwait(false);

            return FromFeatures(features);
        }

        /// <summary>
        /// The rules for the amendments a <c>feature</c> response reports enabled, as
        /// <see cref="FromNodeAsync"/> reads them, for a caller that already holds the response.
        /// </summary>
        /// <param name="features">The node's answer to <c>feature</c>.</param>
        /// <remarks>
        /// A retired amendment is on whatever the response says: <c>feature</c> reports the
        /// ledger's state, which a private or standalone ledger may never have changed. Whether the
        /// response names <c>fixCleanup3_5_0</c> at all tells a rippled 3.5.0 node from an older one,
        /// which changes how path finding rounds outside a transaction; rules built by hand cannot
        /// carry that, so build them here when the rules are compared with a node's path finding.
        /// Amendments a node applies from the <c>[features]</c> stanza of its config are not read:
        /// <c>feature</c> reports them disabled, or does not list them at all when the binary marks
        /// them unsupported, as rippled 3.5.0 does <c>MPTokensV2</c>.
        /// </remarks>
        /// <exception cref="ArgumentNullException"><paramref name="features"/> is null.</exception>
        public static LedgerRules FromFeatures(ServerFeatures features)
        {
            if (features == null)
                throw new ArgumentNullException(nameof(features));

            bool Enabled(string name) => features.GetByName(name)?.Value?.Enabled == true;

            return new LedgerRules
            {
                FixCleanup3_1_3 = Enabled("fixCleanup3_1_3"),
                FixCleanup3_2_0 = Enabled("fixCleanup3_2_0"),
                FixCleanup3_3_0 = Enabled("fixCleanup3_3_0"),
                FixCleanup3_4_0 = Enabled("fixCleanup3_4_0"),
                FixCleanup3_5_0 = Enabled("fixCleanup3_5_0"),
                FixCleanup3_5_0Known = features.GetByName("fixCleanup3_5_0") != null,
                LargeNumbers = Enabled("SingleAssetVault") || Enabled("LendingProtocol") || Enabled("MPTokensV2"),
                FixAMMv1_1 = true,
                FixAMMv1_2 = Enabled("fixAMMv1_2"),
                FixAMMv1_3 = Enabled("fixAMMv1_3"),
                MPTokensV2 = Enabled("MPTokensV2"),
                FixReducedOffersV2 = Enabled("fixReducedOffersV2"),
                FixFillOrKill = true,
                LendingProtocolV1_1 = Enabled("LendingProtocolV1_1"),
            };
        }
    }
}
