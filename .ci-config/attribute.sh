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
  if [ "$stage" = published ]; then
    arg=-p:PublishedXrpl=$(cut -d' ' -f1 "$repo/.ci-config/engine-reference.txt")
  else
    git archive "$stage" Base Xrpl Xrpl.Core nuget.config | tar -x -C "$dir/src"
    arg=-p:EngineRoot=$dir/src
  fi
  dotnet build "$dir/program/EngineCompare.csproj" -c Release -o "$dir/out" $arg -v:quiet > "$dir/build.log" || { cat "$dir/build.log"; exit 1; }
  dotnet "$dir/out/EngineCompare.dll" run 20261226 20000 "$work/out/$n.tsv" --threads 8
  rm -rf "$dir"
  echo "stage $n is $stage"
  n=$((n+1))
done
python3 "$repo/.ci-config/attribute.py" "$work/out"
