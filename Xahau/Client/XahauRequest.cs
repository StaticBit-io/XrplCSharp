using System;
using System.Text.Json.Serialization;

namespace Xahau.Client;

/// <summary>A request to a node: a command, and its parameters as the members of a derived class.</summary>
/// <remarks>
/// <para>
/// It is written with <see cref="Json.XahauJsonOptions.Default"/> at the moment it is given to the client, so that one
/// object can be changed and sent again.
/// </para>
/// <para>
/// A derived class must not have members named <c>id</c>, <c>method</c>, <c>admin_user</c> or <c>admin_password</c>. The
/// client gives each request its id and takes the credentials from its options.
/// </para>
/// </remarks>
public abstract class XahauRequest
{
    /// <summary>Creates a request for <paramref name="command"/>.</summary>
    /// <exception cref="ArgumentException"><paramref name="command"/> is null or empty.</exception>
    protected XahauRequest(string command)
    {
        ArgumentException.ThrowIfNullOrEmpty(command);
        Command = command;
    }

    /// <summary>The name of the command.</summary>
    [JsonPropertyName("command")]
    [JsonPropertyOrder(-1)]
    public string Command { get; }
}
