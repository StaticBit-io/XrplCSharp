#!/usr/bin/env python3
"""Checks that every test coverage.json names ran and passed.

    .ci-config/check-xahau-coverage.py RESULTS.trx [RESULTS.trx ...]

The files have to be those of one run: a file left from an earlier one would answer for a test that did not
run this time. So they have to be in one folder, and it may hold no other TRX file.

coverage.json names unit and integration tests, so integration-xahau gives it the results of both.
A test that was skipped, is inconclusive, failed or is not in the results at all is an error.
xahau-coverage-by-hand.txt, which gives the link to a run by hand, excuses a test that did not run here
or was skipped, and not one that failed.

Options: --coverage FILE, --by-hand FILE (for trying the script on another table).

Exit codes: 0 all passed; 1 not; 2 bad input.
"""
import argparse
import json
import pathlib
import re
import sys
import xml.etree.ElementTree as ElementTree

NAMESPACE = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
ROOT = pathlib.Path(__file__).resolve().parent.parent


def bad_input(message):
    print(f"::error::{message}")
    sys.exit(2)


def read_named(path):
    named = {}
    for entry in json.loads(path.read_text(encoding="utf-8-sig")):
        for operation in entry["operations"]:
            for cell in ("succeeds", "refused"):
                test = operation[cell]
                if not test.startswith("none: "):
                    named.setdefault(test, set()).add(entry["amendment"])
    if not named:
        bad_input(f"{path} names no test")
    return named


def read_by_hand(path):
    listed = set()
    for number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        if not line.strip() or line.startswith("#"):
            continue
        if not (match := re.fullmatch(r"(\S+)\s+(https://\S+)\s+# \S.*", line.strip())):
            bad_input(f"{path}:{number}: cannot read '{line}'")
        listed.add(match[1])
    return listed


def read_outcomes(paths):
    """The outcomes of each test; a data-driven test has one for each row."""
    folders = {path.resolve().parent for path in paths}
    if len(folders) != 1:
        bad_input("the results are in more than one folder: give the files of one run")
    given = {path.resolve() for path in paths}
    if others := sorted(str(path) for path in folders.pop().glob("*.trx") if path.resolve() not in given):
        bad_input(f"the folder holds results that were not given, of another run perhaps: {', '.join(others)}")
    outcomes = {}
    for path in paths:
        if not path.is_file():
            bad_input(f"{path} does not exist: the test run did not finish")
        root = ElementTree.parse(path).getroot()
        names = {}
        for test in root.iterfind("t:TestDefinitions/t:UnitTest", NAMESPACE):
            method = test.find("t:TestMethod", NAMESPACE)
            names[test.get("id")] = f"{method.get('className')}.{method.get('name')}"
        for result in root.iterfind("t:Results/t:UnitTestResult", NAMESPACE):
            outcomes.setdefault(names[result.get("testId")], set()).add(result.get("outcome"))
    return outcomes


def main():
    parser = argparse.ArgumentParser(description="Checks that every test coverage.json names passed.")
    parser.add_argument("results", nargs="+", type=pathlib.Path)
    parser.add_argument("--coverage", type=pathlib.Path,
                        default=ROOT / "Tests" / "Xahau.Tests" / "coverage.json")
    parser.add_argument("--by-hand", type=pathlib.Path,
                        default=ROOT / ".ci-config" / "xahau-coverage-by-hand.txt")
    arguments = parser.parse_args()

    named = read_named(arguments.coverage)
    by_hand = read_by_hand(arguments.by_hand)
    outcomes = read_outcomes(arguments.results)

    problems = [f"{test} is listed in {arguments.by_hand.name} and not named in the table: remove its line"
                for test in sorted(by_hand - named.keys())]
    for test, amendments in sorted(named.items()):
        found = outcomes.get(test)
        passed = found == {"Passed"}
        if test in by_hand:
            if passed:
                problems.append(f"{test} passed here: remove its line from {arguments.by_hand.name}")
            elif found is not None and found != {"NotExecuted"}:
                problems.append(f"{test} failed here, which a run by hand does not excuse: {', '.join(sorted(found))}")
        elif not passed:
            state = "did not run" if found is None else "did not pass: " + ", ".join(sorted(found))
            problems.append(f"{test} {state} (named for {', '.join(sorted(amendments))})")

    print(f"{len(named)} tests are named in the table, {len(by_hand)} of them run by hand")
    for problem in problems:
        print(f"::error::{problem}")
    sys.exit(1 if problems else 0)


if __name__ == "__main__":
    main()
