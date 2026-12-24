#!/usr/bin/env bash
# Lists the RPC methods of xahaud.
set -euo pipefail
grep -oE '^ +\{"[a-z0-9_]+"' "$1/src/xrpld/rpc/detail/Handler.cpp" | sed -E 's/.*"([a-z0-9_]+)"/\1 USER/'
