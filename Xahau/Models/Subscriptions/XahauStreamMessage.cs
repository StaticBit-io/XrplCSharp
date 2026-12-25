using System.Text.Json.Serialization;

using Xahau.Json;

namespace Xahau.Models.Subscriptions;

/// <summary>What keeps the message it was read from.</summary>
internal interface IStreamMessage
{
    void Keep(XahauRawJson raw);
}

/// <summary>A message that a node sends because of a subscription. A member that it did not send is <c>null</c>.</summary>
public abstract class XahauStreamMessage : IStreamMessage
{
    private protected XahauStreamMessage()
    {
    }

    /// <summary>The kind of message, as the node named it.</summary>
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    /// <summary>The whole message as it came, with members this library does not know. Empty for one made in a test.</summary>
    [JsonIgnore]
    public XahauRawJson Raw { get; internal set; }

    void IStreamMessage.Keep(XahauRawJson raw) => Raw = raw;
}

/// <summary>A message of a kind that this version of the library does not know.</summary>
public sealed class UnknownStream : XahauStreamMessage
{
}
