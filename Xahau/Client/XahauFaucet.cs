using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Models.Common;
using Xahau.Models.Methods;

using Xrpl.AddressCodec;
using Xrpl.Client.Exceptions;

namespace Xahau.Client;

/// <summary>An account that the faucet has funded.</summary>
/// <param name="Address">The account.</param>
/// <param name="Balance">Its balance in XAH in the validated ledger in which it was seen to have grown.</param>
public sealed record XahauFaucetResult(string Address, XahauAmount Balance);

/// <summary>The faucet did not fund the account, or it is not known whether it will.</summary>
public sealed class XahauFaucetException : XrplException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What happened.</param>
    /// <param name="innerException">What went wrong, if something did.</param>
    public XahauFaucetException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>Test XAH from the faucet of the public test network.</summary>
/// <remarks>
/// The request is the one that the documentation of Xahau describes for programs: <c>POST https://xahau-test.net/accounts</c>
/// with the address in <c>destination</c>. The faucet is a service of others, with limits of its own that are not documented.
/// </remarks>
public static class XahauFaucet
{
    private const string Url = "https://xahau-test.net/accounts";

    // An answer is some hundred bytes.
    private const int MaxAnswerBytes = 64 * 1024;

    private const string Asked = "The faucet has been asked, so the XAH can still arrive.";

    private static readonly TimeSpan RequestLimit = TimeSpan.FromSeconds(30);

    private static readonly HttpClient Shared = new();

    /// <summary>Asks the faucet to fund an account and waits until a validated ledger shows a higher balance.</summary>
    /// <param name="client">A client of <see cref="XahauNetwork.Testnet"/>.</param>
    /// <param name="address">The classic address of the account. It need not exist yet. No key goes to the faucet.</param>
    /// <param name="httpClient">The client for the request to the faucet; by default one that the library shares.</param>
    /// <param name="cancellationToken">Gives up. A request that has been sent can still be carried out.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">
    /// The client is for another network than the test network, or <paramref name="address"/> is not a classic address.
    /// Nothing was sent.
    /// </exception>
    /// <exception cref="XahauFaucetException">
    /// The faucet refused or could not be reached, or the balance had not grown after a minute. In the last case the XAH can
    /// still arrive.
    /// </exception>
    public static Task<XahauFaucetResult> FundAsync(
        this IXahauClient client, string address, HttpClient? httpClient = null, CancellationToken cancellationToken = default)
        => FundAsync(client, address, httpClient ?? Shared, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), cancellationToken);

    internal static async Task<XahauFaucetResult> FundAsync(
        IXahauClient client, string address, HttpClient http, TimeSpan interval, TimeSpan limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(address);
        if (client.Network != XahauNetwork.Testnet)
        {
            throw new ArgumentException(
                $"There is a faucet for the test network only, and the client is for {client.Network}.", nameof(client));
        }
        // The value stays out of the message: somebody may have given a seed.
        if (!XrplCodec.IsValidClassicAddress(address))
            throw new ArgumentException("That is not a classic address.", nameof(address));

        long before = await DropsAsync(client, address, cancellationToken).ConfigureAwait(false);
        await RequestAsync(http, address, cancellationToken).ConfigureAwait(false);

        try
        {
            DateTimeOffset deadline = DateTimeOffset.UtcNow + limit;
            while (true)
            {
                long now = await DropsAsync(client, address, cancellationToken).ConfigureAwait(false);
                if (now > before)
                    return new XahauFaucetResult(address, XahauAmount.Native(now));
                if (DateTimeOffset.UtcNow >= deadline)
                {
                    throw new XahauFaucetException(
                        $"The balance of {address} had not grown after {limit.TotalSeconds} seconds. {Asked}");
                }
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException($"Cancelled. {Asked}", error, cancellationToken);
        }
        catch (Exception error) when (error is not XahauFaucetException)
        {
            throw new XahauFaucetException($"The balance of {address} cannot be read: {error.Message} {Asked}", error);
        }
    }

    private static async Task RequestAsync(HttpClient http, string address, CancellationToken cancellationToken)
    {
        string body;
        // Its own limit: that of the client does not cover the reading of the answer here, and the client can be the caller's.
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestLimit);
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Post, Url)
            {
                Content = new StringContent(
                    new JsonObject { ["destination"] = address }.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            using HttpResponseMessage response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new XahauFaucetException($"The faucet has been asked and answered with HTTP {(int)response.StatusCode}.");

            using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            byte[] buffer = new byte[MaxAnswerBytes + 1];
            int length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, timeout.Token)
                .ConfigureAwait(false);
            if (length > MaxAnswerBytes)
                throw new XahauFaucetException($"The answer of the faucet is too long. {Asked}");
            body = Encoding.UTF8.GetString(buffer, 0, length);
        }
        catch (Exception error) when (error is HttpRequestException or IOException
            || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new XahauFaucetException(
                $"The faucet cannot be reached, or its answer was lost, so it may have been asked: {error.Message}", error);
        }
        catch (OperationCanceledException error)
        {
            throw new OperationCanceledException(
                "Cancelled while the faucet was asked: the XAH can still arrive.", error, cancellationToken);
        }

        // The answer can hold the secret of an account that the faucet has made, so nothing of it is repeated.
        string? funded;
        try
        {
            funded = JsonNode.Parse(body)?["account"]?["classicAddress"]?.GetValue<string>();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new XahauFaucetException($"The answer of the faucet is not the expected JSON. {Asked}");
        }
        if (funded is not null && funded != address)
            throw new XahauFaucetException($"The faucet funded another account than {address}.");
    }

    private static async Task<long> DropsAsync(IXahauClient client, string address, CancellationToken cancellationToken)
    {
        try
        {
            XahauResponse<AccountInfoResponse> response = await client.Request<AccountInfoResponse>(
                new AccountInfoRequest { Account = address, Ledger = XahauLedgerSpecifier.Validated }, cancellationToken)
                .ConfigureAwait(false);
            return AccountAnswer.Read(response, address).Balance is XahauAmount balance && balance.TryGetDrops(out long drops)
                ? drops
                : throw FeeEstimate.Missing(response, "account_info", "account_data.Balance");
        }
        catch (XahauNodeException error) when (AccountAnswer.SaysMissing(error, address, mayBeUnnamed: true))
        {
            return 0;
        }
    }
}
