#!/usr/bin/env bash
# Compares the engine of Xrpl.Amounts built from this checkout with that of the published package
# of .ci-config/engine-reference.txt: results on the same generated inputs, allocation and, when
# asked for, time. Tools/EngineCompare is the program; both builds are made outside the repository,
# each from its own copy of it.
#
#   bash .ci-config/compare-engines.sh
#
#   ENGINE_COMPARE_DIR    where to work; a new temporary folder when unset. The results stay there.
#   ENGINE_COMPARE_TIME   1 measures time too, over ten rounds. CI sets it for a change of the engine.
#   ENGINE_COMPARE_SEED   the seed of the inputs. The expected differences belong to the default one.
#
# A difference that a correction makes on purpose goes to .ci-config/engine-expected-differences.jsonl:
# the run writes actual-differences.jsonl into the working folder, one line per case that differs,
# with every field before and after. Take the lines of the new cases from it and give each its reason.
set -euo pipefail

repo=$(cd "$(dirname "$0")/.." && pwd)
seed=${ENGINE_COMPARE_SEED:-20261226}
cases=20000
read -r version hash < "$repo/.ci-config/engine-reference.txt"

work=${ENGINE_COMPARE_DIR:-$(mktemp -d)}
mkdir -p "$work/feed"
work=$(cd "$work" && pwd)

# Paths for programs of Windows, when the script runs in Git Bash there.
native() { if command -v cygpath > /dev/null; then cygpath -m "$1"; else printf '%s' "$1"; fi; }

echo "== Xrpl $version of nuget.org"
package="$work/feed/xrpl.$version.nupkg"
[ -f "$package" ] || curl -sfL --retry 3 -o "$package" "https://api.nuget.org/v3-flatcontainer/xrpl/$version/xrpl.$version.nupkg"
actual=$(openssl dgst -sha512 -binary "$package" | base64 | tr -d '\n')
if [ "$actual" != "$hash" ]; then
  echo "error: the package of $version has SHA-512 $actual, .ci-config/engine-reference.txt has $hash" >&2
  exit 1
fi

for side in ref new; do
  rm -rf "${work:?}/$side"
  mkdir -p "$work/$side"
  cp "$repo"/Tools/EngineCompare/*.cs "$repo"/Tools/EngineCompare/*.csproj "$work/$side/"
done

# The reference restores Xrpl from the file whose hash was checked, into a folder of its own:
# a package of the same version that is already on the machine would not be that file.
cat > "$work/ref/nuget.config" <<CONFIG
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="checked" value="$(native "$work/feed")" />
    <add key="nuget" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="checked"><package pattern="Xrpl" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
CONFIG
cp "$repo/nuget.config" "$work/new/nuget.config"

echo "== Build"
rm -rf "$work/packages/xrpl"
NUGET_PACKAGES=$(native "$work/packages") dotnet build "$(native "$work/ref/EngineCompare.csproj")" -c Release -o "$(native "$work/ref/bin/out")" \
  -p:PublishedXrpl="$version" -maxcpucount:4 -nodeReuse:false -v:quiet
dotnet build "$(native "$work/new/EngineCompare.csproj")" -c Release -o "$(native "$work/new/bin/out")" \
  -p:EngineRoot="$(native "$repo")" -maxcpucount:4 -nodeReuse:false -v:quiet

# Both builds would agree on everything if both took the same engine, which after a release is easy:
# the reference has to restore the package, and the other side the project.
taken() { # <side> <package|project>
  local assets="$work/$1/obj/project.assets.json" entry kind
  entry=$(grep -A1 -E '^      "Xrpl/[^"]+": \{' "$assets" | head -2) || entry=''
  kind=$(printf '%s\n' "$entry" | sed -nE 's/.*"type": "([a-z]+)".*/\1/p')
  echo "$1: $(printf '%s\n' "$entry" | sed -nE 's/.*"(Xrpl\/[^"]+)".*/\1/p'), a $kind"
  if [ "$kind" != "$2" ]; then
    echo "error: the $1 side has Xrpl as a '$kind', not as a $2: the two sides may be one engine" >&2
    exit 1
  fi
}
taken ref package
grep -q "\"Xrpl/$version\"" "$work/ref/obj/project.assets.json" || { echo "error: the reference did not restore Xrpl $version" >&2; exit 1; }
taken new project

run() { # <side> <arguments of the program>
  local side=$1
  shift
  (cd "$work" && dotnet "$side/bin/out/EngineCompare.dll" "$@")
}

threads=$(nproc)
[ "$threads" -ge 8 ] || threads=8
echo "== Run, $threads threads"
run ref run "$seed" "$cases" ref.tsv --threads "$threads"
run new run "$seed" "$cases" new.tsv --threads "$threads"
ls -l "$work"/ref.tsv "$work"/new.tsv

status=0

echo "== One thread gives the same file as several"
run new run "$seed" 2000 one.tsv --threads 1
run new run "$seed" 2000 many.tsv --threads 8
if ! cmp "$work/one.tsv" "$work/many.tsv"; then
  echo "error: the results depend on the number of threads"
  status=1
fi

echo "== Counts"
run new counts new.tsv || status=1

echo "== Results against $version"
run new compare ref.tsv new.tsv "$(native "$repo/.ci-config/engine-expected-differences.jsonl")" --write actual-differences.jsonl || status=1

echo "== Allocation against $version"
# Side by side: the count is of allocated bytes, which the other process does not change.
run ref alloc ref.alloc.tsv > "$work/ref.alloc.log" &
reference=$!
run new alloc new.alloc.tsv
wait "$reference"
run new alloc-limits ref.alloc.tsv new.alloc.tsv || status=1

# The reference, the new build and the reference again, in turns, a process each. The books of 1,000
# offers are in the first three rounds only, see Bench in Program.cs.
measure() { # <name> <over file> <cells to measure, empty for all> [over before]
  local name=$1 over=$2 cells=$3 round first=() current=() again=()
  for round in 1 2 3 4 5 6 7 8 9 10; do
    run ref bench "$name.$round.first.tsv" "$round" $cells
    run new bench "$name.$round.new.tsv" "$round" $cells
    run ref bench "$name.$round.again.tsv" "$round" $cells
    first+=("$name.$round.first.tsv")
    current+=("$name.$round.new.tsv")
    again+=("$name.$round.again.tsv")
  done

  join() { local IFS=,; echo "$*"; }
  run new time-limits "$(join "${first[@]}")" "$(join "${current[@]}")" "$(join "${again[@]}")" "$over" ${4:-}
}

if [ "${ENGINE_COMPARE_TIME:-0}" = 1 ]; then
  echo "== Time against $version"
  measure time over.first.txt "" || status=1
  if [ -s "$work/over.first.txt" ]; then
    # A cell over the limit is measured once more; only one that is over both times fails.
    cells=$(sed -E 's|/[a-z]+\r?$||' "$work/over.first.txt" | sort -u | paste -sd, -)
    echo "== Time once more: $cells"
    measure time-again over.both.txt "$cells" over.first.txt || status=1
  fi
fi

echo "== Results in $work"
[ "$status" = 0 ] && echo "The engine agrees with $version." || echo "The engine does not agree with $version, see above."
exit "$status"
