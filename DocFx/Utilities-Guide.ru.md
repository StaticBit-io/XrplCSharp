# Утилиты

## Обзор

В SDK есть небольшие помощники для преобразований, которые нужны любой интеграции: время леджера, коды валют, суммы XRP и токенов, хеши и идентификаторы объектов, адреса. На этой странице они перечислены с одним примером для каждого, чтобы не приходилось писать собственную константу эпохи Ripple или кодировщик валют. В последнем разделе показано, как читать рынок DEX.

| Задача | Помощник | Пространство имён |
|--------|----------|-------------------|
| Время леджера в дату и обратно | `DateTimeUtils` | `Xrpl.Utils` |
| Проверка, кодирование и отображение кода валюты | `CurrencyCodec` | `Xrpl.Utils` |
| Сумма XRP или токена | `Currency.FromXrp`, `FromDrops`, `FromIssued` | `Xrpl.Models.Common` |
| XRP в drops с явным округлением | `XrpConversion.ToDrops` | `Xrpl.Utils` |
| Точная арифметика сумм | `XrplAmount` | `Xrpl.Amounts` |
| Идентификаторы транзакций и объектов | `HashLedger`, `Hashes` | `Xrpl.Utils.Hashes` |
| Проверка адресов и X-адреса | `XrplCodec`, `XrplAddressCodec`, `Utilities` | `Xrpl.AddressCodec`, `Xrpl.Utils` |

## Время леджера

Леджер считает время в целых секундах от эпохи Ripple, 2000-01-01T00:00:00Z (`DateTimeUtils.RippleEpoch`). Поля вроде `Expiration` и `CloseTime` хранят это число как `uint`.

```csharp
using Xrpl.Utils;

uint expiration = DateTimeUtils.ToRippleTime(DateTimeOffset.UtcNow.AddHours(1));
DateTimeOffset closeTime = DateTimeUtils.FromRippleTime(815_000_000);
```

- `ToRippleTime` округляет вниз до целой секунды, поэтому срок никогда не оказывается позже запрошенного момента. Время до эпохи даёт 0, после 2136 года — `uint.MaxValue`.
- `ToRippleTime(DateTime)` переводит значение `Local` в UTC, а `Unspecified` считает UTC.
- `FromRippleTime` преобразует любой `uint`. `ArgumentOutOfRangeException` возникает только для значения за пределами диапазона `DateTimeOffset`.

## Коды валют

Валюта токена — это либо стандартный код из трёх символов, например `USD`, либо 40 hex-цифр. Более длинное имя, например `RLUSD`, записывается в эти 40 hex-цифр; кошельки и обозреватели декодируют его обратно в имя. `CurrencyCodec` применяет правила, которые задают rippled и xrpl.org:

```csharp
using Xrpl.Utils;

string wire = CurrencyCodec.Encode("RLUSD");     // "524C555344000000000000000000000000000000"
string usd = CurrencyCodec.Encode("USD");        // "USD"
string name = CurrencyCodec.ToDisplay(wire);     // "RLUSD"

if (!CurrencyCodec.TryEncode(userInput, out string code, out string error))
{
    Console.WriteLine(error);   // почему код отклонён
}
```

- Трёхсимвольный код состоит из букв, цифр и `<>(){}[]|?!@#$%^&*` и чувствителен к регистру.
- `XRP` зарезервирован за нативным XRP и отклоняется, как и 40-hex-коды из одних нулей и `XRP` в стандартном формате. `xrp` и `Xrp` — допустимые коды токенов.
- Имя — от 1 до 20 печатных символов ASCII, кроме длины 3, без пробела в начале и в конце. Пользовательский ввод необходимо обрезать перед кодированием.
- `ToDisplay` показывает нестандартный код текстом, только если этот текст кодируется обратно в тот же код. Например, код с тремя буквами остаётся в hex: текстом он читался бы как стандартный код из тех же букв.
- `IsValidWire` проверяет код в том виде, в каком его отдаёт леджер, без кодирования.

`Hashes.CurrencyToHex` применяет те же правила, но принимает и `XRP`, и любой 40-hex-код: некоторые поля, например базовый актив Oracle, обозначают валюту, а не токен, и леджер хранит в них любые 160 бит. Для линий доверия и сумм токенов рекомендуется `CurrencyCodec.Encode`.

## Суммы XRP и токенов

`Currency.Value` хранит целые drops для XRP (1 XRP = 1 000 000 drops) и сумму токена для токена. Суммы удобнее строить фабриками — тогда единица измерения не вызывает сомнений:

```csharp
using Xrpl.BinaryCodec.Numbers;
using Xrpl.Models.Common;

Currency fee = Currency.FromDrops(12);
Currency payment = Currency.FromXrp(25.5m);                                         // "25500000"
Currency rlusd = Currency.FromIssued("RLUSD", "rMxCKbEDwqr76QuheSUMdEGf4B9xJ8m5De", 10.5m);

// price * volume редко даёт целое число drops: направление округления задаётся явно.
Currency takerGets = Currency.FromXrp(price * volume, NumberRounding.Downward);
```

- `FromXrp(decimal)` и `XrpConversion.ToDrops(decimal)` выбрасывают `ValidationException` для дробной части drop. Перегрузки с `NumberRounding` вместо этого округляют: `Downward` — для суммы, которую вы отдаёте, чтобы не потратить больше рассчитанного; `Upward` — для суммы, которую вы требуете, чтобы не согласиться на меньшее.
- Сумма XRP — от 0 до 100 млрд XRP; всё за пределами этого диапазона выбрасывает `ValidationException`.
- `FromIssued` кодирует имя валюты и проверяет адрес эмитента. Значение округляется до 16 значащих цифр леджера, как это делает rippled.
- Для арифметики, которая должна точно совпадать с леджером, преобразуйте сумму через `XrplAmount.FromCurrency`; подробнее — в [руководстве по суммам и пересечению офферов](Amounts-Guide.ru.md).

## Хеши и идентификаторы объектов

```csharp
using Xrpl.Utils.Hashes;

string txId = HashLedger.HashSignedTx(signedBlobHex);
string offerId = Hashes.HashOfferId(account, offerSequence);
string lineId = Hashes.HashTrustline(holder, issuer, "USD");
string rootId = Hashes.HashAccountRoot(account);
```

`HashSignedTx` даёт идентификатор подписанной транзакции. `Hashes.HashTx` даёт хеш, который подписывает единственный подписант, и это не идентификатор транзакции. Другие помощники для идентификаторов: `HashEscrow`, `HashPaymentChannel`, `HashSignerListId` и `HashCredential`.

## Адреса

```csharp
using Xrpl.AddressCodec;
using Xrpl.Utils;

bool classic = XrplCodec.IsValidClassicAddress("rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh");
bool any = Utilities.IsValidAddress(address);    // классический или X-адрес

string xAddress = XrplAddressCodec.ClassicAddressToXAddress(classicAddress, tag: 12345, isTest: false);
XrplAddressCodec.CodecAddress decoded = XrplAddressCodec.XAddressToClassicAddress(xAddress);
// decoded.ClassicAddress, decoded.Tag, decoded.Test
```

## Чтение рынка DEX

Запускаемый пример [`Examples/Dex.MarketData`](https://github.com/StaticBit-io/XrplCSharp/tree/dev/Examples/Dex.MarketData) читает один рынок XRP/токен тремя способами:

1. **Книга ордеров.** `book_offers` возвращает лучшие офферы. Если владелец не может обеспечить оффер целиком, `TakerGetsFunded` и `TakerPaysFunded` содержат ту часть, которую тейкер действительно получит; читать необходимо сначала их.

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

2. **Свечи.** `book_changes` возвращает для каждой пары, торговавшейся в леджере, курсы открытия, максимума, минимума и закрытия и объёмы. Курс — это валюта A за одну единицу валюты B, XRP указывается в drops (`XRP_drops`).

   ```csharp
   BookChangesResponse changes = await client.BookChanges(new BookChangesRequest
   {
       LedgerIndex = new LedgerIndex(LedgerIndexType.Validated),
   }).Typed();
   ```

3. **Свечи в реальном времени.** Подпишитесь на `StreamType.BookChanges` и обрабатывайте `OnBookChanges`: нода присылает те же данные на каждый проверенный леджер. Некоторые публичные прокси, например `xrplcluster.com`, отклоняют этот поток с ошибкой `notSupported`.

   ```csharp
   client.OnBookChanges += stream => { /* stream.LedgerIndex, stream.Changes */ return Task.CompletedTask; };
   await client.Subscribe(new SubscribeRequest { Streams = new List<StreamType> { StreamType.BookChanges } });
   ```

Чтобы читать permissioned-домен вместо открытого DEX, задайте `BookOffersRequest.Domain` идентификатор домена. `BookChange.Domain` показывает, к какому домену относится свеча. Чтобы рассчитать, что транзакция получит из книг, используйте `DexSnapshot` — см. раздел «Чтение книг с ноды» в [руководстве по суммам и пересечению офферов](Amounts-Guide.ru.md).

Запуск примера против mainnet:

```bash
cd Examples/Dex.MarketData
dotnet run
```

Переменные окружения `RIPPLED_WS`, `TOKEN`, `ISSUER`, `DOMAIN_ID` и `LEDGERS` меняют ноду, рынок и число отслеживаемых леджеров.
