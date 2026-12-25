using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Json;

using Xrpl.Client.Exceptions;

using TimeoutException = Xrpl.Client.Exceptions.TimeoutException;

namespace Xahau.Examples.Explorer;

/// <summary>
/// Sends one request at a time to a node that is somebody else's. There is a pause before each, which grows when the
/// node says that its limit is reached and shrinks again while it does not, and a growing wait when the node is busy or
/// the connection is lost.
/// </summary>
internal sealed partial class NodeReader
{
    private const int Attempts = 8;

    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(10);

    private readonly IXahauClient _client;
    private readonly TimeSpan _delay;

    private TimeSpan _pause;

    internal NodeReader(IXahauClient client, TimeSpan delay)
    {
        _client = client;
        _delay = delay;
        _pause = delay;
    }

    internal long Requests { get; private set; }

    internal long BackOffs { get; private set; }

    /// <returns>The result as the node wrote it, or <c>null</c> when the node does not have the ledger.</returns>
    internal async Task<XahauRawJson?> ReadAsync(XahauRequest request, CancellationToken cancellationToken)
    {
        TimeSpan wait = TimeSpan.FromSeconds(1);
        for (int attempt = 1; ; attempt++)
        {
            await Task.Delay(_pause, cancellationToken);
            try
            {
                Requests++;
                XahauResponse<XahauRawJson> response = await _client.Request<XahauRawJson>(request, cancellationToken);
                if (response.Warning == "load")
                {
                    BackOffs++;
                    await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
                }
                TimeSpan shorter = _pause * 0.9;
                _pause = shorter > _delay ? shorter : _delay;
                return response.Result;
            }
            catch (XahauNodeException error) when (error.Error == "lgrNotFound")
            {
                return null;
            }
            catch (Exception error) when (attempt < Attempts && IsPassing(error))
            {
                BackOffs++;
                TimeSpan now = wait;
                // A limit of requests is not passed by asking again: the next ones come further apart.
                if (RetryHint().Match(error.Message) is { Success: true } hint)
                {
                    TimeSpan longer = _pause * 1.5 + TimeSpan.FromMilliseconds(500);
                    _pause = longer < LongestPause ? longer : LongestPause;
                    now = TimeSpan.FromMilliseconds(double.Parse(hint.Groups[1].Value, CultureInfo.InvariantCulture) + 500);
                }
                Console.Error.WriteLine($"{error.Message} - waiting {now.TotalSeconds:0.0} s");
                await Task.Delay(now, cancellationToken);
                wait = wait * 2 < LongestWait ? wait * 2 : LongestWait;
                if (error is NotConnectedException)
                    await _client.Connect(cancellationToken);
            }
        }
    }

    private static bool IsPassing(Exception error)
        => error is XahauNodeException { Error: "slowDown" or "tooBusy" or "noNetwork" or "noCurrent" }
            or TimeoutException or DisconnectedException or NotConnectedException;

    // As the public node of mainnet words it: "... retry in ~6789ms".
    [GeneratedRegex(@"retry in ~?(\d+)\s*ms")]
    private static partial Regex RetryHint();
}
