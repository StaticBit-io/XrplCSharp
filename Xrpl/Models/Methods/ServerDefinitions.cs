using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

// https://xrpl.org/docs/references/http-websocket-apis/public-api-methods/server-info-methods/server_definitions

namespace Xrpl.Models.Methods
{
    /// <summary>
    /// The <c>server_definitions</c> method retrieves the definition enums used by the
    /// server in its binary serialization format. These include field definitions,
    /// transaction types, ledger entry types, transaction results, and type codes.
    /// </summary>
    public class ServerDefinitionsRequest : BaseRequest
    {
        public ServerDefinitionsRequest()
        {
            Command = "server_definitions";
        }

        /// <summary>
        /// (Optional) A hash value. If the hash matches the server's current definitions,
        /// the server returns an empty result, saving bandwidth.
        /// </summary>
        [JsonPropertyName("hash")]
        public string Hash { get; set; }
    }

    /// <summary>
    /// Response expected from a <see cref="ServerDefinitionsRequest"/>.
    /// </summary>
    public class ServerDefinitionsResponse : BaseMethodResult
    {
        /// <summary>
        /// An array of field definitions used in binary serialization.
        /// Each element is an array of [field_name, field_info_object].
        /// Uses JsonElement for flexibility since the structure is complex.
        /// </summary>
        [JsonPropertyName("FIELDS")]
        public JsonElement? Fields { get; set; }

        /// <summary>
        /// A mapping of ledger entry type names to their numeric codes.
        /// </summary>
        [JsonPropertyName("LEDGER_ENTRY_TYPES")]
        public Dictionary<string, int> LedgerEntryTypes { get; set; }

        /// <summary>
        /// A mapping of transaction result names to their numeric codes.
        /// </summary>
        [JsonPropertyName("TRANSACTION_RESULTS")]
        public Dictionary<string, int> TransactionResults { get; set; }

        /// <summary>
        /// A mapping of transaction type names to their numeric codes.
        /// </summary>
        [JsonPropertyName("TRANSACTION_TYPES")]
        public Dictionary<string, int> TransactionTypes { get; set; }

        /// <summary>
        /// A mapping of serialization type names to their numeric codes.
        /// </summary>
        [JsonPropertyName("TYPES")]
        public Dictionary<string, int> Types { get; set; }

        /// <summary>
        /// Transaction type name to the fields of its format. The extra <c>common</c> key lists the
        /// fields shared by every transaction; the per-type lists omit them. Added in rippled 3.3.0.
        /// </summary>
        [JsonPropertyName("TRANSACTION_FORMATS")]
        public Dictionary<string, List<ServerDefinitionsFormatField>> TransactionFormats { get; set; }

        /// <summary>
        /// Ledger entry type name to the fields of its format. The extra <c>common</c> key lists the
        /// fields shared by every ledger entry; the per-type lists omit them. Added in rippled 3.3.0.
        /// </summary>
        [JsonPropertyName("LEDGER_ENTRY_FORMATS")]
        public Dictionary<string, List<ServerDefinitionsFormatField>> LedgerEntryFormats { get; set; }

        /// <summary>
        /// Transaction type name to its supported flags (flag name to value). Added in rippled 3.3.0.
        /// </summary>
        [JsonPropertyName("TRANSACTION_FLAGS")]
        public Dictionary<string, Dictionary<string, uint>> TransactionFlags { get; set; }

        /// <summary>
        /// Ledger entry type name to its flags (flag name to value). Added in rippled 3.3.0.
        /// </summary>
        [JsonPropertyName("LEDGER_ENTRY_FLAGS")]
        public Dictionary<string, Dictionary<string, uint>> LedgerEntryFlags { get; set; }

        /// <summary>
        /// AccountSet <c>asf</c> flag name to its numeric value. Added in rippled 3.3.0.
        /// </summary>
        [JsonPropertyName("ACCOUNT_SET_FLAGS")]
        public Dictionary<string, uint> AccountSetFlags { get; set; }

        /// <summary>
        /// A hash value representing the current definitions.
        /// Can be passed in a subsequent request to avoid re-downloading unchanged definitions.
        /// </summary>
        [JsonPropertyName("hash")]
        public string Hash { get; set; }
    }

    /// <summary>
    /// One field of a transaction or ledger entry format in <c>server_definitions</c>.
    /// </summary>
    public class ServerDefinitionsFormatField
    {
        /// <summary>The field name, for example <c>Account</c>.</summary>
        [JsonPropertyName("name")]
        public string Name { get; set; }

        /// <summary>Whether the field is required, optional or must not hold its default value.</summary>
        [JsonPropertyName("optionality")]
        public ServerDefinitionsOptionality Optionality { get; set; }
    }

    /// <summary>
    /// The <c>optionality</c> of a format field, mirroring rippled's <c>SOEStyle</c>.
    /// </summary>
    public enum ServerDefinitionsOptionality
    {
        /// <summary>The field must be present (<c>soeREQUIRED</c>).</summary>
        Required = 0,

        /// <summary>The field may be absent or present with its default value (<c>soeOPTIONAL</c>).</summary>
        Optional = 1,

        /// <summary>The field may be absent, and when present must not hold its default value (<c>soeDEFAULT</c>).</summary>
        Default = 2,
    }
}
