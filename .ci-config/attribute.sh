#!/usr/bin/env bash
# Throwaway: which commit of the base changes which case.
set -euo pipefail
repo=$(pwd)
work=$RUNNER_TEMP/attr
mkdir -p "$work/out"
stages="published e1278720^ e1278720 33a2999c 8841cab2 484a2a2c 7d5e9131 3b5426e6"
n=0
for stage in $stages; do
  dir=$work/$n
  mkdir -p "$dir/src" "$dir/program"
  cp "$repo"/Tools/EngineCompare/*.cs "$repo"/Tools/EngineCompare/*.csproj "$dir/program/"
  cp "$repo/nuget.config" "$dir/program/"
  sed -i 's/new\[\] { 10, 100, 1000 }/new[] { 10, 100 }/' "$dir/program/Program.cs"
  if [ "$stage" = published ]; then
    arg=-p:PublishedXrpl=$(cut -d' ' -f1 "$repo/.ci-config/engine-reference.txt")
  else
    git archive "$stage" Base Xrpl Xrpl.Core nuget.config | tar -x -C "$dir/src"
    arg=-p:EngineRoot=$dir/src
  fi
  dotnet build "$dir/program/EngineCompare.csproj" -c Release -o "$dir/out" $arg -v:quiet > "$dir/build.log" || { cat "$dir/build.log"; exit 1; }
  dotnet "$dir/out/EngineCompare.dll" alloc "$dir/alloc.tsv" > /dev/null
  echo "ALLOC stage $stage: $(grep -E '(offer/10/own-price/fresh|offer/100/own-price/fresh|offer/10/one-price/fresh|retained.offer/10/own)' "$dir/alloc.tsv" | cut -f2,3 | tr '\n\t' '  ')"
  rm -rf "$dir"
  echo "stage $n is $stage"
  n=$((n+1))
done
