# Tests of Xahau

`TestU*` classes are unit tests. `TestI*` classes need the stand, see [Integration](Integration/README.md).

## Add a class for sending a transaction type

The classes in `Xahau/Models/Transactions` without `Response` in their name are for making transactions. They follow one pattern, and `TestURequestClasses` checks it for all of them by reflection.

1. Add `Xahau/Models/Transactions/<Type>.cs` with `public sealed record <Type> : XahauTransaction` and `internal override XahauTransactionType Type => XahauTransactionType.<Type>;`. The library has no list of these classes.
2. Add samples to the test class of the group: a static field with `[RequestSamples]`, of the type `IReadOnlyList<XahauTransaction>`. Together they must set every member of the class.
3. `WithoutClass` in `TestURequestClasses` is empty: every type that a user can sign has a class. A type that gets no class
   yet has to be listed there.
4. Test one or two typical mistakes per type with `XahauWallet.Check`, see `TestUPaymentRequests`.
5. Add stand tests that send with `RequestStand.SendAsync`: one success, checked in the changed ledger object, and one refusal by the node with the expected code.
6. Add the operations to `coverage.json`. If an amendment is not fully proven, say in `partial` what is missing. Raise the number in `.ci-config/xahau-expected-tests.txt`.

### Members

- Names are those of the class for reading: the name of the field, with `Id` for `ID` and `[JsonPropertyName]`.
- A member is `required` when the table requires the field, and nullable otherwise. If leaving a member out would remove or delete something, make it `required` and nullable, so that the caller writes `null`. `SetRegularKey.RegularKey` is an example. List both kinds of exception in `RequiredByRule`.
- All members are `init`. What is not set is not written, so do not give a member a default value.
- A `UInt64` member needs `[JsonConverter(typeof(HexUInt64Converter))]`, and an array of wrapped objects `[WrappedList("<inner name>")]`.
- Flags are in `Flags` of the base class. A type with flags of its own has `TypeFlags`, with the enumeration that reading uses, over the same value.
- Text that the protocol keeps as hex can have a second member for the text over the same value, such as `DomainText`.
- Fields that wait for an amendment on the main network, and fields that the node ignores, are not offered. List them in `NotOffered` with the reason. The test fails when the network enables the amendment.
- Value types and nested classes are shared with reading. If the documentation of a nested class does not fit sending, for example because `null` means something else there, say so in it or at the member. If a nested object needs other members for sending, give it a class of its own.

### Rules

- The classes check nothing. A rule belongs in `Xahau/Wallet/TypeRules.cs`, where it also holds for JSON and dictionaries, with the place in the sources of `xahaud`.
- Look for requests that the node silently ignores: it answers `tesSUCCESS`, takes the fee and does nothing. Read `doApply` of the transactor for flags and fields without effect, and for combinations that cancel each other. If that depends on the transaction alone, the wallet refuses it. If it depends on the ledger, the documentation has to warn. `TestIWhatTheNodeIgnores_TheWalletRefuses` has examples.
- Document what cannot be undone, and what can cost the user the account or the tokens.

## The coverage table

`coverage.json` answers for each enabled or retired amendment of `source.json` what it means for the library. A new amendment needs an answer.

- `"applies": false` has a `reason` that says what the amendment does, and no operations.
- `"applies": true` has operations, each with a test that succeeds, a test that is refused and the effect. Where nothing can be refused, `refused` is `none: <reason>`.
- Each operation has `shows`. `change`: a named test fails on a node without the amendment; answer it from the place in `xahaud` that reads the amendment, not from the name of the test. `operation`: the tests run what the amendment is part of and pass either way. Then `partial` says what the changed case is and what a user should know about it.

`TestUCoverage` checks the table. In CI `.ci-config/check-xahau-coverage.py` fails when a named test, unit or stand, did not pass. A test that only runs by hand is listed with the link to its run in `.ci-config/xahau-coverage-by-hand.txt`; the listing does not excuse a failure.

## Vectors

`Vectors/tx.json`, `meta.json` and `entry.json` hold bytes and JSON of the public networks; `Tools/XahauVectors` writes them from the ledgers of its `ledgers.txt`. `stand.json` holds those of types that they did not give, recorded once from the stand after a run of the integration tests with `python3 Tools/XahauVectors/record_stand.py`. `missing.txt` lists the types that no file has.
