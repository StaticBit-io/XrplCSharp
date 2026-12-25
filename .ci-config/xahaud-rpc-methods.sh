#!/usr/bin/env bash
# Lists the RPC methods of xahaud, one `name ROLE` per line.
#
#   .ci-config/xahaud-rpc-methods.sh <checkout directory | raw.githubusercontent.com/... base URL>
#
# check-rpc-methods.sh calls it with --node xahaud. xahaud registers methods in two ways, both in
# src/xrpld/rpc/detail/Handler.cpp: entries of handlerArray, and addHandler<Class>() calls whose name
# and role are constants of the class, in a header under src/xrpld/rpc/handlers/.
#
# A method this script skips would never be reported as missing from the library, so anything it does
# not understand in either place is an error.
#
# The sources are text to be matched: nothing read from them is run, and only paths and names that
# match a fixed pattern are used to read further files.
#
# Exit codes: 0 listed; 2 a source could not be read or understood.
set -euo pipefail

base="${1:?usage: xahaud-rpc-methods.sh <checkout directory | base URL>}"
handler=src/xrpld/rpc/detail/Handler.cpp

fail() { echo "xahaud-rpc-methods: $*" >&2; exit 2; }

read_source() {
  case "$base" in
    https://*) curl -fsSL --retry 3 "$base/$1" | tr -d '\r' ;;
    *) tr -d '\r' < "$base/$1" ;;
  esac
}

code=$(read_source "$handler") || fail "could not read $handler from $base"

# Prints `entry name ROLE` for the table and `class Name` for each template registration.
registered=$(awk '
  function fail(message) { print "xahaud-rpc-methods: " message > "/dev/stderr"; failed = 1; exit 2 }

  { line = $0; sub(/\/\/.*/, "", line) }

  line ~ /^Handler const handlerArray[[][]][{][ \t]*$/ { tables++; inside = 1; next }
  # Another array would be a second place where methods are registered.
  line ~ /(^|[^A-Za-z0-9_])(const[ \t]+)?Handler([ \t]+const)?[ \t]+[A-Za-z0-9_]+[ \t]*[[]/ ||
  line ~ /(array|vector|initializer_list)<[ \t]*(const[ \t]+)?([A-Za-z0-9_]+::)*Handler[ \t]*(const[ \t]*)?[,>]/ {
    fail("unrecognized array of handlers: " $0)
  }
  inside && line ~ /^[}];[ \t]*$/ { inside = 0; closed++; next }
  inside { table = table " " line; next }

  line ~ /addHandler/ {
    if (line ~ /^[ \t]*addHandler<[A-Za-z0-9_]+>[(][)];[ \t]*$/) {
      sub(/^[ \t]*addHandler</, "", line); sub(/>.*/, "", line); classes[++count] = line
    } else if (line !~ /^[ \t]*addHandler[(][)][ \t]*$/) {
      fail("unrecognized use of addHandler: " $0)
    }
  }

  # The two insertions are the loop over the table and the body of addHandler. Another one would
  # register methods that neither pattern sees.
  line ~ /table_[.]insert[(]/ { inserts++; next }
  line ~ /table_([.](emplace|try_emplace|merge)|[[])/ { fail("unrecognized registration through table_: " $0) }

  END {
    if (failed) exit 2
    if (tables != 1 || closed != 1) fail("expected one handlerArray closed by `};`")
    if (inserts != 2) fail("expected 2 calls of table_.insert, found " inserts + 0)

    entry = "^ *[{] *\"[a-z0-9_]+\" *, *byRef[(] *&do[A-Za-z0-9_]+ *[)] *, *Role::[A-Z]+ *, *[A-Z_]+ *" \
      "(, *[0-9]+ *, *[0-9]+ *)?[}] *(,|$)"
    gsub(/[ \t]+/, " ", table)
    while (table !~ /^ *$/) {
      if (!match(table, entry)) fail("unrecognized entry of handlerArray: " substr(table, 1, 160))
      text = substr(table, 1, RLENGTH); table = substr(table, RLENGTH + 1)
      split(text, quoted, "\"")
      match(text, /Role::[A-Z]+/)
      print "entry", quoted[2], substr(text, RSTART + 6, RLENGTH - 6)
    }
    for (i = 1; i <= count; i++) print "class", classes[i]
  }
' <<< "$code") || exit 2

# The headers of the handlers that Handler.cpp includes, and those they include in turn.
includes() { sed -nE 's|^#include <(xrpld/rpc/handlers/[A-Za-z0-9_]+[.]h)>[[:space:]]*$|src/\1|p'; }

headers=""
pending=$(includes <<< "$code")
seen=" "
while [ -n "$pending" ]; do
  path="${pending%%$'\n'*}"
  if [ "$path" = "$pending" ]; then pending=""; else pending="${pending#*$'\n'}"; fi
  [[ "$seen" == *" $path "* ]] && continue
  seen+="$path "
  text=$(read_source "$path") || fail "could not read $path from $base"
  headers+="$text"$'\n'
  more=$(includes <<< "$text")
  [ -z "$more" ] || pending+="${pending:+$'\n'}$more"
done

# `name ROLE` of one handler class, from the constants it declares.
handler_class() {
  awk -v class="$1" '
    $0 ~ "^class " class "([ \t]*$|[ \t]*[:{]| final)" { inside = 1; next }
    inside && /^[}];/ { exit }
    inside && /^[ \t]*static constexpr char( const ?[*])? name([[][]])? = "[a-z0-9_]+";[ \t]*$/ {
      split($0, quoted, "\""); name = quoted[2]
    }
    inside && /^[ \t]*static constexpr Role role = Role::[A-Z]+;[ \t]*$/ {
      sub(/.*Role::/, ""); sub(/;.*/, ""); role = $0
    }
    END { if (name == "" || role == "") exit 1; print name, role }
  ' <<< "$headers"
}

listing=""
while read -r kind first second; do
  case "$kind" in
    entry) listing+="$first $second"$'\n' ;;
    class)
      method=$(handler_class "$first") || fail "no name and role found for the handler class $first"
      listing+="$method"$'\n' ;;
  esac
done <<< "$registered"

[ -n "$listing" ] || fail "no methods found in $handler"
printf '%s' "$listing"
