#!/usr/bin/env bash
# Packs the packages of .ci-config/packages.txt into one directory, in Release.
# Usage: pack-packages.sh <directory> [arguments of "dotnet pack"...]
set -euo pipefail
out=${1:?usage: pack-packages.sh <directory> [dotnet pack arguments]}
shift
cd "$(dirname "$0")/.."

# Not on stdin: dotnet would read the rest of the list.
while read -r id project _ <&3; do
    [[ -z "$id" || "$id" == \#* ]] && continue
    dotnet pack "$project" -c Release -o "$out" "$@"
done 3< .ci-config/packages.txt
