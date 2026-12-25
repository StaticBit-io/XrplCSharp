#!/usr/bin/env bash
# Checks that every RPC method of a node is either implemented by the SDK or listed as excluded.
#
#   .ci-config/check-rpc-methods.sh [options] [ref]
#
# Without options it compares rippled with Xrpl. For xahaud and the library Xahau:
#
#   .ci-config/check-rpc-methods.sh --node xahaud [ref]
#
#   --node rippled|xahaud  whose methods are compared; rippled when absent. It selects the defaults
#                          of the options below
#   --source PATH          a local copy to read instead of downloading: MethodNames.h for rippled,
#                          a checkout directory of xahaud for xahaud
#   --sdk DIR              the library whose `Command = "..."` values count: Xrpl or Xahau
#   --ignore FILE          the exclusions: rpc-methods-ignore.txt or xahau-rpc-methods-ignore.txt
#
# rippled names every method it accepts in src/xrpld/rpc/MethodNames.h, shared by the dispatch
# table and the command-line parser. The SDK names a method through `Command = "..."` in its
# request models under Xrpl/; those of Xahau through `: base("...")` under Models/Methods/. A method in the first list and not the second is either a gap or
# a deliberate exclusion; exclusions live in .ci-config/rpc-methods-ignore.txt with a reason.
#
# The protocol-watch diff only reports changes after its baseline, so a method added before the
# baseline (get_aggregate_price) was never reported. This check compares the full lists on every
# run instead.
#
# For rippled, ref defaults to RIPPLED_REF, then develop, and METHOD_NAMES_FILE is the same as
# --source. For xahaud, ref defaults to the commit of the release in Xahau/Protocol/source.json, and
# the methods come from Handler.cpp through xahaud-rpc-methods.sh: that node has no list of names.
# RPC_METHODS_IGNORE and SDK_DIR are the same as --ignore and --sdk.
#
# Output lines: ok / GAP (listed as a known gap) / ignored / MISSING / STALE / sdk-only.
# Exit codes: 0 every method is covered; 1 a method is missing or an ignore entry is stale;
# 2 bad input.
set -euo pipefail

node=rippled
source_path=""
sdk_dir="${SDK_DIR:-}"
ignore_file="${RPC_METHODS_IGNORE:-}"
ref=""
while [ $# -gt 0 ]; do
  case "$1" in
    --node|--source|--sdk|--ignore)
      [ $# -ge 2 ] && [ -n "$2" ] || { echo "$1 needs a value" >&2; exit 2; }
      case "$1" in
        --node) node="$2" ;;
        --source) source_path="$2" ;;
        --sdk) sdk_dir="$2" ;;
        --ignore) ignore_file="$2" ;;
      esac
      shift 2 ;;
    -*) echo "unknown option: $1" >&2; exit 2 ;;
    *) ref="${ref:-$1}"; shift ;;
  esac
done

root="$(cd "$(dirname "$0")/.." && pwd)"
min_upstream=60

case "$node" in
  rippled)
    ref="${ref:-${RIPPLED_REF:-develop}}"
    source_path="${source_path:-${METHOD_NAMES_FILE:-}}"
    ignore_file="${ignore_file:-$root/.ci-config/rpc-methods-ignore.txt}"
    sdk_dir="${sdk_dir:-$root/Xrpl}"
    names_file=MethodNames.h ;;
  xahaud)
    if [ -z "$ref" ]; then
      ref=$(sed -nE 's/^[[:space:]]*"commit":[[:space:]]*"([0-9a-f]{40})".*/\1/p' "$root/Xahau/Protocol/source.json")
      [ -n "$ref" ] || { echo "no commit in Xahau/Protocol/source.json" >&2; exit 2; }
    fi
    ignore_file="${ignore_file:-$root/.ci-config/xahau-rpc-methods-ignore.txt}"
    sdk_dir="${sdk_dir:-$root/Xahau}"
    names_file=Handler.cpp ;;
  *) echo "unknown node: $node" >&2; exit 2 ;;
esac

[ -s "$ignore_file" ] || { echo "ignore list not found or empty: $ignore_file" >&2; exit 2; }
[ -d "$sdk_dir" ] || { echo "SDK sources not found: $sdk_dir" >&2; exit 2; }

if [ "$node" = rippled ]; then
  if [ -n "$source_path" ]; then
    header=$(cat "$source_path")
  else
    url="https://raw.githubusercontent.com/XRPLF/rippled/$ref/src/xrpld/rpc/MethodNames.h"
    header=$(curl -fsSL --retry 3 "$url") || { echo "could not fetch $url" >&2; exit 2; }
  fi

  # `inline constexpr std::string_view kAccountInfo{"account_info"};`. Fewer names than a release
  # has ever had means the file moved or changed shape; fail rather than compare a partial list.
  upstream=$( (tr -d '\r' <<< "$header" \
    | grep -oE 'string_view[[:space:]]+k[A-Za-z0-9_]+[[:space:]]*\{[[:space:]]*"[a-z0-9_]+"' || true) \
    | sed -E 's/.*"([a-z0-9_]+)"$/\1/' | sort -u)
  count=$(grep -c . <<< "$upstream" || true)
else
  source_path="${source_path:-https://raw.githubusercontent.com/Xahau/xahaud/$ref}"
  listing=$(bash "$root/.ci-config/xahaud-rpc-methods.sh" "$source_path") || exit 2
  upstream=$(cut -d' ' -f1 <<< "$listing" | sort -u)
  count=$(grep -c . <<< "$upstream")
fi

if [ "$count" -lt "$min_upstream" ]; then
  echo "parsed $count method names from $names_file at $ref, expected at least $min_upstream" >&2
  exit 2
fi

# `Command = "account_info"`, not `SubCommand = "create"`: path_find subcommands are not methods.
sdk=$( (grep -rhoE --include='*.cs' '(^|[^A-Za-z0-9_])Command[[:space:]]*=[[:space:]]*"[a-z0-9_]+"' "$sdk_dir" || true) \
  | sed -E 's/.*"([a-z0-9_]+)"$/\1/' | sort -u)
# The request classes of Xahau pass the name to the constructor of their base class. Only that counts: the
# initializer `: base("name")` that follows a `public ...Request()` line. Comments are left out.
if [ -d "$sdk_dir/Models/Methods" ]; then
  sdk=$( { echo "$sdk"
      find "$sdk_dir/Models/Methods" -name '*.cs' -exec cat {} + | tr -d '\r' | awk '
        /^[ \t]*\/\// { next }
        /^[ \t]*public [A-Za-z0-9_]+Request[(][)]/ { constructor = 1 }
        constructor && match($0, /: *base[(]"[a-z0-9_]+"[)]/) {
          split(substr($0, RSTART, RLENGTH), quoted, "\""); print quoted[2]; constructor = 0; next
        }
        constructor && /[{;]/ { constructor = 0 }
      '
    } | grep . | sort -u || true)
fi
# Xahau may still have none, and then every method is reported as missing.
[ -n "$sdk" ] || [ "$node" = xahaud ] || { echo "no Command = \"...\" values found under $sdk_dir" >&2; exit 2; }

# `name  # category: reason`. An entry without a reason is rejected: the list is only worth
# keeping while each line says why.
ignored=""
while IFS= read -r line; do
  line="${line%$'\r'}"
  [[ "$line" =~ ^[[:space:]]*(#|$) ]] && continue
  if ! [[ "$line" =~ ^[[:space:]]*([a-z0-9_]+)[[:space:]]+#[[:space:]]*(.*[^[:space:]])[[:space:]]*$ ]]; then
    echo "malformed ignore entry (expected 'name  # category: reason'): $line" >&2
    exit 2
  fi
  name="${BASH_REMATCH[1]}"
  reason="${BASH_REMATCH[2]}"
  ignored+="$name"$'\t'"$reason"$'\n'
done < "$ignore_file"
[ -n "$ignored" ] || { echo "no entries parsed from $ignore_file" >&2; exit 2; }

dupes=$(cut -f1 <<< "$ignored" | grep . | sort | uniq -d)
[ -z "$dupes" ] || { echo "duplicate ignore entries: $dupes" >&2; exit 2; }

echo "$node $ref: $count methods; SDK: $(grep -c . <<< "$sdk") methods"
status=0

while IFS= read -r name; do
  reason=$(awk -F'\t' -v n="$name" '$1 == n { print $2; exit }' <<< "$ignored")
  if grep -qxF "$name" <<< "$sdk"; then
    echo "ok         $name"
  elif [ -z "$reason" ]; then
    echo "MISSING    $name"; status=1
  elif [[ "$reason" == gap* ]]; then
    echo "GAP        $name  # $reason"
  else
    echo "ignored    $name  # $reason"
  fi
done <<< "$upstream"

while IFS=$'\t' read -r name reason; do
  [ -n "$name" ] || continue
  if ! grep -qxF "$name" <<< "$upstream"; then
    echo "STALE      $name  # no longer in $names_file"; status=1
  elif grep -qxF "$name" <<< "$sdk"; then
    echo "STALE      $name  # implemented now, drop the entry"; status=1
  fi
done <<< "$ignored"

# Names the SDK sends that the node does not register: Clio-only methods (nft_info, nft_history)
# are expected. Reported, never a failure.
while IFS= read -r name; do
  [ -z "$name" ] || grep -qxF "$name" <<< "$upstream" || echo "sdk-only   $name"
done <<< "$sdk"

exit "$status"
