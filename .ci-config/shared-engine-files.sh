#!/usr/bin/env bash
# Prints the files that Xrpl.Engine.Shared.props lists as SharedEngineFile, one per line, from the
# folder of that file.
#
#   .ci-config/shared-engine-files.sh <Xrpl.Engine.Shared.props>
#
# An item is read from a line of its own. One that is written otherwise would be left out without a
# word, so the number of items has to be the number of paths read.
#
# Exit codes: 0 printed; 2 bad input, or an item that was not read.
set -euo pipefail

props="${1:?usage: shared-engine-files.sh <Xrpl.Engine.Shared.props>}"
[ -f "$props" ] || { echo "list of shared files not found: $props" >&2; exit 2; }

names=$(sed -n 's/.*<SharedEngineFile Include="$(MSBuildThisFileDirectory)\([^"]*\)".*/\1/p' "$props")
items=$( (grep -oE '<SharedEngineFile([[:space:]/>]|$)' "$props" || true) | wc -l)
read_count=$(grep -c . <<< "$names" || true)
if [ "$items" -eq 0 ] || [ "$items" -ne "$read_count" ]; then
    echo "::error::$props has $items SharedEngineFile items, $read_count paths were read from it" >&2
    exit 2
fi
echo "$names"
