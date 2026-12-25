using System.Text.Json.Serialization;

namespace Xahau.Models.Methods;

/// <summary><c>random</c>: 256 random bits from the node. The answer is a <see cref="RandomResponse"/>.</summary>
/// <remarks>
/// The node and everything between it and the client see the number. Never make a key or anything secret from it.
/// </remarks>
public sealed class RandomRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public RandomRequest()
        : base("random")
    {
    }
}

/// <summary>The answer to <c>random</c>.</summary>
public sealed class RandomResponse
{
    /// <summary>64 hex digits.</summary>
    [JsonPropertyName("random")]
    public string? Random { get; init; }
}
