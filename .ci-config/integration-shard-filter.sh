#!/usr/bin/env bash
# Prints the `dotnet test --filter` of one integration shard.
#
#   .ci-config/integration-shard-filter.sh <shard> [list [base]]
#
# Shards named in the list run the classes listed for them; the shard after the last one listed
# runs every other test of the base filter. A class is matched as ".<Class>." within its fully
# qualified test name, so TestIBookCrossing does not also take TestIBookCrossingAmm.
#
# The list is integration-shards.txt and the base filter TestI, those of the XRPL shards, unless
# given: integration-xahau passes xahau-integration-shards.txt and
# FullyQualifiedName~.TestI&TestCategory!=Large.
set -euo pipefail

shard="${1:?usage: integration-shard-filter.sh <shard> [list [base]]}"
list="${2:-$(dirname "$0")/integration-shards.txt}"
base="${3:-TestI}"

last=$(grep -v '^#' "$list" | awk 'NF == 2 { print $1 }' | sort -n | tail -1)
if [ "$shard" -le "$last" ]; then
  classes=$(grep -v '^#' "$list" | awk -v s="$shard" 'NF == 2 && $1 == s { printf "%sFullyQualifiedName~.%s.", sep, $2; sep = "|" }')
  [ -n "$classes" ] || { echo "shard $shard lists no class" >&2; exit 1; }
  echo "$base&($classes)"
elif [ "$shard" -eq $((last + 1)) ]; then
  echo "$base$(grep -v '^#' "$list" | awk 'NF == 2 { printf "&FullyQualifiedName!~.%s.", $2 }')"
else
  echo "shard $shard is beyond the last one, $((last + 1))" >&2
  exit 1
fi
