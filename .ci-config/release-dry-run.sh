#!/usr/bin/env bash
# Tries a release without publishing anything: packs the packages of packages.txt, checks them
# (check-packages.py), puts those nuget.org does not have yet into a local feed - the release
# skips the others, so users get the published ones - and restores, builds and runs
# applications against that feed and nuget.org, on net10.0 and net11.0:
#   Xrpl alone, Xahau alone, both;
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
declare -A versions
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
# X402 as well: it is published with the Xrpl of its release.
new_app X402 "Xrpl.X402.AspNetCore:${versions[Xrpl.X402.AspNetCore]}" <<PROGRAM
using System;
using Xrpl.X402.AspNetCore;
Console.WriteLine(new InMemorySettledPaymentStore().GetType().Assembly.GetName().FullName);
PROGRAM

run_app XrplOnly "Xrpl Xrpl.Core Xrpl.BinaryCodec Xrpl.Keypairs Xrpl.AddressCodec" "Xahau" "$@"
run_app XahauOnly "Xahau Xrpl.Core Xrpl.BinaryCodec Xrpl.Keypairs Xrpl.AddressCodec" "Xrpl" "$@"
run_app Both "Xrpl Xahau Xrpl.Core Xrpl.BinaryCodec Xrpl.Keypairs Xrpl.AddressCodec" "" "$@"
run_app X402 "Xrpl.X402.AspNetCore Xrpl.X402 Xrpl Xrpl.Core" "Xahau" "$@"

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
