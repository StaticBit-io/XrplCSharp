using System;
using System.Text.Json.Nodes;

using Xahau.Client;

using Xrpl.AddressCodec;

namespace Xahau.Models.Methods;

/// <summary>Turns the X-addresses of a request into the classic ones that a node reads.</summary>
internal static class XahauAccounts
{
    /// <summary>Converts the members of <paramref name="json"/> with these names, strings or arrays of strings.</summary>
    internal static void Classic(JsonNode? json, XahauNetwork network, params string[] members)
    {
        if (json is not JsonObject fields)
            return;
        foreach (string member in members)
        {
            if (fields[member] is JsonArray list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (Converted(list[i], network, member) is string address)
                        list[i] = address;
                }
            }
            else if (Converted(fields[member], network, member) is string address)
            {
                fields[member] = address;
            }
        }
    }

    /// <summary>
    /// The classic address for an X-address of the network; <c>null</c> for anything else, which is sent as it is. One of
    /// the other kind of network is among that: the client refuses the whole request for it.
    /// </summary>
    private static string? Converted(JsonNode? node, XahauNetwork network, string member)
    {
        if (node is not JsonValue value || !value.TryGetValue(out string? text)
            || text.Length == 0 || text[0] is not ('X' or 'T') || !XrplAddressCodec.IsValidXAddress(text))
            return null;

        XrplAddressCodec.CodecAddress address = XrplAddressCodec.XAddressToClassicAddress(text);
        if (address.Test != network.IsTest)
            return null;
        if (address.Tag is uint tag)
        {
            throw new ArgumentException(
                $"The X-address in '{member}' has the tag {tag}, which the request has no place for. Give the classic "
                + $"address {address.ClassicAddress} if the tag does not matter.",
                "request");
        }
        return address.ClassicAddress;
    }
}
