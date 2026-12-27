#!/usr/bin/env bash
# Fails when the library Xahau cites a file of xahaud that the watches do not compare.
#
#   .ci-config/check-watched-sources.sh [options]
#
#   --sdk DIR      the sources that are read for citations: Xahau
#   --shared FILE  the engine files that Xahau compiles from Xrpl: Xrpl.Engine.Shared.props
#   --list FILE    the watched paths: xahau-watched-sources.txt
#   --ignore FILE  citations that are not watched: xahau-watched-sources-ignore.txt
#
# A citation is the name of a file of the node (*.cpp, *.h, *.ipp, *.macro) anywhere in a *.cs
# file, with or without a path. It is covered when a watched path ends in it. A name that two
# folders of the node have is covered by either, so list both when both are used.
#
# The shared engine files are ported from rippled and cite its files, which engine-watch compares.
# There every file name on a line that has the word xahaud, in any case, is a citation of xahaud,
# however the line is written, as in `xahaud: View.cpp:302, ReadView.cpp:40`. A name on the next
# line is not seen. Before the files are read, a self-check runs the same reading on examples and
# shows that a citation which is not watched is reported.
#
# Exit codes: 0 covered; 1 a citation is not; 2 bad input, or no citation at all.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
sdk="$root/Xahau"
shared="$root/Xrpl.Engine.Shared.props"
list="$root/.ci-config/xahau-watched-sources.txt"
ignore="$root/.ci-config/xahau-watched-sources-ignore.txt"
while [ $# -gt 0 ]; do
  [ $# -ge 2 ] && [ -n "$2" ] || { echo "$1 needs a value" >&2; exit 2; }
  case "$1" in
    --sdk) sdk="$2" ;;
    --shared) shared="$2" ;;
    --list) list="$2" ;;
    --ignore) ignore="$2" ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
  shift 2
done

[ -d "$sdk" ] || { echo "sources not found: $sdk" >&2; exit 2; }
[ -s "$list" ] || { echo "watched paths not found or empty: $list" >&2; exit 2; }
[ -f "$ignore" ] || { echo "ignore list not found: $ignore" >&2; exit 2; }
[ -f "$shared" ] || { echo "list of shared files not found: $shared" >&2; exit 2; }

names=$(bash "$(dirname "$0")/shared-engine-files.sh" "$shared") || exit 2
shared_files=()
while IFS= read -r name; do
  file="$(dirname "$shared")/$name"
  [ -f "$file" ] || { echo "a shared file of $shared does not exist: $name" >&2; exit 2; }
  shared_files+=("$file")
done <<< "$names"

name_re='([A-Za-z0-9_]+/)*[A-Za-z0-9_]+[.](cpp|h|ipp|macro)\b'

# The citations of xahaud in shared source read from stdin, one per occurrence.
shared_citations() { { grep -i 'xahaud' || true; } | { grep -oE "$name_re" || true; }; }

# unwatched <watched paths> <ignored names> <cited names>: the cited names that no path ends in.
unwatched() {
  awk '
    FILENAME == ARGV[1] { watched[++count] = "/" $0; next }
    FILENAME == ARGV[2] { ignored[$0] = 1; next }
    {
      if ($0 in ignored) next
      suffix = "/" $0
      for (i = 1; i <= count; i++)
        if (substr(watched[i], length(watched[i]) - length(suffix) + 1) == suffix) next
      print
    }
  ' <(printf '%s\n' "$1") <(printf '%s' "$2") <(printf '%s\n' "$3")
}

# Zero citations in the shared files proves something only while the reading is known to find them.
self_check() {
  local line expected got examples=0
  while IFS= read -r line; do
    expected="${line##* => }"
    line="${line% => *}"
    got=$(shared_citations <<< "$line" | tr '\n' ' ')
    got="${got% }"
    [ "${got:-none}" = "$expected" ] \
      || { echo "::error::self-check: '$line' gives '${got:-none}', expected '$expected'" >&2; exit 2; }
    examples=$((examples + 1))
  done <<'EXAMPLES'
// xahaud: View.cpp:302 => View.cpp
/// xahaud: <c>View.cpp:302</c> => View.cpp
// xahaud: `View.cpp:302` => View.cpp
// Xahaud: View.cpp:302 => View.cpp
// xahaud View.cpp:302 => View.cpp
// as xahaud (View.cpp:302) => View.cpp
// xahaud: apply() in View.cpp => View.cpp
// xahaud: src/xrpld/ledger/detail/View.cpp:302 => src/xrpld/ledger/detail/View.cpp
// xahaud: A.cpp:1, 7, B.cpp => A.cpp B.cpp
// xahaud: A.cpp:1 / B.cpp => A.cpp B.cpp
// xahaud: A.cpp:1. B.cpp => A.cpp B.cpp
// xahaud: A.cpp:1 (and B.cpp:2) => A.cpp B.cpp
// rippled: View.cpp:302 => none
#if XAHAU_ENGINE // View.cpp => none
EXAMPLES
  got=$(unwatched "src/a/View.cpp" "" "$(printf 'View.cpp\nOther.cpp')")
  [ "$got" = "Other.cpp" ] \
    || { echo "::error::self-check: a citation that is not watched gives '$got', expected 'Other.cpp'" >&2; exit 2; }
  echo "self-check: $examples spellings read as expected, a citation that is not watched is reported"
}
self_check

cited=$( (find "$sdk" -name '*.cs' -not -path '*/bin/*' -not -path '*/obj/*' -exec cat {} + \
  | grep -oE "$name_re" || true) | sort -u)
[ -n "$cited" ] || { echo "no citation of a file of the node under $sdk: nothing was checked" >&2; exit 2; }

cited_shared=$(cat "${shared_files[@]}" | shared_citations)
echo "$(grep -c . <<< "$cited_shared" || true) citations of a file of xahaud in ${#shared_files[@]} shared files"
cited=$(printf '%s\n%s\n' "$cited" "$cited_shared" | sed '/^$/d' | sort -u)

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

missing=$(unwatched "$watched" "$ignored" "$cited")

echo "$(grep -c . <<< "$cited") files of the node cited under $sdk and in the shared engine files"
if [ -n "$missing" ]; then
  while IFS= read -r name; do
    where=$( (grep -rlwF --include='*.cs' --exclude-dir=bin --exclude-dir=obj "$name" "$sdk" "${shared_files[@]}" || true) \
      | head -3 | tr '\n' ' ')
    echo "NOT WATCHED  $name  (cited in ${where% })"
  done <<< "$missing"
  echo "::error::cited files of xahaud that no watch compares. Add the path to $list, or the name with a reason to $ignore."
  exit 1
fi
echo "All of them are watched or listed as ignored."
