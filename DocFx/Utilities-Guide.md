# Utilities

## Overview

The SDK ships small helpers for the conversions every integration needs: ledger time, currency codes, XRP and token amounts, hashes and object IDs, and addresses. This page lists them with one example each, so you do not have to write your own Ripple-epoch constant or currency encoder. The last section shows how to read a DEX market.

| Task | Helper | Namespace |
|------|--------|-----------|
| Ledger time to and from a date | `DateTimeUtils` | `Xrpl.Utils` |
| Check, encode and display a currency code | `CurrencyCodec` | `Xrpl.Utils` |
| Build an XRP or token amount | `Currency.FromXrp`, `FromDrops`, `FromIssued` | `Xrpl.Models.Common` |
| XRP to drops with explicit rounding | `XrpConversion.ToDrops` | `Xrpl.Utils` |
| Exact amount arithmetic | `XrplAmount` | `Xrpl.Amounts` |
| Transaction and object IDs | `HashLedger`, `Hashes` | `Xrpl.Utils.Hashes` |
| Address checks and X-addresses | `XrplCodec`, `XrplAddressCodec`, `Utilities` | `Xrpl.AddressCodec`, `Xrpl.Utils` |

## Ledger Time

The ledger counts time in whole seconds since the Ripple epoch, 2000-01-01T00:00:00Z (`DateTimeUtils.RippleEpoch`). Fields such as `Expiration` and `CloseTime` hold that number as a `uint`.

```csharp
using Xrpl.Utils;

uint expiration = DateTimeUtils.ToRippleTime(DateTimeOffset.UtcNow.AddHours(1));
DateTimeOffset closeTime = DateTimeUtils.FromRippleTime(815_000_000);
```

- `ToRippleTime` rounds down to a whole second, so a deadline is never later than the instant you asked for. A time before the epoch gives 0, and one after year 2136 gives `uint.MaxValue`.
- `ToRippleTime(DateTime)` converts a `Local` value to UTC first and takes an `Unspecified` one as UTC.
- `FromRippleTime` converts every `uint`. It throws `ArgumentOutOfRangeException` only for a value outside the range of `DateTimeOffset`.

## Currency Codes

A token's currency is either a standard code of three characters, such as `USD`, or 40 hex digits. A longer name, such as `RLUSD`, is written into those 40 hex digits; wallets and explorers decode it back to the name. `CurrencyCodec` applies the rules rippled and xrpl.org define:

```csharp
using Xrpl.Utils;

string wire = CurrencyCodec.Encode("RLUSD");     // "524C555344000000000000000000000000000000"
string usd = CurrencyCodec.Encode("USD");        // "USD"
string name = CurrencyCodec.ToDisplay(wire);     // "RLUSD"

if (!CurrencyCodec.TryEncode(userInput, out string code, out string error))
{
    Console.WriteLine(error);   // why the code is refused
}
```

- A three-character code takes letters, digits and `<>(){}[]|?!@#$%^&*`, and is case-sensitive.
- `XRP` is reserved for native XRP and is refused, as are the 40-hex codes of all zeroes and of `XRP` in the standard format. `xrp` and `Xrp` are legal token codes.
- A name is 1 to 20 printable ASCII characters, other than three, with no space at either end. Trim user input before you encode it.
- `ToDisplay` shows a nonstandard code as text only when the text encodes back to the same code. A code that holds three letters, for example, stays hex: as text it would read as the standard code of those letters.
- `IsValidWire` checks a code as it comes from the ledger, without encoding it.

`Hashes.CurrencyToHex` uses the same rules but also accepts `XRP` and every 40-hex code, because some fields, such as an Oracle's base asset, name a currency rather than a token, and the ledger stores any 160 bits there. Use `CurrencyCodec.Encode` for trust lines and token amounts.

## XRP and Token Amounts

`Currency.Value` holds whole drops for XRP (1 XRP = 1,000,000 drops) and the token amount for a token. Build amounts with the factories, so the unit is never in doubt:

```csharp
using Xrpl.BinaryCodec.Numbers;
using Xrpl.Models.Common;

Currency fee = Currency.FromDrops(12);
Currency payment = Currency.FromXrp(25.5m);                                         // "25500000"
Currency rlusd = Currency.FromIssued("RLUSD", "rMxCKbEDwqr76QuheSUMdEGf4B9xJ8m5De", 10.5m);

// price * volume is rarely a whole number of drops: say which way to round.
Currency takerGets = Currency.FromXrp(price * volume, NumberRounding.Downward);
```

- `FromXrp(decimal)` and `XrpConversion.ToDrops(decimal)` throw `ValidationException` for a fraction of a drop. The overloads with `NumberRounding` round instead: `Downward` for an amount you give, so you never spend more than computed; `Upward` for an amount you require, so you never accept less.
- XRP amounts range from 0 to 100 billion XRP; anything outside that range throws `ValidationException`.
- `FromIssued` encodes the currency name and checks the issuer address. It rounds the value to the ledger's 16 significant digits, as rippled does.
- For arithmetic that must match the ledger exactly, convert with `XrplAmount.FromCurrency` and see the [Amounts & Offer Crossing guide](Amounts-Guide.md).

## Hashes and Object IDs

```csharp
using Xrpl.Utils.Hashes;

string txId = HashLedger.HashSignedTx(signedBlobHex);
string offerId = Hashes.HashOfferId(account, offerSequence);
string lineId = Hashes.HashTrustline(holder, issuer, "USD");
string rootId = Hashes.HashAccountRoot(account);
```

`HashSignedTx` gives the ID of a signed transaction. `Hashes.HashTx` gives the hash a single signer signs, which is not the transaction ID. Other ID helpers: `HashEscrow`, `HashPaymentChannel`, `HashSignerListId` and `HashCredential`.

## Addresses

```csharp
using Xrpl.AddressCodec;
using Xrpl.Utils;

bool classic = XrplCodec.IsValidClassicAddress("rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh");
bool any = Utilities.IsValidAddress(address);    // classic or X-address

string xAddress = XrplAddressCodec.ClassicAddressToXAddress(classicAddress, tag: 12345, isTest: false);
XrplAddressCodec.CodecAddress decoded = XrplAddressCodec.XAddressToClassicAddress(xAddress);
// decoded.ClassicAddress, decoded.Tag, decoded.Test
```

## Reading a DEX Market

The runnable example [`Examples/Dex.MarketData`](https://github.com/StaticBit-io/XrplCSharp/tree/dev/Examples/Dex.MarketData) reads one XRP/token market three ways:

1. **Order book.** `book_offers` returns the best offers. When an owner cannot fund their whole offer, `TakerGetsFunded` and `TakerPaysFunded` hold the part a taker can actually get; read those first.

   ```csharp
   BookOffers book = await client.BookOffers(new BookOffersRequest
   {
       TakerGets = new TakerAmount { Currency = CurrencyCodec.Encode("RLUSD"), Issuer = issuer },
       TakerPays = new TakerAmount { Currency = "XRP" },
       LedgerIndex = new LedgerIndex(LedgerIndexType.Validated),
   }).Typed();

   foreach (Xrpl.Models.Transactions.Offer offer in book.Offers)
   {
       Currency gets = offer.TakerGetsFunded ?? offer.TakerGets;
       Currency pays = offer.TakerPaysFunded ?? offer.TakerPays;
   }
   ```

2. **Candles.** `book_changes` returns, for each pair traded in a ledger, its open, high, low and close rates and its volumes. A rate is currency A per one unit of currency B, and XRP is given in drops (`XRP_drops`).

   ```csharp
   BookChangesResponse changes = await client.BookChanges(new BookChangesRequest
   {
       LedgerIndex = new LedgerIndex(LedgerIndexType.Validated),
   }).Typed();
   ```

3. **Live candles.** Subscribe to `StreamType.BookChanges` and handle `OnBookChanges`: the node sends the same data for every validated ledger. Some public proxies, such as `xrplcluster.com`, refuse this stream with `notSupported`.

   ```csharp
   client.OnBookChanges += stream => { /* stream.LedgerIndex, stream.Changes */ return Task.CompletedTask; };
   await client.Subscribe(new SubscribeRequest { Streams = new List<StreamType> { StreamType.BookChanges } });
   ```

To read a permissioned domain instead of the open DEX, set `BookOffersRequest.Domain` to the domain ID. `BookChange.Domain` tells which domain a candle belongs to. To quote what a transaction would get from the books, use `DexSnapshot` from the [Amounts & Offer Crossing guide](Amounts-Guide.md#reading-books-from-a-node).

Run the example against mainnet:

```bash
cd Examples/Dex.MarketData
dotnet run
```

Environment variables `RIPPLED_WS`, `TOKEN`, `ISSUER`, `DOMAIN_ID` and `LEDGERS` change the node, the market and how many ledgers to watch.
