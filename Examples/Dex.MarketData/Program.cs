using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;
using Xrpl.Examples.DexMarketData;
using Xrpl.Models.Subscriptions;
using Xrpl.Utils;

// Reads the XRP/RLUSD market of mainnet by default. Override with environment variables:
// RIPPLED_WS, TOKEN (a code or a name such as RLUSD), ISSUER, DOMAIN_ID, LEDGERS.
string server = Environment.GetEnvironmentVariable("RIPPLED_WS") ?? "wss://s1.ripple.com/";
string token = Environment.GetEnvironmentVariable("TOKEN") ?? "RLUSD";
string issuer = Environment.GetEnvironmentVariable("ISSUER") ?? "rMxCKbEDwqr76QuheSUMdEGf4B9xJ8m5De";
string? domainId = Environment.GetEnvironmentVariable("DOMAIN_ID");
int ledgers = int.TryParse(Environment.GetEnvironmentVariable("LEDGERS"), out int n) ? n : 3;

using CancellationTokenSource cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

using XrplClient client = new XrplClient(server);
try
{
    await client.Connect(cancellation.Token);

    // A name such as RLUSD is not a wire code: encode it the way wallets and explorers decode it.
    DexMarketReader reader = new DexMarketReader(client, CurrencyCodec.Encode(token), issuer, domainId);
    string market = $"XRP/{token}" + (domainId is null ? string.Empty : $" in domain {domainId}");

    Console.WriteLine($"Asks of {market} at the last validated ledger:");
    IReadOnlyList<BookLevel> asks = await reader.ReadAsksAsync(10, cancellation.Token);
    foreach (BookLevel level in asks)
        Console.WriteLine($"  {level.Gets,20:0.######} {token} for {level.PaysXrp,16:0.######} XRP  @ {level.PriceXrp:0.########} XRP");

    Console.WriteLine();
    Console.WriteLine("Candle of the last validated ledger:");
    PrintCandle(await reader.ReadLastCandleAsync(cancellation.Token));

    Console.WriteLine();
    Console.WriteLine($"Candles of the next {ledgers} ledgers:");
    await reader.WatchCandlesAsync(
        ledgers,
        (ledgerIndex, candle) =>
        {
            Console.Write($"  ledger {ledgerIndex}: ");
            PrintCandle(candle);
        },
        TimeSpan.FromSeconds(10 * ledgers + 30),
        cancellation.Token);
}
catch (Exception ex) when (ex is not OperationCanceledException)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    Environment.ExitCode = 1;
}
finally
{
    await client.Disconnect();
}

// Rates are currency A per one unit of currency B, so the price in XRP depends on which side XRP is.
static void PrintCandle(BookChange? candle)
{
    if (candle is null)
    {
        Console.WriteLine("no trades");
        return;
    }

    string open = ToXrpPerToken(candle, candle.Open);
    string high = ToXrpPerToken(candle, candle.IsXrpA ? candle.High : candle.Low);
    string low = ToXrpPerToken(candle, candle.IsXrpA ? candle.Low : candle.High);
    string close = ToXrpPerToken(candle, candle.Close);
    string xrpVolume = DropsToXrp(candle.IsXrpA ? candle.VolumeA : candle.VolumeB);
    string tokenVolume = candle.IsXrpA ? candle.VolumeB : candle.VolumeA;

    Console.WriteLine($"open {open} high {high} low {low} close {close} XRP; volume {xrpVolume} XRP / {tokenVolume}");
}

// book_changes gives XRP in drops: a rate with XRP as currency A is drops per token, and with XRP
// as currency B tokens per drop.
static string ToXrpPerToken(BookChange candle, string rate)
{
    if (!decimal.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value) || value == 0)
        return rate;

    decimal xrpPerToken = candle.IsXrpA ? value / 1_000_000m : 1m / (value * 1_000_000m);
    return xrpPerToken.ToString("0.########", CultureInfo.InvariantCulture);
}

static string DropsToXrp(string drops) =>
    (decimal.Parse(drops, NumberStyles.Float, CultureInfo.InvariantCulture) / 1_000_000m).ToString("0.######", CultureInfo.InvariantCulture);
