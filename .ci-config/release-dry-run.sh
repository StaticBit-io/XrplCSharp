#!/usr/bin/env bash
# Tries a release without publishing anything: packs the packages of packages.txt, checks them
# (check-packages.py), puts those nuget.org does not have yet into a local feed - the release
# skips the others, so users get the published ones - and restores, builds and runs
# applications against that feed and nuget.org, on net10.0 and net11.0:
#   Xrpl alone, Xahau alone, both, and both computing an offer in one program, without a node;
#   Xahau beside the last Xrpl from before Xrpl.Core, which must fail with CS0433.
# Pushes nothing and needs no key. Everything it makes outside bin/ and obj/ is in one temporary
# directory, which it removes; the applications have a packages folder of their own there, so the
# machine's cache cannot stand in for the feed.
# Arguments are passed on to every dotnet build and pack (e.g. -maxcpucount:4 -nodeReuse:false).
# Needs curl, jq, Python 3 and the .NET 10 and 11 SDKs.
set -euo pipefail
cd "$(dirname "$0")/.."

# It declares the types that are in Xrpl.Core now; nothing later may take its place here.
last_unsplit_xrpl=11.32.1
targets=(net10.0 net11.0)

python=python3
"$python" -c '' 2>/dev/null || python=python

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
# Git Bash: dotnet does not read /tmp paths out of a configuration file.
if command -v cygpath > /dev/null; then work=$(cygpath -m "$work"); fi
mkdir "$work/packed" "$work/feed" "$work/apps"

bash .ci-config/pack-packages.sh "$work/packed" "$@"
"$python" -I .ci-config/check-packages.py "$work/packed"

# A list that cannot be read in full stops the run, also while nothing is published.
bash .ci-config/shared-engine-files.sh Xrpl.Engine.Shared.props > /dev/null

echo "== Local feed"
declare -A versions on_nuget
core_is_new=false
release_tag=$(git tag -l 'v*' --sort=-v:refname | sed -n 1p)
if [ -z "$release_tag" ]; then
    echo "::warning::no release tag in this checkout: sources were not compared with the last release"
fi
while read -r id project _ <&3; do
    [[ -z "$id" || "$id" == \#* ]] && continue
    files=("$work/packed/$id".[0-9]*.nupkg)
    file=$(basename "${files[0]}" .nupkg)
    version=${file#"$id".}
    versions[$id]=$version

    # An answer other than "these versions" or "no such package" stops the run.
    code=$(curl -sS --retry 3 -o "$work/index.json" -w '%{http_code}' \
        "https://api.nuget.org/v3-flatcontainer/${id,,}/index.json")
    case $code in
        200) published=$(jq --arg v "${version,,}" '.versions | index($v) != null' "$work/index.json") ;;
        404)
            published=false
            if [ "$id" = Xrpl.Core ]; then core_is_new=true; fi
            ;;
        *) echo "::error::nuget.org answered $code for $id"; exit 1 ;;
    esac

    on_nuget[$id]=$published
    if [ "$published" = true ]; then
        echo "$id $version: on nuget.org, the release skips it"
        # A warning only: not every change in a project's directory has to reach its users.
        if [ -n "$release_tag" ]; then
            changed=0
            bash .ci-config/release-changed-sources.sh "$release_tag" "$project" || changed=$?
            case $changed in
                0) ;;
                1)
                    # The tags follow the version of Xrpl: a release that leaves it as it was makes none,
                    # and no ref names what it published.
                    after=""
                    if [ "$id" != Xrpl ]; then
                        after=", unless this version was published after that tag with the change in it (only a new version of Xrpl makes a tag)"
                    fi
                    echo "::warning::$id $version is on nuget.org, but its sources differ from $release_tag: the release will not publish the change$after"
                    ;;
                *) exit "$changed" ;;
            esac
        fi
    else
        cp "${files[0]}" "$work/feed/"
        echo "$id $version: would be published"
    fi
done 3< .ci-config/packages.txt

# The release that brings Xrpl.Core is the first whose Xrpl can stand next to it; the documents
# name that version by hand. Once Xrpl.Core is published the number is history and stays.
if [ "$core_is_new" = true ]; then
    xrpl=${versions[Xrpl]}
    for document in Xahau/README.md Xrpl.Core/README.md CHANGES.md; do
        named=$(grep 'lowest `Xrpl` version' "$document" | grep -oE '[0-9]+\.[0-9]+\.[0-9]+' | sort -u || true)
        if [ "$named" != "$xrpl" ]; then
            echo "::error file=$document::the lowest Xrpl version named is '$named', this release publishes Xrpl $xrpl"
            exit 1
        fi
    done
fi

export NUGET_PACKAGES="$work/packages"

# new_app <name> <package:version>...; Program.cs is read from stdin.
new_app() {
    local name=$1 app=$work/apps/$1 reference references=""
    shift
    mkdir "$app"
    for reference in "$@"; do
        references+="    <PackageReference Include=\"${reference%:*}\" Version=\"[${reference#*:}]\" />"$'\n'
    done
    cat > "$app/$name.csproj" <<PROJECT
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFrameworks>$(IFS=';'; echo "${targets[*]}")</TargetFrameworks>
    <Nullable>disable</Nullable>
  </PropertyGroup>
  <ItemGroup>
$references  </ItemGroup>
</Project>
PROJECT
    cat > "$app/nuget.config" <<CONFIG
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="release" value="$work/feed" />
    <add key="nuget" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <fallbackPackageFolders>
    <clear />
  </fallbackPackageFolders>
</configuration>
CONFIG
    cat > "$app/Program.cs"
}

# resolved <app> <id>: the version of a package in the restore of an application, empty if absent.
resolved() {
    jq -r --arg prefix "$2/" '.libraries | keys[] | select(startswith($prefix)) | ltrimstr($prefix)' \
        "$work/apps/$1/obj/project.assets.json" | tr -d '\r'
}

# run_app <name> <ids it must have, at this release's versions> <ids it must not have> <arguments>
run_app() {
    local name=$1 present=$2 absent=$3 id target
    shift 3
    echo "== Application $name"
    dotnet build "$work/apps/$name" "$@"
    for id in $present; do
        if [ "$(resolved "$name" "$id")" != "${versions[$id]}" ]; then
            echo "::error::$name restored $id '$(resolved "$name" "$id")', not ${versions[$id]}"
            exit 1
        fi
    done
    for id in $absent; do
        if [ -n "$(resolved "$name" "$id")" ]; then
            echo "::error::$name restored $id, which it must not depend on"
            exit 1
        fi
    done
    for target in "${targets[@]}"; do
        echo "-- $name on $target"
        dotnet run --project "$work/apps/$name" -f "$target" --no-build
    done
}

# Each program signs offline and builds a client, which takes the codec, the keys and the core.
xrpl_part='
    XrplWallet xrplWallet = XrplWallet.Generate();
    Dictionary<string, object> xrplPayment = new Dictionary<string, object>
    {
        ["TransactionType"] = "Payment",
        ["Account"] = xrplWallet.ClassicAddress,
        ["Destination"] = "rrrrrrrrrrrrrrrrrrrrBZbvji",
        ["Amount"] = "1",
        ["Fee"] = "12",
        ["Sequence"] = 1u,
    };
    Console.WriteLine($"Xrpl signed {xrplWallet.Sign(xrplPayment).Hash} {"memo".ConvertStringToHex()}");
    Console.WriteLine(new XrplClient("ws://localhost:6006").GetType().Assembly.GetName().FullName);'
xrpl_usings='using Xrpl.Client;
using Xrpl.Utils;
using Xrpl.Wallet;'
# The key is the publicly documented genesis account of a standalone network.
xahau_part='
    using LedgerKey key = LedgerKey.FromSeed("snoPBrXtMeMyMHUVTgbuqAfg1SUTb");
    XahauWallet xahauWallet = new XahauWallet(key, XahauNetwork.Testnet);
    JsonObject xahauPayment = new JsonObject
    {
        ["TransactionType"] = "Payment",
        ["Account"] = xahauWallet.Account,
        ["Destination"] = "rrrrrrrrrrrrrrrrrrrrBZbvji",
        ["Amount"] = "1",
        ["Fee"] = "10",
        ["Sequence"] = 1,
        ["NetworkID"] = 21338,
    };
    Console.WriteLine($"Xahau signed {xahauWallet.Sign(xahauPayment).Hash}");
    Console.WriteLine(new XahauClient("ws://localhost:6006", XahauNetwork.Testnet).GetType().Assembly.GetName().FullName);'
xahau_usings='using System.Text.Json.Nodes;
using Xahau.Client;
using Xahau.Wallet;
using Xrpl.Core;'
common='using System;
using System.Collections.Generic;'

new_app XrplOnly "Xrpl:${versions[Xrpl]}" <<PROGRAM
$common
$xrpl_usings
$xrpl_part
PROGRAM
new_app XahauOnly "Xahau:${versions[Xahau]}" <<PROGRAM
$common
$xahau_usings
$xahau_part
PROGRAM
new_app Both "Xrpl:${versions[Xrpl]}" "Xahau:${versions[Xahau]}" <<PROGRAM
$common
$xrpl_usings
$xahau_usings
$xrpl_part
$xahau_part
PROGRAM
# An offer of Xrpl.Amounts and a quote of Xahau.Quotes in one file, so that both engines, which are built from the same
# source files, run in one process. The ledger of Xahau has the amendments that are enabled in the one of the pin.
enabled=$(jq -r '[.amendments[] | select(.enabledInLedger) | "\"" + .id + "\""] | join(", ")' Xahau/Protocol/source.json | tr -d '\r')
[ -n "$enabled" ] || { echo "::error::no enabled amendment in Xahau/Protocol/source.json"; exit 1; }
sed "s/__ENABLED__/$enabled/" <<'PROGRAM' | new_app Quotes "Xrpl:${versions[Xrpl]}" "Xahau:${versions[Xahau]}"
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xahau.Client;
using Xahau.Json;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Utils;
using Xrpl.AddressCodec;
using Xrpl.Amounts;
using Xrpl.Models.Common;
using Xrpl.Utils.Hashes;
using Xrpl.Wallet;
using XahauAmount = Xahau.Models.Common.XahauAmount;
using XahauOffer = Xahau.Models.Transactions.OfferCreate;
using XrplOffer = Xrpl.Models.Transactions.OfferCreate;
using static Xrpl.Models.Common.Common;

// The same trade on both sides: a maker sells 1 USD for 1,000,000 native drops, and a taker buys it.
string issuer = XrplWallet.Generate().ClassicAddress;
string maker = XrplWallet.Generate().ClassicAddress;
string taker = XrplWallet.Generate().ClassicAddress;

IssuedCurrency usd = new IssuedCurrency { Currency = "USD", Issuer = issuer };
XrplAmount dollar = XrplAmount.Parse(usd, "1");
XrplAmount price = XrplAmount.Parse(new IssuedCurrency { Currency = "XRP" }, "1000000");
DexAccount Holder(string address) => new DexAccount { Address = address, Balance = 100_000_000UL, OwnerCount = 2, Sequence = 10 };
DexSnapshot snapshot = new DexSnapshot
{
    ParentCloseTime = 800_000_000,
    ReserveBase = 1_000_000,
    ReserveIncrement = 200_000,
    Accounts = new[] { Holder(issuer), Holder(maker), Holder(taker) },
    TrustLines = new[] { new DexTrustLine { Account = maker, Balance = XrplAmount.Parse(usd, "10"), Limit = XrplAmount.Parse(usd, "1000"), Reserve = true } },
    Offers = new[]
    {
        new DexOffer
        {
            Index = Hashes.HashOfferId(maker, 1), Account = maker, TakerPays = price, TakerGets = dollar,
            Quality = XrplQuality.FromAmounts(price, dollar),
        },
    },
};
OfferCrossingResult crossing = OfferCreateCrossing.Cross(snapshot, new XrplOffer
{
    Account = taker,
    TakerPays = dollar.ToCurrency(),
    TakerGets = price.ToCurrency(),
    Fee = new Currency { Value = "10" },
    Sequence = 10,
});
Check(crossing.EngineResult == "tesSUCCESS", "Xrpl.Amounts answered " + crossing.EngineResult);
// An offer that is only placed succeeds too: what was paid and received shows that the maker's offer was taken.
Console.WriteLine($"Xrpl.Amounts paid {crossing.Paid}, received {crossing.Received}");
Check(crossing.Paid.Equals(price), $"Xrpl.Amounts paid {crossing.Paid}, not {price}");
Check(crossing.Received.Equals(dollar), $"Xrpl.Amounts received {crossing.Received}, not {dollar}");

XahauOffer offer = new XahauOffer
{
    Account = taker,
    TakerPays = XahauAmount.Issued("USD", issuer, "1"),
    TakerGets = XahauAmount.Native(1_000_000),
    Fee = XahauAmount.Native(10),
    Sequence = 5,
};
IXahauClient client = DispatchProxy.Create<IXahauClient, Node>();
((Node)(object)client).Fill(issuer, maker, taker, new string[] { __ENABLED__ });
XahauMarket market = await XahauMarket.LoadAsync(client, new XahauTransaction[] { offer });
XahauOfferQuote quote = market.Quote(offer).RequireSuccess();
Check(quote.Spent == XahauAmount.Native(1_000_000), "Xahau.Quotes spent " + quote.Spent);
Check(quote.Received == XahauAmount.Issued("USD", issuer, "1"), "Xahau.Quotes received " + quote.Received);
Console.WriteLine($"Xrpl.Amounts {crossing.EngineResult}, Xahau.Quotes {quote.EngineResult}: spent {quote.Spent}, received {quote.Received}");

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

// A node that answers the loader of Xahau.Quotes from a dictionary, as far as this one offer asks.
public class Node : DispatchProxy
{
    private static readonly string Hash = new string('A', 64);
    private readonly Dictionary<string, JsonObject> _entries = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
    private JsonObject _offer;
    private JsonObject _directory;

    public void Fill(string issuer, string maker, string taker, string[] enabled)
    {
        Put(LedgerIds.Amendments(), "Amendments", new JsonObject
        {
            ["Amendments"] = new JsonArray(enabled.Select(id => (JsonNode)JsonValue.Create(id)).ToArray()),
        });
        Put(LedgerIds.FeeSettings(), "FeeSettings", new JsonObject
        {
            ["BaseFeeDrops"] = "10", ["ReserveBaseDrops"] = "1000000", ["ReserveIncrementDrops"] = "200000",
        });
        foreach (string address in new[] { issuer, maker, taker })
        {
            Put(LedgerIds.AccountRoot(address), "AccountRoot", new JsonObject
            {
                ["Account"] = address, ["Balance"] = "100000000", ["Flags"] = 0, ["OwnerCount"] = 2, ["Sequence"] = 5,
            });
        }

        // The maker holds 10 USD. A line is kept from the side of its low account.
        bool makerIsLow = string.CompareOrdinal(Id(maker), Id(issuer)) < 0;
        JsonObject Usd(string value, string of) => new JsonObject { ["currency"] = "USD", ["issuer"] = of, ["value"] = value };
        Put(LedgerIds.RippleState(maker, issuer, "USD"), "RippleState", new JsonObject
        {
            ["Balance"] = Usd(makerIsLow ? "10" : "-10", "rrrrrrrrrrrrrrrrrrrrBZbvji"),
            ["LowLimit"] = Usd(makerIsLow ? "1000" : "0", makerIsLow ? maker : issuer),
            ["HighLimit"] = Usd(makerIsLow ? "0" : "1000", makerIsLow ? issuer : maker),
            ["Flags"] = makerIsLow ? 0x00010000u : 0x00020000u,
        });

        // The book of the maker's offer: the hash of its two assets, then the price, 1,000,000 drops for each USD.
        byte[] book = new byte[82];
        book[1] = (byte)'B';
        "USD"u8.CopyTo(book.AsSpan(34));
        XrplCodec.DecodeAccountID(issuer).CopyTo(book, 62);
        string directory = Convert.ToHexString(SHA512.HashData(book), 0, 24) + "5B038D7EA4C68000";
        string index = LedgerIds.Offer(maker, 100);
        _offer = Put(index, "Offer", new JsonObject
        {
            ["Account"] = maker, ["Sequence"] = 100, ["TakerPays"] = "1000000", ["TakerGets"] = Usd("1", issuer),
            ["BookDirectory"] = directory, ["BookNode"] = "0",
        });
        _directory = Put(directory, "DirectoryNode", new JsonObject { ["RootIndex"] = directory, ["Indexes"] = new JsonArray(index) });
    }

    protected override object Invoke(MethodInfo targetMethod, object[] args)
    {
        if (targetMethod.Name == "get_Network")
            return XahauNetwork.Testnet;
        if (targetMethod.Name == "Request" && args[0] is XahauRequest request)
        {
            return typeof(Node).GetMethod(nameof(Answer), BindingFlags.NonPublic | BindingFlags.Instance)
                .MakeGenericMethod(targetMethod.GetGenericArguments()).Invoke(this, new object[] { request });
        }
        throw new NotSupportedException("The loader has no business with " + targetMethod.Name);
    }

    private Task<XahauResponse<T>> Answer<T>(XahauRequest request)
    {
        JsonObject answer;
        switch (request)
        {
            case LedgerRequest:
                answer = new JsonObject
                {
                    ["ledger"] = new JsonObject { ["ledger_index"] = 100, ["ledger_hash"] = Hash, ["close_time"] = 800000000, ["closed"] = true },
                };
                break;
            case LedgerEntryRequest entry:
                string id = entry.Selector.Value().GetValue<string>();
                if (!_entries.TryGetValue(id, out JsonObject node))
                {
                    JsonObject absent = new JsonObject
                    {
                        ["error"] = "entryNotFound",
                        ["error_code"] = 98,
                        ["request"] = new JsonObject { ["command"] = "ledger_entry", ["index"] = id, ["ledger_hash"] = Hash },
                        ["status"] = "error",
                    };
                    // The task carries the refusal, as that of a client does: a throw here would reach the loader wrapped
                    // in the exception of the reflective call.
                    return Task.FromException<XahauResponse<T>>(
                        new XahauNodeException(new XahauRawJson(JsonSerializer.SerializeToUtf8Bytes(absent))));
                }
                answer = new JsonObject { ["index"] = id, ["node"] = node.DeepClone() };
                break;
            case BookOffersRequest book:
                answer = new JsonObject
                {
                    ["offers"] = book.TakerPays.IsNative ? new JsonArray(_offer.DeepClone()) : new JsonArray(),
                };
                break;
            case LedgerDataRequest data:
                // The directories that follow the marker: the one of the maker's offer, or none.
                bool follows = string.CompareOrdinal((string)_directory["index"], data.Marker.Value.GetString()) > 0;
                answer = new JsonObject { ["state"] = follows ? new JsonArray(_directory.DeepClone()) : new JsonArray() };
                break;
            default:
                throw new NotSupportedException("No answer to " + request.GetType().Name);
        }

        answer["ledger_hash"] = Hash;
        answer["ledger_index"] = 100;
        answer["validated"] = true;
        T result = JsonSerializer.Deserialize<T>(answer.ToJsonString(), XahauJsonOptions.Default);
        return Task.FromResult(new XahauResponse<T>(result));
    }

    private static string Id(string account) => Convert.ToHexString(XrplCodec.DecodeAccountID(account));

    private JsonObject Put(string index, string type, JsonObject fields)
    {
        fields["LedgerEntryType"] = type;
        fields["index"] = index;
        _entries[index] = fields;
        return fields;
    }
}
PROGRAM
# X402 as well.
new_app X402 "Xrpl.X402.AspNetCore:${versions[Xrpl.X402.AspNetCore]}" <<PROGRAM
using System;
using Xrpl.X402.AspNetCore;
Console.WriteLine(new InMemorySettledPaymentStore().GetType().Assembly.GetName().FullName);
PROGRAM

run_app XrplOnly "Xrpl Xrpl.Core Xrpl.BinaryCodec Xrpl.Keypairs Xrpl.AddressCodec" "Xahau" "$@"
run_app XahauOnly "Xahau Xrpl.Core Xrpl.BinaryCodec Xrpl.Keypairs Xrpl.AddressCodec" "Xrpl" "$@"
run_app Both "Xrpl Xahau Xrpl.Core Xrpl.BinaryCodec Xrpl.Keypairs Xrpl.AddressCodec" "" "$@"
run_app Quotes "Xrpl Xahau Xrpl.Core Xrpl.BinaryCodec Xrpl.Keypairs Xrpl.AddressCodec" "" "$@"
# A version that is on nuget.org already keeps the dependencies it was published with, so an X402 that this
# release skips restores the Xrpl of its own release.
x402_present="Xrpl.X402.AspNetCore"
if [ "${on_nuget[Xrpl.X402.AspNetCore]}" = false ]; then x402_present+=" Xrpl.X402 Xrpl Xrpl.Core"; fi
run_app X402 "$x402_present" "Xahau" "$@"

echo "== Application OldXrpl: Xahau beside Xrpl $last_unsplit_xrpl, expected to fail"
new_app OldXrpl "Xrpl:$last_unsplit_xrpl" "Xahau:${versions[Xahau]}" <<PROGRAM
using System;
using Xrpl.Utils;
// The type by name: a call of one of its extension methods is CS0121 instead.
Console.WriteLine(typeof(StringConversion).FullName);
PROGRAM
# A restore that fails would not show what the pair does.
dotnet restore "$work/apps/OldXrpl"
if dotnet build "$work/apps/OldXrpl" --no-restore "$@" > "$work/old.log" 2>&1; then
    cat "$work/old.log"
    echo "::error::Xahau beside Xrpl $last_unsplit_xrpl built; the documented lowest Xrpl version no longer holds"
    exit 1
fi
# A log without an error code must still reach the report below.
errors=$(grep -oE 'error [A-Z]+[0-9]+' "$work/old.log" | sort -u || true)
if [ "$errors" != "error CS0433" ]; then
    cat "$work/old.log"
    echo "::error::the build failed, but not with CS0433 alone: $errors"
    exit 1
fi
grep -m1 -oE 'error CS0433.*' "$work/old.log"

echo "Release dry run passed."
