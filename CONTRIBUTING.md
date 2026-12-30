# Contributing

## Set up your dev environment

### Requirements

We use Visual Studio 2022+ or JetBrains Rider for development.
You must have the .NET 11 SDK installed, which builds the `net11.0` target, and the .NET 10 runtime, which the test projects run on. You can check your `dotnet` version with:

```bash
dotnet --version
```

### Set up

1. Clone the repository
2. `cd` into the repository
3. Restore and build:

```bash
dotnet restore
dotnet build
```

### Unit Tests

```bash
dotnet test --verbosity normal --settings test.runsettings --filter "TestU"
```

### Integration Tests

For integration tests, we use a `rippled` node in standalone mode with an automatic ledger acceptor. To set this up, you need [Docker](https://docs.docker.com/get-docker/) and Docker Compose installed.

```bash
# start rippled + ledger-acceptor via Docker Compose
docker compose -f .ci-config/docker-compose.ci.yml up -d

# wait for rippled to be healthy, then run integration tests
dotnet test Tests/Xrpl.Tests/Xrpl.Tests.csproj --verbosity normal --settings test.runsettings --filter "TestI"

# stop containers when done
docker compose -f .ci-config/docker-compose.ci.yml down
```

For amendment activation details, the nightly-develop standalone environment for unreleased amendments, `temDISABLED` troubleshooting and genesis account funding, see the [Standalone Node Guide](DocFx/StandaloneNode-Guide.md).

For Xahau, the tests in `Tests/Xahau.Tests` use a standalone `xahaud` node on ports of its own.

```bash
docker compose -f .ci-config/docker-compose.xahau.yml up -d --build
dotnet test Tests/Xahau.Tests/Xahau.Tests.csproj --settings test.runsettings --filter "FullyQualifiedName~.TestI&TestCategory!=Large"
docker compose -f .ci-config/docker-compose.xahau.yml down
```

CI expects an exact number of these tests, in `.ci-config/xahau-expected-tests.txt`. Raise it with each new test. See
[the notes on the Xahau tests](Tests/Xahau.Tests/README.md).

## Add a transaction type

The two libraries do not share models. A type of both networks is added to each on its own.

### In `Xrpl`

1. Update `Base/Xrpl.BinaryCodec/Enums/definitions.json` and run `Tools/GenerateEnums`, see its
   [README](Tools/GenerateEnums/README.md).
2. Add the name to `Xrpl/Models/Enums/TransactionType.cs`. A unit test compares it with the definitions.
3. Add `Xrpl/Models/Transactions/<Type>.cs` with a request and a response class that share an `I` interface.
4. Add the type to `TransactionRequestConverter` and `TransactionResponseConverter`.
5. Add its rules to `Validation.cs` and its format to `TxFormat.cs`.
6. The conformance tests compare the models and formats with copies of the sources of `rippled` in
   `Tests/Xrpl.Tests/Fixtures` (`transactions.macro`, `ledger_entries.macro`): update them to the same source.
7. Add unit and integration tests. A type that waits for an amendment is guarded with `AmendmentGuard`.

### In `Xahau`

The type comes from the pinned release of `xahaud`, see `Xahau/Protocol/source.json`.

1. Move the pin with `bash .ci-config/xahau-release-watch.sh bump <release>`, or let `release-watch` do it: `source.json`, the
   definitions, the tables, `.ci-config/Dockerfile.xahaud` and the genesis file move together. It stops at a type or flag that
   has no category: add it in `Tools/XahauProtocol/TransactionCategories.cs` and run it again.
2. Add the name and number to the enum `XahauTransactionType`
   (`Xahau/Models/Transactions/XahauTransactionType.cs`), which is written by hand.
3. Add the class for reading, `Xahau/Models/Transactions/<Type>Response.cs`, and its line in `Xahau/Json/TransactionModels.cs`.
   A type that is read as unknown, because its amendment is not enabled, gets no class: add it to `ReadAsUnknown` in
   `Tests/Xahau.Tests/TestUTransactionModels.cs`.
4. If a user can sign it, add the class for sending as the [notes on the Xahau tests](Tests/Xahau.Tests/README.md) say, and
   its rules in `Xahau/Wallet/TypeRules.cs`, each with its place in the sources of `xahaud`.
5. Check `TemIsStatic` in `Xahau/Client/Submit.cs`: a type goes there only if the whole transactor was read.
6. Add its operations to `Tests/Xahau.Tests/coverage.json`, with one test that succeeds and one that the node refuses, and
   raise the expected number of tests.

## Generate reference docs

You can see the complete reference documentation at [`XrplCSharp` docs](https://staticbit-io.github.io/XrplCSharp/). You can also generate them locally:

```bash
dotnet tool install -g docfx
docfx DocFx/docfx.json
```

This generates documentation into the `docs/` directory.

## Update `DefinitionsJson`

Use [this repo](https://github.com/RichardAH/xrpl-codec-gen) to generate a new `DefinitionsJson` file from the rippled source code. Instructions are available in that README. The definitions of Xahau are written by `Tools/XahauProtocol` and are not edited by hand.

## Release process

### Editing the Code

* Your changes should have unit and/or integration tests.
* Your code should pass all the tests on GitHub Actions (unit and integration tests).
* Open a PR against `dev` and ensure that all CI passes.
* Get a code review from one of the maintainers.
* Merge your changes.

### Release

1. Ensure that all tests passed on the last CI that ran on `dev`.
2. Update the version only in the packages that changed and in the packages that must carry that change to their consumers. Packing turns a `ProjectReference` into a dependency on the referenced project's version at pack time, and the release skips a version nuget.org already has, so a package left at its published version keeps the dependencies it was published with. A change in `Xrpl.AddressCodec` that `Xrpl` users need therefore also moves `Xrpl.BinaryCodec` and `Xrpl.Keypairs` (which reference it) and `Xrpl`. A package untouched by the change and not on such a path keeps its version. `Xrpl.X402` and `Xrpl.X402.AspNetCore` follow the same rule: they keep requiring the `Xrpl` they were published with until their version moves.
3. Update `CHANGES.md` with the new version and changelog. The heading `Unreleased` becomes `## <version> <date>`, with the
   four-part version of `Xrpl` and the date as `dd/mm/yyyy`: the release workflow fails without it. A new package id needs a
   trusted publishing policy on nuget.org before the release. `bash .ci-config/release-dry-run.sh` tries the packages against a local feed and publishes nothing; .NET CI runs it too. A new package is added to `.ci-config/packages.txt` and `.ci-config/check-packages.py`.
4. Merge `dev` into `release` (the push to `release` publishes the NuGet packages and deploys the documentation).
5. The NuGet publish workflow will start automatically on push to `release`.
6. The workflow creates the tag and the GitHub release from the version of `Xrpl` and its section of `CHANGES.md`. Check that they are there.

### Package validation after a release

`dotnet pack` compares a package with the version in `PackageValidationBaselineVersion`, and CI runs it in the job
`compatibility`. `Xrpl`, `Xrpl.BinaryCodec` and `Xrpl.Keypairs` have a baseline. After a release:

1. Set the baseline of each published package to the version just published.
2. `Xrpl.Core` and `Xahau` have `EnablePackageValidation` but no baseline until their first version is on nuget.org. Then add
   `PackageValidationBaselineVersion` to `Xrpl.Core.csproj` and `Xahau.csproj`, which switches the comparison on.

## Mailing Lists

We have a low-traffic mailing list for announcements of new `XrplCSharp` releases. (About 1 email every couple of weeks)

+ [Subscribe to xrpl-announce](https://groups.google.com/g/xrpl-announce)

If you're using the XRP Ledger in production, you should run a [rippled server](https://github.com/ripple/rippled) and subscribe to the ripple-server mailing list as well.

+ [Subscribe to ripple-server](https://groups.google.com/g/ripple-server)
