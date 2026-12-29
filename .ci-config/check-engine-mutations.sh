#!/usr/bin/env bash
# The proof is tested: each patch of .ci-config/engine-mutations breaks one rule of the quotes, and the tests have to fail.
#
#   .ci-config/check-engine-mutations.sh [--list] [name ...]
#
# Run by hand, from any folder of a checkout. It tests the commit that is checked out, with the patches as they are in the
# folder, in a clone of its own in a temporary folder, which is removed at the end: the checkout is not touched. One run at
# a time: a second one is refused.
#
# Without a patch every suite has to be green. For each patch then the unit tests run, one project after the other until
# one of them fails, and those of the stand only when no unit test fails. A patch names in its second line a test that has
# to be among the failed ones. The stand is one of its own, built anew for each patch that needs it, on the ports
# XAHAU_MUTATIONS_RPC_PORT (5135) and XAHAU_MUTATIONS_WS_PORT (6136); its image, xahaud-release:mutations, stays. It needs
# Docker, the .NET SDK, git and Python.
#
# ENGINE_MUTATIONS_REPORT names a file that gets the table too.
#
# Exit codes: 0 every fault was found by the test that its patch names; 1 a fault was not found or only by another test,
# or its patch did not apply or build, or its run said nothing; 2 nothing is proven: bad arguments, another run, or the
# tests are not green without a patch.
set -euo pipefail

usage() { sed -n '2,/^set /p' "$0" | sed '$d' | sed 's/^# \{0,1\}//'; }

root=$(git -C "$(dirname "$0")" rev-parse --show-toplevel)
patches="$root/.ci-config/engine-mutations"

list=0
names=()
for argument in "$@"; do
    case "$argument" in
        --list) list=1 ;;
        --help | -h) usage; exit 0 ;;
        -*) echo "unknown option: $argument" >&2; exit 2 ;;
        *) names+=("$argument") ;;
    esac
done
if [ "${#names[@]}" -eq 0 ]; then
    for patch in "$patches"/*.patch; do
        [ -f "$patch" ] || { echo "no patches in $patches" >&2; exit 2; }
        name=$(basename "$patch" .patch)
        names+=("$name")
    done
fi
what_it_breaks() { sed -n '1s/^# *//p' "$patches/$1.patch"; }
expected_test() { sed -n '2s/^# Found by: *//p' "$patches/$1.patch" | tr -d '\r'; }

for name in "${names[@]}"; do
    [ -f "$patches/$name.patch" ] || { echo "no such fault: $name" >&2; exit 2; }
    [ -n "$(expected_test "$name")" ] || { echo "the second line of $name.patch names no test: '# Found by: Class.Test'" >&2; exit 2; }
done

if [ "$list" -eq 1 ]; then
    for name in "${names[@]}"; do
        printf '%s\t%s\n' "$name" "$(what_it_breaks "$name")"
    done
    exit 0
fi

python=python3
"$python" -c '' >/dev/null 2>&1 || python=python

rpc_port=${XAHAU_MUTATIONS_RPC_PORT:-5135}
ws_port=${XAHAU_MUTATIONS_WS_PORT:-6136}
stand_name=xahau-mutations

# Two runs would share the stand, and one would take it down under the other.
lock="${TMPDIR:-/tmp}/$stand_name.lock"
if ! mkdir "$lock" 2>/dev/null; then
    echo "another run has $lock; remove the folder if no run is left" >&2
    exit 2
fi
trap 'rmdir "$lock"' EXIT

work=$(mktemp -d)
tree="$work/tree"
compose="$tree/.ci-config/docker-compose.mutations.yml"
stand_is_up=0

# -p is above the name in the file and above COMPOSE_PROJECT_NAME: nothing may reach the stand of another.
stand() { docker compose -p "$stand_name" -f "$compose" "$@"; }

stand_down() {
    [ "$stand_is_up" -eq 1 ] || return 0
    stand down -v >/dev/null 2>&1 || echo "the stand $stand_name was not taken down" >&2
    stand_is_up=0
}

cleanup() {
    stand_down
    cd "$root"
    rm -rf "$work" 2>/dev/null || { sleep 5; rm -rf "$work" || echo "left behind: $work" >&2; }
    rmdir "$lock"
}
trap cleanup EXIT
trap 'exit 130' INT TERM

if [ -n "$(git -C "$root" status --porcelain -- . ':!.ci-config/engine-mutations' ':!.ci-config/check-engine-mutations.sh')" ]; then
    echo "note: the checkout has uncommitted changes, which are not tested" >&2
fi
git clone -q --shared --no-checkout "$root" "$tree"
git -C "$tree" checkout -q --detach "$(git -C "$root" rev-parse HEAD)"

# The stand of the repository under names and ports of its own.
sed -e "s/container_name: xahaud-service$/container_name: $stand_name-node/" \
    -e "s/container_name: xahaud-ledger-acceptor$/container_name: $stand_name-acceptor/" \
    -e "s/image: xahaud-release:local$/image: xahaud-release:mutations/" \
    -e "s/127\.0\.0\.1:5105:5005/127.0.0.1:$rpc_port:5005/" \
    -e "s/127\.0\.0\.1:6106:6006/127.0.0.1:$ws_port:6006/" \
    "$tree/.ci-config/docker-compose.xahau.yml" > "$compose"
for expected in "$stand_name-node" "$stand_name-acceptor" "xahaud-release:mutations" "$rpc_port:5005" "$ws_port:6006"; do
    grep -qF -- "$expected" "$compose" || { echo "the compose file of the stand is not the one this script rewrites: no '$expected'" >&2; exit 2; }
done

cd "$tree"

# Runs one suite. Sets suite_failed to the failed tests, one per line.
# Returns 0 the suite ran, 1 it did not build, 2 it says nothing: no test ran, or the run failed without a failed test.
run_suite() {
    local label=$1 project=$2 filter=$3 results="$work/results/$1" log="$work/$1.log" status=0 summary
    suite_failed=""
    if ! dotnet build "$project" -maxcpucount:4 -nodeReuse:false -p:UseSharedCompilation=false > "$log" 2>&1; then
        grep -E "error [A-Z]+[0-9]+" "$log" | head -5 >&2 || tail -20 "$log" >&2
        return 1
    fi
    rm -rf "$results"
    dotnet test "$project" --no-build --settings test.runsettings --filter "$filter" \
        --blame-hang-timeout 10m --logger "trx;LogFileName=$label.trx" --results-directory "$results" > "$log" 2>&1 || status=$?
    # The number of tests that ran, then the failed ones.
    summary=$("$python" -I -c '
import sys, xml.etree.ElementTree as ET
ns = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
root = ET.parse(sys.argv[1]).getroot()
classes = {t.get("id"): t.find(ns + "TestMethod").get("className").split(",")[0].rsplit(".", 1)[-1]
           for t in root.iter(ns + "UnitTest")}
results = [r for r in root.iter(ns + "UnitTestResult")]
print(sum(1 for r in results if r.get("outcome") in ("Passed", "Failed")))
for r in results:
    if r.get("outcome") not in ("Passed", "NotExecuted", "Inconclusive"):
        print(classes.get(r.get("testId"), "?") + "." + r.get("testName"))
' "$results/$label.trx" 2>/dev/null | tr -d '\r') || { tail -20 "$log" >&2; return 2; }
    suite_failed=$(sed 1d <<< "$summary")
    if [ "$(head -1 <<< "$summary")" -eq 0 ] || { [ "$status" -ne 0 ] && [ -z "$suite_failed" ]; }; then
        tail -20 "$log" >&2
        return 2
    fi
}

engine_suite() { run_suite engine Tests/Xahau.Engine.Tests/Xahau.Engine.Tests.csproj 'FullyQualifiedName~.TestU'; }
library_suite() { run_suite library Tests/Xahau.Tests/Xahau.Tests.csproj 'FullyQualifiedName~.TestU'; }
xrpl_suite() { run_suite xrpl Tests/Xrpl.Tests/Xrpl.Tests.csproj 'FullyQualifiedName~XrplTests.Xrpl.Amounts.TestU'; }

# Whether the node of the stand has a validated ledger to work with, asked until it has, for $1 seconds at most. A test
# that fails on a stand that is not there finds nothing.
stand_answers() {
    "$python" -I -c '
import json, sys, time, urllib.request
end = time.monotonic() + float(sys.argv[2])
while True:
    try:
        request = urllib.request.Request(sys.argv[1], b"{\"method\":\"server_info\"}")
        with urllib.request.urlopen(request, timeout=5) as answer:
            if json.load(answer)["result"]["info"]["validated_ledger"]["seq"] >= 3:
                sys.exit(0)
    except (OSError, KeyError, ValueError):
        pass
    if time.monotonic() >= end:
        sys.exit(1)
    time.sleep(1)
' "http://127.0.0.1:$rpc_port" "$1" || { echo "the stand $stand_name does not answer with a validated ledger" >&2; return 1; }
}

# The tests of the stand that quote, on a stand that no earlier run has written to.
stand_suite() {
    suite_failed=""
    stand_is_up=1
    stand down -v >/dev/null 2>&1 || true
    stand up -d --build > "$work/stand.log" 2>&1 || { tail -20 "$work/stand.log" >&2; return 2; }
    stand_answers 90 || { stand_down; return 2; }
    local code=0
    XAHAU_TEST_NODE_URL="http://localhost:$rpc_port" XAHAU_TEST_NODE_WS_URL="ws://localhost:$ws_port" \
        run_suite stand Tests/Xahau.Tests/Xahau.Tests.csproj \
        '(FullyQualifiedName~.TestIQuote|FullyQualifiedName~.TestIMarketLoader)&TestCategory!=Large' || code=$?
    # A node that died during the run has failed its tests by itself.
    stand_answers 10 || code=2
    stand_down
    return "$code"
}

stand_is_green=0
green() {
    local code=0
    "$1" || code=$?
    if [ "$code" -ne 0 ] || [ -n "$suite_failed" ]; then
        echo "the $1 is not green without a patch; nothing is proven" >&2
        head -20 <<< "$suite_failed" >&2
        exit 2
    fi
}

echo "without a patch"
for suite in engine_suite library_suite xrpl_suite; do
    SECONDS=0
    green "$suite"
    echo "  $suite green, ${SECONDS}s"
done

rows=()
bad=0

# A row of the table: the fault, where it was found, the first tests that failed.
row() {
    rows+=("| $1 | $2 | $3 | $4 |")
    echo "  $2: $3"
}

first_tests() {
    local count shown
    count=$(grep -c . <<< "$1")
    shown=$(head -3 <<< "$1" | sed 's/|/\\|/g' | paste -sd ';' - | sed 's/;/; /g')
    if [ "$count" -gt 3 ]; then shown="$shown; and $((count - 3)) more"; fi
    echo "$shown"
}

# Whether a test is among the failed ones; a row of a data-driven test has its values after the name.
has_test() {
    local failed
    while IFS= read -r failed; do
        case "$failed" in "$2" | "$2 "* | "$2("*) return 0 ;; esac
    done <<< "$1"
    return 1
}

# Runs the suites given and collects what failed in "found". Returns what run_suite says when one of them proves nothing.
collect() {
    local suite code
    for suite in "$@"; do
        code=0
        "$suite" || code=$?
        [ "$code" -eq 0 ] || return "$code"
        if [ -n "$suite_failed" ]; then found+="${found:+$'\n'}$suite_failed"; fi
    done
}

for name in "${names[@]}"; do
    echo "$name"
    SECONDS=0
    what=$(what_it_breaks "$name")
    git -C "$tree" checkout -q -- .
    if ! git -C "$tree" apply "$patches/$name.patch"; then
        row "$name" "$what" "PATCH DOES NOT APPLY" "-"
        bad=1
        continue
    fi

    found=""
    where=unit
    code=0
    collect engine_suite || code=$?
    if [ "$code" -eq 0 ] && [ -z "$found" ]; then
        collect library_suite || code=$?
    fi
    # The engine of a file of Xrpl is that of Xrpl too, which has tests of its own.
    if [ "$code" -eq 0 ] && [ -z "$found" ] && grep -q '^+++ b/Xrpl/' "$patches/$name.patch"; then
        collect xrpl_suite || code=$?
        where="unit (Xrpl)"
    fi
    if [ "$code" -eq 0 ] && [ -z "$found" ]; then
        where=stand
        if [ "$stand_is_green" -eq 0 ]; then
            git -C "$tree" checkout -q -- .
            green stand_suite
            stand_is_green=1
            git -C "$tree" apply "$patches/$name.patch"
        fi
        collect stand_suite || code=$?
    fi

    if [ "$code" -eq 1 ]; then
        row "$name" "$what" "DOES NOT BUILD" "-"
        bad=1
    elif [ "$code" -ne 0 ]; then
        row "$name" "$what" "THE RUN SAYS NOTHING" "-"
        bad=1
    elif [ -z "$found" ]; then
        row "$name" "$what" "NOT FOUND" "-"
        bad=1
    elif ! has_test "$found" "$(expected_test "$name")"; then
        row "$name" "$what" "FOUND BY ANOTHER TEST" "$(first_tests "$found")"
        bad=1
    else
        row "$name" "$what" "$where" "$(first_tests "$found")"
    fi
    echo "  ${SECONDS}s"
done

table=$(
    echo "| Fault | What it breaks | Found by | Failed tests |"
    echo "| --- | --- | --- | --- |"
    printf '%s\n' "${rows[@]}"
)
echo
echo "$table"
if [ -n "${ENGINE_MUTATIONS_REPORT:-}" ]; then
    case "$ENGINE_MUTATIONS_REPORT" in
        /* | [A-Za-z]:*) report=$ENGINE_MUTATIONS_REPORT ;;
        *) report="$root/$ENGINE_MUTATIONS_REPORT" ;;
    esac
    echo "$table" > "$report"
fi
exit "$bad"
