#!/usr/bin/env bash
# Writes Tests/Xahau.Engine.Tests/Fixtures/arithmetic.txt.gz: vectors of the token arithmetic, made by the functions of
# the node itself, which extract.py cuts out of its sources unchanged, at the commit of Xahau/Protocol/source.json.
#
#   bash Tools/XahauArithmetic/run.sh
#
# Nothing makes the vectors again when the pin moves. When one of the files downloaded below differs at the new commit,
# run this by hand and set VectorsCommit of Tests/Xahau.Engine.Tests/TestUArithmetic.cs to that commit.
#
#   XAHAUD_SOURCES      a git clone of xahaud that has the commit; without it the files are downloaded from GitHub.
#   XAHAU_VECTOR_ROUNDS random rounds for each state of fixUniversalNumber; 2000, which the recorded file has.
#
# Needs Docker: the program is compiled and run in a container pinned by digest.
set -euo pipefail

tool=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$tool/../.." && pwd)
image=debian:trixie-slim@sha256:faa19aad47c2bab02ff384beff2e98af8a452d6a089015a639b502e123d48979
rounds=${XAHAU_VECTOR_ROUNDS:-2000}
commit=$(sed -nE 's/.*"commit": *"([0-9a-f]{40})".*/\1/p' "$repo/Xahau/Protocol/source.json" | head -1)
[ -n "$commit" ] || { echo "no commit in Xahau/Protocol/source.json" >&2; exit 2; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

for file in src/libxrpl/protocol/STAmount.cpp src/libxrpl/protocol/Quality.cpp src/libxrpl/protocol/IOUAmount.cpp \
  src/libxrpl/basics/Number.cpp include/xrpl/protocol/XRPAmount.h include/xrpl/protocol/IOUAmount.h \
  include/xrpl/basics/Number.h include/xrpl/beast/utility/Zero.h; do
  mkdir -p "$work/node/$(dirname "$file")"
  if [ -n "${XAHAUD_SOURCES:-}" ]; then
    git -C "$XAHAUD_SOURCES" show "$commit:$file" > "$work/node/$file"
  else
    curl -sSfL --retry 3 -o "$work/node/$file" "https://raw.githubusercontent.com/Xahau/xahaud/$commit/$file"
  fi
done

cp "$tool/extract.py" "$tool/main.inc" "$work/"
cp -r "$tool/stubs" "$work/stubs"

# Paths for programs of Windows, when the script runs in Git Bash there.
mounted=$work
if command -v cygpath > /dev/null; then mounted=$(cygpath -m "$work"); fi

MSYS_NO_PATHCONV=1 docker run --rm -v "$mounted:/work" -e ROUNDS="$rounds" "$image" bash -euc '
  apt-get update -qq
  apt-get install -y -qq --no-install-recommends g++ libboost-dev python3 > /dev/null
  cd /work
  # The headers of the node that are used as they are, without the folders that the stubs replace.
  mkdir -p use/xrpl/protocol use/xrpl/basics use/xrpl/beast/utility
  cp node/include/xrpl/protocol/IOUAmount.h use/xrpl/protocol/
  cp node/include/xrpl/basics/Number.h use/xrpl/basics/
  cp node/include/xrpl/beast/utility/Zero.h use/xrpl/beast/utility/
  python3 extract.py node gen.cpp
  g++ -std=c++20 -O2 -w -DNDEBUG -Iuse -Istubs -include string -include cstdio -include cstdlib -include iostream \
    -include vector -include utility gen.cpp node/src/libxrpl/protocol/IOUAmount.cpp node/src/libxrpl/basics/Number.cpp -o gen
  ./gen "$ROUNDS" > vectors.txt
'

out="$repo/Tests/Xahau.Engine.Tests/Fixtures/arithmetic.txt.gz"
mkdir -p "$(dirname "$out")"
{
  echo "# Made by Tools/XahauArithmetic/run.sh from xahaud $commit"
  grep '^#' "$work/vectors.txt"
  grep -v '^#' "$work/vectors.txt"
} | gzip -n -9 > "$out"
grep '^#' "$work/vectors.txt"
ls -l "$out"
