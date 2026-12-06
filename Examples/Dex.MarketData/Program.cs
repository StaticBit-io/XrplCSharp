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

const int MaxLedgers = 1_000;
string? ledgersSetting = Environment.GetEnvironmentVariable("LEDGERS");
int ledgers = 3;
if (ledgersSetting is not null
    && (!int.TryParse(ledgersSetting, NumberStyles.None, CultureInfo.InvariantCulture, out ledgers) || ledgers < 1 || ledgers > MaxLedgers))
{
    Console.Error.WriteLine($"error: LEDGERS must be a whole number from 1 to {MaxLedgers}; got '{ledgersSetting}'.");
    return 2;
}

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
    return 0;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    // Ctrl+C: stop without a stack trace. 130 is the shell's code for a SIGINT exit.
    Console.Error.WriteLine("cancelled");
    return 130;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}
finally
{
    await client.Disconnect();
}

// Each figure carries its own unit: a value the example cannot convert is shown as the node sent
// it and marked, rather than labelled as XRP.
static void PrintCandle(BookChange? candle)
{
    if (candle is null)
    {
        Console.WriteLine("no trades");
        return;
    }

    // Rates are currency A per one unit of currency B, so with XRP as B high and low swap places.
    string open = ToXrpPerToken(candle, candle.Open);
    string high = ToXrpPerToken(candle, candle.IsXrpA ? candle.High : candle.Low);
    string low = ToXrpPerToken(candle, candle.IsXrpA ? candle.Low : candle.High);
    string close = ToXrpPerToken(candle, candle.Close);
    string xrpVolume = DropsToXrp(candle.IsXrpA ? candle.VolumeA : candle.VolumeB);
    string tokenVolume = candle.IsXrpA ? candle.VolumeB : candle.VolumeA;

    Console.WriteLine($"open {open}, high {high}, low {low}, close {close}; volume {xrpVolume} / {tokenVolume} tokens");
}

static string ToXrpPerToken(BookChange candle, string rate)
{
    if (!decimal.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value) || value == 0)
        return $"{rate} (raw rate, not converted)";

    decimal xrpPerToken = MarketMath.XrpPerToken(value, candle.IsXrpA);
    return xrpPerToken.ToString("0.########", CultureInfo.InvariantCulture) + " XRP";
}

static string DropsToXrp(string drops)
{
    if (!decimal.TryParse(drops, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value))
        return $"{drops} drops (not converted)";

    return (value / 1_000_000m).ToString("0.######", CultureInfo.InvariantCulture) + " XRP";
}
