#!/usr/bin/env bash
# Fails when the library Xahau cites a file of xahaud that the watches do not compare.
#
#   .ci-config/check-watched-sources.sh [options]
#
#   --sdk DIR      the sources that are read for citations: Xahau
#   --list FILE    the watched paths: xahau-watched-sources.txt
#   --ignore FILE  citations that are not watched: xahau-watched-sources-ignore.txt
#
# A citation is the name of a file of the node (*.cpp, *.h, *.ipp, *.macro) anywhere in a *.cs
# file, with or without a path. It is covered when a watched path ends in it. A name that two
# folders of the node have is covered by either, so list both when both are used.
#
# Exit codes: 0 covered; 1 a citation is not; 2 bad input, or no citation at all.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
sdk="$root/Xahau"
list="$root/.ci-config/xahau-watched-sources.txt"
ignore="$root/.ci-config/xahau-watched-sources-ignore.txt"
while [ $# -gt 0 ]; do
  [ $# -ge 2 ] && [ -n "$2" ] || { echo "$1 needs a value" >&2; exit 2; }
  case "$1" in
    --sdk) sdk="$2" ;;
    --list) list="$2" ;;
    --ignore) ignore="$2" ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
  shift 2
done

[ -d "$sdk" ] || { echo "sources not found: $sdk" >&2; exit 2; }
[ -s "$list" ] || { echo "watched paths not found or empty: $list" >&2; exit 2; }
[ -f "$ignore" ] || { echo "ignore list not found: $ignore" >&2; exit 2; }

cited=$( (find "$sdk" -name '*.cs' -not -path '*/bin/*' -not -path '*/obj/*' -exec cat {} + \
  | grep -oE '([A-Za-z0-9_]+/)*[A-Za-z0-9_]+[.](cpp|h|ipp|macro)\b' || true) | sort -u)
[ -n "$cited" ] || { echo "no citation of a file of the node under $sdk: nothing was checked" >&2; exit 2; }

watched=$(sed -E 's/\r$//; /^[[:space:]]*(#|$)/d' "$list")
[ -n "$watched" ] || { echo "no paths in $list" >&2; exit 2; }

# `name  # reason`.
ignored=""
while IFS= read -r line; do
  line="${line%$'\r'}"
  [[ "$line" =~ ^[[:space:]]*(#|$) ]] && continue
  [[ "$line" =~ ^([A-Za-z0-9_./]+)[[:space:]]+#[[:space:]]*[^[:space:]] ]] \
    || { echo "malformed ignore entry (expected 'name  # reason'): $line" >&2; exit 2; }
  ignored+="${BASH_REMATCH[1]}"$'\n'
done < "$ignore"

missing=$(awk '
  FILENAME == ARGV[1] { watched[++count] = "/" $0; next }
  FILENAME == ARGV[2] { ignored[$0] = 1; next }
  {
    if ($0 in ignored) next
    suffix = "/" $0
    for (i = 1; i <= count; i++)
      if (substr(watched[i], length(watched[i]) - length(suffix) + 1) == suffix) next
    print
  }
' <(echo "$watched") <(printf '%s' "$ignored") <(echo "$cited"))

echo "$(grep -c . <<< "$cited") files of the node cited under $sdk"
if [ -n "$missing" ]; then
  while IFS= read -r name; do
    where=$(grep -rlwF --include='*.cs' --exclude-dir=bin --exclude-dir=obj "$name" "$sdk" | head -3 | tr '\n' ' ' || true)
    echo "NOT WATCHED  $name  (cited in ${where% })"
  done <<< "$missing"
  echo "::error::cited files of xahaud that no watch compares. Add the path to $list, or the name with a reason to $ignore."
  exit 1
fi
echo "All of them are watched or listed as ignored."
