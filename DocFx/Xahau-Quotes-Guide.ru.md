# Котировки офферов и платежей в Xahau

Котировка показывает, что сделает оффер или платёж, до его отправки: сколько будет уплачено и получено, какие офферы будут взяты, что встанет в стакан и какими станут балансы. Библиотека `Xahau` считает это на вашей стороне по одному валидированному леджеру, с арифметикой и правилами этого леджера. Ноду о результате она не спрашивает. Котировка верна настолько, насколько верна нода, с которой она читает: оффер или объект, который нода пропускает, и пропускает согласованно, заметить нельзя.

Всё описанное здесь находится в пространстве имён `Xahau.Quotes`.

| Тип | Что это |
|-----|---------|
| [`XahauMarket`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Quotes.XahauMarket.html) | Счета, линии и офферы в одном валидированном леджере. Не меняется и за сетью не следит |
| [`XahauOfferQuote`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Quotes.XahauOfferQuote.html), [`XahauPaymentQuote`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Quotes.XahauPaymentQuote.html) | Что сделала бы одна транзакция |
| [`XahauQuoting`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Quotes.XahauQuoting.html) | `QuoteAsync` загружает и котирует одним вызовом, `QuotePathsAsync` добавляет пути, найденные нодой |

## Содержание

- [Чем котировка не является](#чем-котировка-не-является)
- [Три программы](#три-программы)
- [Что держит сама транзакция](#что-держит-сама-транзакция)
- [Один открытый ордер](#один-открытый-ордер)
- [Оговорки](#оговорки)
- [Планы из нескольких транзакций](#планы-из-нескольких-транзакций)
- [Порядок внутри леджера](#порядок-внутри-леджера)
- [Новый леджер — новый рынок](#новый-леджер--новый-рынок)
- [Частичный успех](#частичный-успех)
- [Пути](#пути)
- [Амендменты](#амендменты)
- [Гранты хуков](#гранты-хуков)
- [Сколько запросов стоит котировка](#сколько-запросов-стоит-котировка)
- [Исключения](#исключения)

## Чем котировка не является

**Котировка ничего не обещает и ни от чего не защищает.**

- Она относится к леджеру, следующему за загруженным, — `ForLedger`. Чужая транзакция может пройти раньше вашей и забрать офферы, на которые котировка рассчитывала.
- Транзакция действует до своего `LastLedgerSequence`, который `Autofill` ставит на 20 леджеров вперёд. Она может примениться не к тем стаканам, что были прокотированы.
- Хуки не выполняются. Котировка сообщает, где хук может повлиять (см. [Оговорки](#оговорки)), но не что он сделает.
- Котировка не проверяет, достаточна ли комиссия `Fee`, чтобы нода приняла транзакцию, и кто транзакцию подписывает.

Отправителя защищают ограничения в самой транзакции. Сеть их соблюдает, что бы ни говорила котировка.

Если котировке чего-то не хватает, она говорит об этом, а не угадывает. `Reservations` пуст, когда библиотеке неизвестна причина, по которой леджер может дать другое. `RequireExact()` возвращает котировку или выбрасывает исключение, а `RequireSuccess()` дополнительно требует `tesSUCCESS`. **Вызывайте `RequireSuccess()` перед отправкой.**

## Три программы

Программам ниже нужны эти имена:

```text
using Xahau.Client;               // XahauClient, XahauSubmitOptions, AutofillOptions
using Xahau.Models.Common;        // XahauAmount
using Xahau.Models.Transactions;  // OfferCreate, Payment
using Xahau.Quotes;               // XahauMarket, котировки, QuoteAsync, QuotePathsAsync
using Xahau.Wallet;               // XahauWallet
using Xrpl.Core;                  // LedgerKey
```

Как подключиться и создать кошелёк, показывает [README](https://github.com/StaticBit-io/XrplCSharp#xahau). Клиент создаётся для одной сети и отказывается от ноды другой. `Autofill` заполняет `NetworkID`, `Sequence`, `LastLedgerSequence` и `Fee`, каждое поле только если оно не задано: заданное вами остаётся.

Каждая программа получает `XahauSubmitOptions`. Для денег передавайте настройки, которые сохраняют запись до отправки, см. [Записи об отправленном](#записи-об-отправленном). **Разобрать** запись — значит узнать, чем закончилась её транзакция.

### Покупка с ограничением на все расходы

`draft` — ваш оффер без `Fee` и `Sequence`: `TakerPays` — что вы хотите получить, `TakerGets` — что отдаёте взамен. `atMyPrice(gets)` возвращает оффер по той же цене, отдающий столько, то есть `TakerPays` уменьшается пропорционально.

```csharp
internal static async Task BuyWithALimitAsync(
    XahauClient client, XahauWallet wallet, OfferCreate draft, Func<XahauAmount, OfferCreate> atMyPrice,
    XahauAmount limit, AutofillOptions options, XahauSubmitOptions submitOptions)
{
    XahauMarket market = await XahauMarket.LoadAsync(client, [draft]);
    XahauAmount largest = market.LargestTakerGets(limit);
    if (largest < draft.TakerGets)
        draft = atMyPrice(largest);
    OfferCreate offer = await client.Autofill(draft, options);
    XahauOfferQuote quote = market.Quote(offer).RequireSuccess();
    await client.SubmitAndWait(quote.Transaction, wallet, submitOptions);
}
```

Рынок по умолчанию читает 50 офферов стакана. Если транзакции этого мало, у котировки будет `NotEnoughLoaded`, и `RequireSuccess` выбросит исключение; `client.QuoteAsync(offer)` сам читает глубже.

### Замена двух офферов в одном леджере

`OfferSequence` отменяет старый оффер той же транзакцией, которая ставит новый. Это `Sequence` транзакции, поставившей старый оффер; `account_offers` показывает его как `seq`. Две транзакции получают соседние номера, обе котируются как план (`QuoteAsync` возвращает `IReadOnlyList<XahauQuote>`), и обе отправляются до того, как начнётся ожидание.

**Прежде чем полагаться на `OfferSequence`, учтите, что он делает.**

- Старый оффер на месте: то, что от него осталось, отменяется. Котировка показывает его в `Offers` с `XahauOfferChange.Cancelled`.
- Старого оффера уже нет — взят целиком, просрочен или отменён: **ничего не отменяется, ошибкой это не является, а новый оффер всё равно выставляется, в полном объёме.** Записи `Cancelled` в котировке тогда нет.
- Старый оффер взят частично: остаток отменяется, а новый оффер такой, каким вы его написали. На взятое он не уменьшается. Чтобы сохранить общий объём, прочитайте остаток (`account_offers`) и задайте размер нового по нему. До закрытия леджера могут взять ещё, и поставить транзакцию в зависимость от этого нельзя.
- `OfferSequence` должен быть меньше следующего `Sequence` счёта, иначе она отклоняется с `temBAD_SEQUENCE`.

```csharp
internal static async Task ReplaceTwoOffersAsync(
    IXahauClient client, XahauWallet wallet, OfferCreate newBid, OfferCreate newAsk, uint oldBid, uint oldAsk,
    AutofillOptions options, XahauSubmitOptions submitOptions)
{
    OfferCreate bid = await client.Autofill(newBid with { OfferSequence = oldBid }, options);
    OfferCreate ask = await client.Autofill(newAsk with { OfferSequence = oldAsk, Sequence = bid.Sequence + 1 }, options);
    IReadOnlyList<XahauQuote> plan = await client.QuoteAsync([bid, ask]);
    foreach (XahauQuote step in plan)
        step.RequireSuccess();

    List<XahauPendingTransaction> sent = [];
    List<Exception> errors = [];
    try
    {
        foreach (XahauQuote step in plan)
            sent.Add((await client.Submit(step.Transaction, wallet, submitOptions)).Pending);
    }
    catch (Exception error)
    {
        // The steps after this one were not sent. This one was not either, unless its outcome is unknown.
        if (error is XahauOutcomeUnknownException unknown)
            sent.Add(unknown.Pending);
        if (sent.Count < plan.Count)
            errors.Add(error);
    }

    // What is on its way can land without the rest: find out about each before anything else is sent.
    foreach (XahauPendingTransaction pending in sent)
    {
        try
        {
            await client.WaitForOutcome(pending);
        }
        catch (XahauSubmittedException error)
        {
            errors.Add(error);
        }
    }
    if (errors.Count > 0)
        throw new AggregateException("Not every step landed. Look at what the account has now.", errors);
}
```

Каждый оффер может пройти без другого, см. [Планы из нескольких транзакций](#планы-из-нескольких-транзакций). **Оба в одном леджере — вероятно, но не гарантировано.** Они отправляются вместе с соседними номерами, но занятая нода может поставить один в очередь или потребовать комиссию выше, а `Autofill` оставляет на это 20 леджеров. Чтобы разрешить только прокотированный леджер, загрузите рынок сами, задайте обоим `LastLedgerSequence = market.ForLedger` и затем котируйте на нём. Каждый из двух всё равно может не успеть в этот леджер по отдельности.

Программа целиком вокруг этого подключается и строит два оффера:

```csharp
internal static async Task ReplaceMyOffersAsync(string seed, string issuer, uint oldBid, uint oldAsk)
{
    // A full path: started elsewhere, the program would not find what it sent.
    string records = Path.Combine(AppContext.BaseDirectory, "xahau-quotes.pending");
    using LedgerKey key = LedgerKey.FromSeed(seed);
    XahauWallet wallet = new(key, XahauNetwork.Testnet);
    await using XahauClient client = new("wss://xahau-test.net", XahauNetwork.Testnet);
    await client.Connect();

    // An offer says what its owner gets (TakerPays) and what it gives for that (TakerGets).
    XahauAmount tenUsd = XahauAmount.Issued("USD", issuer, "10");
    OfferCreate bid = new() { Account = wallet.Account, TakerPays = tenUsd, TakerGets = XahauAmount.Xah(4m) };
    OfferCreate ask = new() { Account = wallet.Account, TakerPays = XahauAmount.Xah(6m), TakerGets = tenUsd };

    await ReplaceOpenOffersAsync(
        client, wallet, bid, ask, oldBid, oldAsk, AutofillOptions.SignedBy(key), records);
}
```

Прежде чем что-либо отправить, она разбирает то, что отправил прошлый запуск, и останавливается, если что-то из этого применено. Останавливается она и тогда, когда старый оффер уже не открыт:

```csharp
internal static async Task ReplaceOpenOffersAsync(
    IXahauClient client, XahauWallet wallet, OfferCreate newBid, OfferCreate newAsk, uint oldBid, uint oldAsk,
    AutofillOptions options, string records)
{
    XahauSubmitOptions submitOptions = RecordsIn(records);
    using FileStream only = Alone(Path.Combine(records, "lock"));
    List<XahauTransactionOutcome> earlier = [];
    await SettleAsync(client, records, earlier.Add);
    if (earlier.Count > 0)
    {
        throw new InvalidOperationException(
            "An earlier run was applied, so nothing is sent. Look at the offers of the account, and if they are "
            + "still to be replaced, start again with their numbers.");
    }

    // Also for a run whose records are gone. It is no proof: an offer can be taken before the ledger closes.
    HashSet<uint> open = await OpenOffersAsync(client, wallet.Account);
    if (!open.Contains(oldBid) || !open.Contains(oldAsk))
    {
        throw new InvalidOperationException(
            $"Offer {oldBid} or {oldAsk} is not open any more, so nothing is sent.");
    }

    await ReplaceTwoOffersAsync(client, wallet, newBid, newAsk, oldBid, oldAsk, options, submitOptions);
    // Both landed: their records have nothing left to say.
    await SettleAsync(client, records, _ => { });
}
```

```csharp
private static async Task<HashSet<uint>> OpenOffersAsync(IXahauClient client, string account)
{
    HashSet<uint> open = [];
    AccountOffersRequest request = new() { Account = account };
    await foreach (XahauResponse<AccountOffersResponse> page in client.RequestPages(request))
    {
        foreach (AccountOffer offer in page.Result.Offers ?? [])
        {
            if (offer.Sequence is uint sequence)
                open.Add(sequence);
        }
    }
    return open;
}
```

**Проверка открытых офферов ничего не доказывает.** Оффер могут взять между проверкой и леджером, и новый всё равно будет выставлен.

### Доставить точную сумму как можно дешевле

`order` — платёж без `Paths`; `limit` — наибольшая сумма к уплате, в том токене и того эмитента, которыми платите.

```csharp
internal static async Task<XahauPathQuotes> DeliverForTheLeastAsync(
    IXahauClient client, XahauWallet wallet, Payment order, XahauAmount limit, AutofillOptions options,
    XahauSubmitOptions submitOptions)
{
    Payment payment = await client.Autofill(order with { SendMax = limit }, options);
    XahauPathQuotes paths = await client.QuotePathsAsync(payment);
    if (paths.BestFullDelivery is { } best)
        await client.SubmitAndWait(best.Transaction, wallet, submitOptions);
    return paths;
}
```

Смотрите также `paths.Unquoted` и учитывайте, когда `BestFullDelivery` равен `null`, см. [Пути](#пути).

### Что сообщают вызовы отправки

| Вызов | Что возвращает | Ничего не отправлено | Ещё может пройти |
|-------|----------------|----------------------|------------------|
| `Submit` | Сразу, не дожидаясь леджера: предварительный ответ одной ноды с любым кодом (`tes`, `tec`, `tem`, `tef`, `ter`, `tel`). Это не исход: отклонённая транзакция тоже может примениться | Любое исключение, кроме `XahauSubmittedException` | `XahauOutcomeUnknownException` и любой возвращённый результат |
| `SubmitAndWait` | Исход, когда транзакция в валидированном леджере | Любое исключение, кроме `XahauSubmittedException` | `XahauOutcomeUnknownException` |
| `WaitForOutcome` | То же | Он ничего не отправляет. `ArgumentException` говорит, что записью пользоваться нельзя, и ничего не говорит о транзакции | `XahauOutcomeUnknownException` |

Два других вида `XahauSubmittedException` окончательны. `XahauTransactionFailedException`: транзакция не прошла — в леджере с `tec` и списанной комиссией либо отклонена окончательно. `XahauTransactionExpiredException`: не применена и уже не будет; смотрите `SequenceWasUsed`. Все они наследуют `XrplException`.

- `XahauDuplicateTransactionException`: этот вызов ничего не отправил, но другой вызов того же клиента может отправлять ту же самую транзакцию.
- **Шаг `RecordWith`, выбросивший исключение, останавливает отправку.** Ничего не отправляется, а вызывающий получает это исключение.
- `WaitForOutcome` ждёт, пока транзакция не окажется в валидированном леджере либо пока не пройдёт её последний леджер и леджеры не покажут, что её в них нет. Он сдаётся с неизвестным исходом, когда нода не может этого показать, например потому, что у неё нет одного из леджеров. Сдаётся он и тогда, когда нода около минуты ничего не валидирует, после десяти неудачных чтений подряд или после пяти минут занятой ноды. Запрос дожидается переподключения, поэтому фиксированного предела нет: передавайте `CancellationToken`. Отмена даёт `XahauOutcomeUnknownException`, а запись остаётся.

### Записи об отправленном

Программа может умереть между отправкой транзакции и получением её исхода. Узнать исход позже можно только по записи, сохранённой **до** отправки транзакции. `XahauSubmitOptions.RecordWith` задаёт шаг, который её сохраняет. Настройки ниже пишут по файлу на каждую транзакцию:

```csharp
internal static XahauSubmitOptions RecordsIn(string folder)
{
    Directory.CreateDirectory(folder);
    return XahauSubmitOptions.RecordWith((pending, _) =>
    {
        Write(Path.Combine(folder, pending.Hash + ".json"), pending);
        return Task.CompletedTask;
    });
}
```

Сами программы своих записей не удаляют, даже после успеха: это делает `SettleAsync`. Он отдаёт вам каждую успешно применённую транзакцию до того, как удалить её запись. **Применена — значит сделано: не отправляйте её снова.** Запись удаляется только при окончательном исходе:

```csharp
internal static async Task SettleAsync(
    IXahauClient client, string folder, Action<XahauTransactionOutcome> applied,
    CancellationToken cancellationToken = default)
{
    foreach (string file in Directory.GetFiles(folder, "*.json"))
    {
        XahauPendingTransaction pending = Read<XahauPendingTransaction>(file);
        try
        {
            XahauTransactionOutcome outcome = await client.WaitForOutcome(pending, cancellationToken);
            Console.WriteLine(
                $"Applied: {pending.Hash}, {outcome.Outcome}, in ledger {outcome.Transaction.LedgerIndex}.");
            applied(outcome);
        }
        catch (XahauTransactionFailedException failed)
        {
            Console.WriteLine(failed.Message);
        }
        catch (XahauTransactionExpiredException expired) when (!expired.SequenceWasUsed)
        {
            Console.WriteLine(expired.Message);
        }
        catch (XahauOutcomeUnknownException unknown)
        {
            // Unknown is not failed. Keep what the wait has learned, for the next one.
            Write(file, unknown.Pending);
            throw;
        }
        File.Delete(file);
    }
}
```

Для платежа нужно ещё одно: когда запись применённого платежа удалена, папка ничего не говорит, и следующий запуск заплатил бы снова. Поэтому запишите, что платёж сделан, пока запись ещё на месте. Одна папка — одна цель, здесь один этот платёж:

```csharp
internal static async Task<bool> PayOnceAsync(
    IXahauClient client, XahauWallet wallet, Payment order, XahauAmount limit, AutofillOptions options,
    string records)
{
    XahauSubmitOptions submitOptions = RecordsIn(records);
    using FileStream only = Alone(Path.Combine(records, "lock"));
    string paid = Path.Combine(records, "paid");
    void Remember(XahauTransactionOutcome outcome) => Write(paid, outcome.Transaction.Hash);

    await SettleAsync(client, records, Remember);
    if (File.Exists(paid))
        return true;
    await DeliverForTheLeastAsync(client, wallet, order, limit, options, submitOptions);
    await SettleAsync(client, records, Remember);
    return File.Exists(paid);
}
```

Он возвращает `false`, когда способа заплатить не нашлось и ничего не отправлено: не считайте это платежом. Когда вы разбираете одну из его записей вручную и оказывается, что платёж сделан, сначала создайте в папке файл `paid`, затем удалите запись; иначе следующий запуск заплатит снова.

Отводите папку одному счёту и одному процессу и задавайте полный путь: в относительной программа, запущенная из другого места, ничего не найдёт. Записи лежат на этой машине, другая их не видит. `OneOpenOrderAsync`, `ReplaceOpenOffersAsync` и `PayOnceAsync` на время работы держат файл блокировки: второй запуск с тем же файлом или папкой получает `IOException`.

Неизвестный исход — не отказ: транзакция может уже быть в леджере или ещё туда попасть. Просроченная транзакция с `SequenceWasUsed`, равным `true`, тоже остаётся на диске: её номер занят другой транзакцией, и та могла уже сделать то же самое. Найдите транзакцию с этим номером (`expired.Pending.Sequence`) среди транзакций счёта (`AccountTransactionsRequest`, `account_tx`) и посмотрите его офферы и балансы. Удалите файл, когда поймёте, что произошло. Из двух номеров подряд второй истекает с незанятым номером, если первый так и не был применён.

`RecordsIn`, `SettleAsync` и программы вокруг них используют эти помощники. Файл пишется рядом со старым и переносится поверх него, поэтому наполовину записанным он не бывает. Конец процесса запись переживает. Переживёт ли она отключение питания, зависит от файловой системы: содержимое сбрасывается на диск, а перенос поверх старого файла гарантирует не каждая.

```csharp
private static FileStream Alone(string file)
    => new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
```

```csharp
private static T Read<T>(string file)
    => JsonSerializer.Deserialize<T>(File.ReadAllText(file))
        ?? throw new InvalidOperationException($"{file} holds nothing. Find out what was sent before you remove it.");
```

```csharp
private static void Write<T>(string file, T content)
{
    using (FileStream next = new(file + ".new", FileMode.Create, FileAccess.Write))
    {
        JsonSerializer.Serialize(next, content);
        next.Flush(flushToDisk: true);
    }
    File.Move(file + ".new", file, overwrite: true);
    // The move too, as far as the file system takes it along with the file.
    using FileStream moved = new(file, FileMode.Open, FileAccess.Write);
    moved.Flush(flushToDisk: true);
}
```

## Что держит сама транзакция

Это соблюдает сеть. Котировка этого не заменяет.

| Что нужно | Что задать в транзакции |
|-----------|-------------------------|
| Платёж, который доставляет всё или ничего, не дороже заданного | `Amount` без `tfPartialPayment` и `SendMax` |
| Ограничение цены оффера | `TakerPays` и `TakerGets`: по цене хуже их соотношения оффер не торгует |
| Оффер целиком или ничего | `tfFillOrKill` |
| Ничего не оставлять в стакане | `tfImmediateOrCancel` |
| Ограничение всех расходов по офферу | `TakerGets` не больше `market.LargestTakerGets(total)`, а `TakerPays` пропорционально |
| Только прокотированный леджер | `LastLedgerSequence = market.ForLedger`; не успевшая транзакция истекает без комиссии |

**Один лишь `TakerGets` расходы не ограничивает.** Сверху берётся комиссия эмитента за перевод. `LargestTakerGets(total)` даёт наибольший `TakerGets`, при котором отправитель укладывается в `total`, сколько бы раз оффер ни брали частями, **по ставке за перевод из загруженного леджера**. Для токена он остаётся ниже `total`, делённого на ставку, на запас в одну 10^-12 долю, даже без комиссии. Последующее изменение ставки не учтено. Изменение одного `TakerGets` меняет цену, поэтому меняйте вместе с ним `TakerPays`. Там, где включён `fixUniversalNumber`, леджер округляет баланс при каждом списании, поэтому множество частичных взятий с баланса, намного большего `total`, может стоить сверху по единице его шестнадцатого знака за каждое.

**`ForecastTotal` ничего не держит.** Это `Spent` плюс то, во что обошёлся бы выставленный остаток, если бы его взяли целиком по сегодняшней ставке. С другим контрагентом тот же оффер стоит другой комиссии, а эмитент может изменить ставку.

`Spent` — то, что уходит с баланса отправителя, с комиссиями за перевод и без `Fee`. Когда транзакция берёт собственный оффер отправителя, `Spent` и `Received` — то, что уплатила и получила транзакция в целом, как если бы оффер принадлежал другому.

## Один открытый ордер

Программа, которая заново котирует в каждом леджере, не должна отправлять второй ордер, пока первый в пути. Новая котировка не может знать о первом: его ещё нет ни в одном леджере.

**Правило: пока исход ордера не окончательный, не отправляйте следующий, что бы ни говорила новая котировка.** Ордер, не попавший в следующий леджер, может примениться в более позднем.

Образец покупает токен, пока не наберёт нужное количество. В его файле лежат остаток к покупке и запись об ордере, который в пути:

```csharp
internal sealed record OpenOrder(string Currency, string Issuer, decimal Wanted, XahauPendingTransaction? Pending);
```

```csharp
internal static async Task OneOpenOrderAsync(
    IXahauClient client, XahauWallet wallet, XahauAmount wanted, decimal dropsPerUnit, string file,
    Func<XahauSignature, XahauSubmitOptions, CancellationToken, Task> send, AutofillOptions options,
    CancellationToken cancellationToken)
{
    // One process for the file: two would each see no order on its way.
    using FileStream only = Alone(file + ".lock");
    OpenOrder state = File.Exists(file)
        ? Read<OpenOrder>(file)
        : new OpenOrder(wanted.Currency, wanted.Issuer!, Number(wanted), null);
    // What was bought is read from the lines of this account and token: with others it would not be counted.
    if (XahauIssue.Issued(state.Currency, state.Issuer) != XahauIssue.Issued(wanted.Currency, wanted.Issuer!)
        || (state.Pending is { Account: { } owner } && owner != wallet.Account))
    {
        throw new InvalidOperationException($"{file} is of another token or account.");
    }
    while (true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (state.Pending is { } pending)
        {
            // An order is on its way: nothing is quoted or filled in until its outcome is final.
            decimal bought = 0;
            try
            {
                XahauTransactionOutcome outcome = await client.WaitForOutcome(pending, cancellationToken);
                bought = Bought(outcome.Transaction, wallet.Account, wanted);
            }
            catch (XahauTransactionFailedException failed)
            {
                // Final: a tec result, or in no ledger for good. Nothing was bought.
                Console.WriteLine(failed.Message);
            }
            catch (XahauTransactionExpiredException expired) when (!expired.SequenceWasUsed)
            {
                // Final: not applied, and never will be. With a used Sequence another transaction may have
                // bought: that one is thrown on, and the record stays until a person has looked.
                Console.WriteLine(expired.Message);
            }
            catch (XahauOutcomeUnknownException unknown)
            {
                // Unknown is not failed. Keep what the wait has learned, and ask again.
                Console.WriteLine(unknown.Message);
                state = state with { Pending = unknown.Pending };
                Write(file, state);
                cancellationToken.ThrowIfCancellationRequested();
                // Some outcomes can never be told. Long after the last ledger there is nothing to wait for.
                if (await ValidatedIndexAsync(client, cancellationToken) > unknown.Pending.LastLedgerSequence + 10)
                {
                    throw new InvalidOperationException(
                        $"What became of order {unknown.Pending.Hash} cannot be told. Start again first; if it ends "
                        + $"the same way, look at the transactions of the account, then set Pending in {file} to "
                        + "null and Wanted to what is still wanted.",
                        unknown);
                }
                await Task.Delay(TimeSpan.FromSeconds(4), cancellationToken);
                continue;
            }
            // One write says both what was bought and that the order is over.
            state = state with { Wanted = Math.Max(0, state.Wanted - bought), Pending = null };
            Write(file, state);
        }

        long drops = (long)decimal.Floor(state.Wanted * dropsPerUnit);
        if (drops < 1)
            return;
        // Immediate or cancel: nothing stays in the book, so the outcome says all that the order buys.
        OfferCreate draft = new()
        {
            Account = wallet.Account,
            TakerPays = XahauAmount.Issued(wanted.Currency, wanted.Issuer!, SixteenDigits(state.Wanted)),
            TakerGets = XahauAmount.Native(drops),
            TypeFlags = OfferCreateFlags.tfImmediateOrCancel,
        };
        OfferCreate offer = await client.Autofill(draft, options, cancellationToken);
        XahauOfferQuote quote = await client.QuoteAsync(offer, cancellationToken: cancellationToken);
        try
        {
            quote.RequireSuccess();
        }
        catch (XrplException error) when (error is XahauQuoteNotExactException or XahauQuoteNotSuccessfulException)
        {
            // Not now: no fee is spent on an order that would buy nothing, or that nobody can foretell.
            Console.WriteLine(error.Message);
            await NextLedgerAsync(client, quote.ForLedger, cancellationToken);
            continue;
        }
        if (Number(quote.Received!) == 0)
        {
            await NextLedgerAsync(client, quote.ForLedger, cancellationToken);
            continue;
        }

        XahauSignature signed = wallet.Sign(quote.Transaction);
        XahauSubmitOptions record = XahauSubmitOptions.RecordWith((sending, _) =>
        {
            // Stored before anything is sent.
            OpenOrder open = state with { Pending = sending };
            Write(file, open);
            state = open;
            return Task.CompletedTask;
        });
        try
        {
            await send(signed, record, cancellationToken);
        }
        catch (XahauOutcomeUnknownException unknown)
        {
            // It may be on its way. The record is stored, and the next turn asks what became of it.
            Console.WriteLine(unknown.Message);
        }
    }
}
```

Кроме `Read` и `Write` выше, ему нужны такие помощники:

```csharp
internal static decimal Bought(XahauTransactionResponse transaction, string account, XahauAmount token)
{
    IReadOnlyList<AffectedNode> nodes = transaction.Meta?.AffectedNodes
        ?? throw new InvalidOperationException("The metadata cannot be read, so what was bought is not known.");
    XahauIssue asset = XahauIssue.Issued(token.Currency, token.Issuer!);
    decimal bought = 0;
    foreach (AffectedNode node in nodes.Where(node => node.LedgerEntryTypeName == "RippleState"))
    {
        LedgerEntryFields now = (node.Kind == AffectedNodeKind.Created ? node.NewFields : node.FinalFields)!;
        XahauAmount low = now.Get<XahauAmount>("LowLimit")!;
        XahauAmount high = now.Get<XahauAmount>("HighLimit")!;
        // The balance of a line is as its low account sees it.
        bool isLow = low.Issuer == account && high.Issuer == token.Issuer;
        bool isHigh = high.Issuer == account && low.Issuer == token.Issuer;
        if ((!isLow && !isHigh) || XahauIssue.Issued(low.Currency, token.Issuer!) != asset)
            continue;

        decimal after = now.Get<XahauAmount>("Balance") is { } held ? Number(held) : 0;
        decimal before = node.Kind == AffectedNodeKind.Created ? 0
            : node.PreviousFields?.Get<XahauAmount>("Balance") is { } was ? Number(was) : after;
        bought += isLow ? after - before : before - after;
    }
    return bought;
}
```

```csharp
private static async Task NextLedgerAsync(IXahauClient client, uint index, CancellationToken cancellationToken)
{
    do
        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
    while (!(await ValidatedIndexAsync(client, cancellationToken) >= index));
}
```

```csharp
private static async Task<uint?> ValidatedIndexAsync(IXahauClient client, CancellationToken cancellationToken)
{
    XahauResponse<LedgerResponse> last = await client.Request<LedgerResponse>(
        new LedgerRequest { Ledger = XahauLedgerSpecifier.Validated }, cancellationToken);
    return last.Result.LedgerIndex;
}
```

```csharp
private static decimal Number(XahauAmount amount)
    => amount.TryGetDecimal(out decimal value)
        ? value
        : throw new InvalidOperationException($"{amount} does not fit into a decimal.");
```

```csharp
private static string SixteenDigits(decimal value)
{
    decimal unit = 1m;
    while (value / unit >= 10_000_000_000_000_000m)
        unit *= 10;
    while (unit > 0.0000000000000000000000000001m && value / unit < 1_000_000_000_000_000m)
        unit /= 10;
    return (decimal.Floor(value / unit) * unit).ToString("0.############################", CultureInfo.InvariantCulture);
}
```

Вызывайте его с функцией, которая отправляет с переданными ей настройками:

```text
await OneOpenOrderAsync(
    client, wallet, XahauAmount.Issued("USD", issuer, "100"), 500_000m, "buy-usd.json",
    (signed, record, stop) => client.Submit(signed, record, stop),
    AutofillOptions.SignedBy(key), cancellationToken);
```

Что происходит в каждом случае:

| Ордер | Запись | Дальше |
|-------|--------|--------|
| Применён | Удаляется; купленное вычитается из остатка той же записью в файл | Новая котировка |
| Окончательно не прошёл | Удаляется; ничего не куплено | Новая котировка |
| Истёк, его `Sequence` не занят | Удаляется | Новая котировка |
| Истёк, его `Sequence` занят | Остаётся; образец выбрасывает исключение | Сначала посмотрите счёт |
| Исход неизвестен | Остаётся, с тем, что узнало ожидание | Спросить снова, ничего не отправлять. Через десять леджеров после последнего образец выбрасывает исключение |
| Запись сделана, затем программа остановилась | Остаётся | Следующий запуск сначала спросит об исходе. Неотправленный ордер истечёт после своего последнего леджера. После долгого простоя у ноды может уже не быть этих леджеров, и тогда исход останется неизвестным |
| Чтение не удалось: нода занята, связь потеряна | Остаётся как есть | Образец завершается с исключением; запустите его снова с тем же файлом |

Когда образец остановился на записи, сначала запустите его снова: нода, которая была занята или недоступна, теперь может ответить. Если всё кончается так же, посмотрите транзакции и балансы счёта. Затем установите в файле `Pending` в `null`, а `Wanted` — в то, что ещё нужно купить.

- У ордера стоит `tfImmediateOrCancel`, поэтому в стакане от него ничего не остаётся и его исход говорит обо всём, что он купил. Ордер, лежащий в стакане, могут взять позже: программа, выставляющая такие офферы, должна следить и за ними.
- Пока котировка говорит, что ничего не будет куплено, образец ничего не отправляет и комиссию не тратит.
- Один файл — одна покупка. Когда файл уже есть, сумма из `wanted` не читается; другой токен или сохранённый ордер другого счёта отвергается.
- Отведите под такой цикл отдельный счёт. Транзакция другой программы займёт `Sequence` ордера, и цикл остановится на случае «Истёк, его `Sequence` занят» или «Исход неизвестен».
- У счёта, чей хук слушает офферы, `HookCanRefuse` стоит на каждой котировке: образец печатает это и ничего не покупает. Если хук вам известен, примите оговорку в образце через `XahauAccepted`, см. [Оговорки](#оговорки).
- Суммы образца держатся в `decimal`. Для суммы, которая в него не помещается, будет исключение.

## Оговорки

`quote.Reservations` перечисляет причины, по которым леджер может отличаться от котировки. У каждой есть `Kind`, счета, которых она касается, и `Detail` для журнала.

| Вид | Когда | Можно ли принять |
|-----|-------|------------------|
| `HookCanRefuse` | Эту транзакцию слушает хук отправителя или получателя платежа | Да, `XahauAccepted.RefusalBy(account)` |
| `HookCanChangeReserve` | Такой хук есть, и какое-то решение или сумма опирается на XAH или число объектов его счёта | Да, `XahauAccepted.ReserveChangeBy(account)` |
| `StateNotExact` | Котировка следует за той, которую хук может отклонить или изменить, либо опирается на счёт, который хук мог изменить | Нет |
| `NotEnoughLoaded` | Что-то из запрошенного не загружено и отсутствие его не доказано. `EngineResult` равен `null`, сумм нет | Нет |

В будущей версии виды могут добавиться. Не игнорируйте незнакомый.

Оговорка принимается для одного названного счёта:

```text
quote.RequireSuccess(XahauAccepted.RefusalBy(destination));
```

Что вы берёте на себя:

- **`RefusalBy`**: хук может отклонить транзакцию с `tecHOOK_REJECTED`. Комиссия берётся, `Sequence` расходуется. Больше ничего не происходит.
- **`ReserveChangeBy`**: хук может изменить, сколько XAH его счёт способен потратить, до выполнения транзакции. Результат и суммы могут отличаться от котировки в пределах ограничений транзакции: она может исполниться частично, не выставить остаток или закончиться `tec`. Эта оговорка приходит вместе с `HookCanRefuse`, поэтому принимать надо обе.

**`StateNotExact` принять нельзя.** У счёта, чей хук слушает, `HookCanRefuse` стоит на каждой котировке, а на всех следующих котировках плана — `StateNotExact`. **Такой счёт отправляет одну транзакцию за леджер.**

`UncertainAccounts` — сведения, а не оговорка: счета, чьи XAH и число объектов могут в итоге отличаться из-за хуков, например эмитент пересекаемого токена, хук которого берёт плату. `AcceptedAmendments` перечисляет амендменты, принятые вами по идентификатору.

`LoadedPart` — то, что даёт загруженная часть, когда стоит `NotEnoughLoaded`. Можно показать человеку; действовать по нему нельзя.

## Планы из нескольких транзакций

`QuoteAsync` со списком котирует транзакции для **одного** леджера, каждую на состоянии после предыдущей. `quote.After` — это состояние; на нём можно котировать и самому. `RestsOn` называет транзакции, на которые опирается шаг.

- Вызывайте `RequireSuccess` на **каждом** шаге. После неудачного шага план продолжается, а список обрывается на первой котировке без результата.
- **План не атомарен.** Каждый шаг может пройти отдельно, даже когда все котировки успешны. Первый может пройти без второго. Второй может пройти после первого, закончившегося `tec`: тот тоже расходует свой номер.
- `Autofill` номера не резервирует: второму задавайте `Sequence = first.Sequence + 1`.
- **Отправляйте каждый шаг через `Submit`, затем по каждому вызывайте `WaitForOutcome`.** `SubmitAndWait` ждёт леджер, и вторая транзакция не успела бы в леджер, о котором план.
- План загружается сразу для всех шагов. Транзакция, которая может не поместиться в один леджер, котировки не получает: `QuoteAsync` выбрасывает `XahauQuoteUnsupportedException` для всего плана и не отдаёт даже предыдущих шагов. Отказ, зависящий от объёма загруженного, как для оффера, которому не хватает резерва под остаток среди очень многих офферов, может случиться в плане и не случиться с той же транзакцией по отдельности.

**Когда шаг в середине не отправился**, предыдущие всё ещё в пути. `ReplaceTwoOffersAsync` после `Submit`, выбросившего исключение, следующих шагов не отправляет, дожидается отправленного и затем выбрасывает исключение. Отказ, который `Submit` лишь вернул, её не останавливает: чем закончился этот шаг, скажет ожидание. Не вызывайте её снова с теми же аргументами: прошедшие офферы теперь новые.

1. Разберите записи.
2. Прочитайте, что есть на счёте: офферы и балансы.
3. Загрузите заново и котируйте только то, чего не хватает.

Пока исход транзакции открыт, её подписанные байты (`Pending.Blob`) можно отправить снова — с `XahauSubmitOptions.WithoutRecord`: сохраните первую запись, настройки `RecordsIn` записали бы поверх неё. После того как она истекла, подойдёт только новая транзакция; если номер не был израсходован, дайте ей тот же `Sequence`. Шаг после пропуска в номерах ждёт недостающего и истекает, если пропуск ничем не заполнен.

## Порядок внутри леджера

Порядок транзакций в леджере определяет нода. Выбрать его нельзя.

- Транзакции **одного счёта** применяются по `Sequence`, затем транзакции с тикетами по номеру тикета. Раздавайте тикеты в порядке плана.
- Порядок между **разными счетами** зависит от хеша и непредсказуем. План с несколькими отправителями ложится в задуманном порядке лишь иногда.
- Транзакция с результатом `tec`, как правило, не становится окончательной сразу: нода пробует её снова после остальных транзакций леджера. `tecKILLED`, `tecEXPIRED` и `tecOVERSIZE` принимаются сразу. При одном отправителе и номерах `Sequence` порядок сохраняется. С тикетами или несколькими отправителями более поздний шаг может пройти раньше, и тогда ранний застанет другое состояние.
- `tecKILLED` и `tecOVERSIZE` удаляют найденные офферы без средств и просроченные. Любой другой `tec` берёт комиссию, расходует номер и больше ничего не меняет.

Поэтому план с тикетами не может полагаться на свой порядок после `tec`.

**После любого `tec` оффер, названный в `OfferSequence` или `OfferID`, остаётся на месте.** Он не отменён. Программа, заменяющая свои офферы, должна проверять результат каждого шага.

## Новый леджер — новый рынок

Рынок — это один леджер. `ForLedger`, правила и время остаются такими, как в следующем леджере, в том числе на `After`. **Загружайте рынок заново для каждого нового леджера.** Программа, загрузившая его один раз и котирующая в цикле, получает котировки для уже закрытого леджера.

`NextSequence` и `BalanceOf` отвечают о рынке, а не о сети: о транзакциях в пути они не знают. `BalanceOf` — это то, что есть на счёте, а не то, что он может потратить.

## Частичный успех

`tesSUCCESS` не означает, что произошло всё, и `RequireSuccess` такую котировку тоже пропускает.

| Транзакция | Что смотреть | `false` означает |
|------------|--------------|------------------|
| Платёж с `tfPartialPayment` | `IsDeliveredInFull` | Дойдёт меньше `Amount`. `Received` — то, что дойдёт |
| Оффер | `IsFilled` | Обменяно не всё, на что он был: остаток в стакане (`Placed`) или отброшен, например кончились средства, шаг цены округлил остаток до нуля или не хватило резерва, чтобы его выставить |

Таким образом, успешный оффер может ничего не выставить или сразу взять всё, что хотел. `Placed` говорит, легло ли что-нибудь в стакан, `Received` — было ли что-нибудь взято. Программа, которая хочет именно выставить оффер, а не торговать, требует `Placed` и нулевой `Received`. Котировка относится к одному леджеру: оффер могут взять позже.

Оффер, который только встал в стакан, тоже проходит: `Received` тогда равен нулю. После отправки частичного платежа читайте доставленную сумму из метаданных, а не `Amount`.

## Пути

Котировка идёт по путям, названным в платеже, и по пути по умолчанию. `client.QuotePathsAsync(payment)` спрашивает у ноды пути (`ripple_path_find`) и котирует платёж с каждым из них на одном рынке. Из ответа ноды берутся только пути: суммы в нём посчитаны не так, как их считает транзакция.

- У платежа есть `Fee` и `Sequence` или `TicketSequence`, а `Paths` нет.
- **Токену нужен `SendMax`**, если отправитель не его эмитент. Без него отправитель платит любыми своими токенами с этим кодом, чьими угодно, один к одному.
- В `Quotes` сначала путь по умолчанию, далее порядок ноды. Это не рейтинг. Котировки — альтернативы: у них общие офферы и один номер, поэтому отправить можно только одну, и складывать их нельзя.
- **Список неполон.** Нода перечисляет набор путей только тогда, когда средства отправителя доставляют всю сумму по нему вместе с путём по умолчанию, и под нагрузкой ищет меньше. С `tfNoRippleDirect` предложенный путь может рассчитывать на путь по умолчанию, который платёж запрещает.
- **Смотрите `Unquoted`**: пути без котировки, с причиной. Один из них может быть лучше всех прокотированных.

`BestFullDelivery` — котировка с наименьшим `Spent` среди тех, что без оговорок доставляют `Amount` полностью. Частичные доставки не выбираются никогда. Он равен `null`, когда:

- ни одна котировка не доставляет всю сумму;
- у отправителя или получателя есть слушающий хук: тогда оговорка стоит на каждом пути;
- платят токеном, и полные доставки платят токенами не одного эмитента, что допускает `SendMax` на имя самого отправителя: чтобы пути ранжировались, назовите эмитента в `SendMax`;
- платят токеном, и какой-то путь берёт собственный оффер отправителя.

Нода, которая не ищет пути или слишком занята, отклоняет поиск, и `QuotePathsAsync` выбрасывает исключение. Поиск не удаётся и тогда, когда заплатить не может ни один путь, например токеном на несуществующий счёт. `QuoteAsync` при этом котирует путь по умолчанию и называет код результата:

```csharp
internal static async Task<XahauPaymentQuote?> FindTheWayAsync(IXahauClient client, Payment payment)
{
    try
    {
        XahauPathQuotes paths = await client.QuotePathsAsync(payment);
        // A way among these can be better than every quoted one.
        foreach (XahauUnquotedPath way in paths.Unquoted)
            Console.WriteLine($"A way without a quote: {way.Error.Message}");
        return paths.BestFullDelivery;
    }
    catch (XahauNodeException refused)
    {
        Console.WriteLine($"No search for paths: {refused.Message}");
        XahauPaymentQuote direct = (await client.QuoteAsync(payment)).RequireSuccess();
        return direct.IsDeliveredInFull == true ? direct : null;
    }
}
```

## Амендменты

Правила берутся из того же леджера, что и рынок, передать их снаружи нельзя. `market.Rules.Enabled` перечисляет их, а `market.Rules.Majorities` — те, что набрали большинство и включатся, если его удержат: по нему изменение видно заранее.

Когда в леджере есть амендмент, чьё влияние на офферы и платежи библиотека посчитать не может, например `AMM`, `LoadAsync` выбрасывает `XahauQuoteUnsupportedException` со списком амендментов. Обновите библиотеку. За амендмент, неизвестный библиотеке или не поддерживаемый её релизом, ответственность можно взять на себя, указав его идентификатор в `XahauMarketOptions.AcceptedAmendments`. Котировка перечислит его в `AcceptedAmendments` и может оказаться неверной.

**Частные ноды.** Амендменты могут быть предустановлены в конфигурации ноды. Ни один леджер их не показывает, поэтому библиотека их не видит, и её котировки могут расходиться с такой нодой.

## Гранты хуков

Счёт может выдать хуку другого счёта право писать в своё состояние (`HookGrants`). Такая запись меняет число объектов выдавшего счёта, а с ним и количество XAH, которое тот может потратить. По леджеру нельзя узнать, пользуется ли хук грантом, и **ни одна котировка выдавший счёт не называет**.

- Хук отправителя или получателя выполняется до движка. В котировке стоит `HookCanRefuse` для счёта этого хука.
- Хук, берущий плату, выполняется после движка. У следующего шага плана, опирающегося на выдавший счёт, может не быть ни одной оговорки.

Если вы опираетесь на XAH счёта, который мог выдать грант, отправляйте по одной транзакции за леджер.

## Сколько запросов стоит котировка

Рынок запрашивает леджер, его амендменты и комиссии, а затем каждый объект, которого могут коснуться транзакции: счета, линии доверия, стаканы, тикеты, предварительные разрешения, хуки и их определения. Число запросов растёт с числом стаканов, до которых может дойти транзакция, и с числом офферов, которые она из них берёт, поскольку читаются и владелец каждого оффера, и его линии. Все запросы называют один и тот же леджер. `QuotePathsAsync` добавляет один `ripple_path_find`, а заполнение и отправка транзакции делают свои запросы. Замер на прошлых офферах и платежах mainnet, по одной транзакции на котировку. По умолчанию `BookDepth` равен 50, а большой замер сделан при 20: на 3101 сравнённой котировке медиана — 26 запросов, девять из десяти укладываются в 40, самая дорогая потребовала 311 (ещё четыре, оставшиеся без результата, — от 338 до 342); для 306 платежей через стакан это 27,5, 118 и 311. На одних и тех же 100 случаях, отобранных по редким классам и потому дороже среднего, при глубине 20 и 50 медиана составила 30 и 42 запроса, девять из десяти — не более 60 и 93, максимум — 129 и 165.

| Настройка `XahauMarketOptions` | По умолчанию | Смысл |
|--------------------------------|--------------|-------|
| `BookDepth` | 50 | Сколько офферов стакана читается сначала, до 400 |
| `MaxBookDepth` | 400 | Как глубоко может зайти `QuoteAsync`, когда этого не хватило |
| `MaxParallelRequests` | 4 | Запросов одновременно, до 16 |
| `MaxRequests` | 5000 | Запросов всего. То, на что их не хватило, остаётся неизвестным, и у котировки будет `NotEnoughLoaded` |

У публичной ноды учитывайте её ограничения частоты.

## Исключения

Все наследуют `XrplException`.

| Исключение | Кто выбрасывает | Смысл |
|------------|-----------------|-------|
| `XahauQuoteNotExactException` | `RequireExact`, `RequireSuccess` | Осталась оговорка, которую вы не приняли, в том числе `NotEnoughLoaded` |
| `XahauQuoteNotSuccessfulException` | `RequireSuccess` | Результат не `tesSUCCESS` |
| `XahauQuoteUnsupportedException` | `LoadAsync`, `Quote`, `QuoteAsync`, `QuotePathsAsync` | Библиотека не может сказать, что произойдёт: амендмент, `AccountTxnID` или транзакция, слишком большая для леджера |
| `XahauMarketLoadException` | загрузка | Ответ был о другом леджере или объекте либо о невалидированном леджере, или `MaxRequests` не хватило на амендменты и комиссии |
| `XahauNodeException` | загрузка | Нода отклонила запрос |
| Любой другой `XrplException`, например `DisconnectedException` | загрузка | Пригодного ответа не было: нет связи или не хватило времени |

Отсутствие `Fee` или одновременно `Sequence` и `TicketSequence` — это `ArgumentException`. Транзакция, которую кошелёк не подписал бы, — `XahauTransactionException`.
