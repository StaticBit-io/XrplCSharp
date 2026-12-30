#!/usr/bin/env python3
"""Compares a test run of integration-xahau with xahau-expected-tests.txt.

    .ci-config/check-xahau-tests.py RESULTS.trx [RESULTS.trx ...] [--expected EXPECTED.txt]

The run is in one file for each shard: the numbers are those of all of them together. A test that is in two
files ran in two shards, which is an error as well.

`dotnet test` succeeds when its filter matches nothing and when every test is inconclusive. This
fails when the number of tests that ran is not the expected one, or when the tests that did not run
are not those the file lists.

Exit codes: 0 as expected; 1 not; 2 bad input.
"""
import argparse
import pathlib
import re
import sys
import xml.etree.ElementTree as ElementTree

NAMESPACE = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def bad_input(message):
    print(f"::error::{message}")
    sys.exit(2)


def read_expected(path):
    count, listed = None, set()
    for number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        if not line.strip() or line.startswith("#"):
            continue
        if match := re.fullmatch(r"ran (\d+)", line.strip()):
            count = int(match[1])
        elif match := re.fullmatch(r"inconclusive (\S+)\s+# \S.*", line.strip()):
            listed.add(match[1])
        else:
            bad_input(f"{path}:{number}: cannot read '{line}'")
    if not count:
        bad_input(f"{path} has no line 'ran <n>' with n above 0")
    return count, listed


def read_results(path):
    """Each result of one file: the full name of its test and its outcome."""
    if not path.is_file():
        bad_input(f"{path} does not exist: the test run did not finish")
    root = ElementTree.parse(path).getroot()
    names = {}
    for test in root.iterfind("t:TestDefinitions/t:UnitTest", NAMESPACE):
        method = test.find("t:TestMethod", NAMESPACE)
        names[test.get("id")] = f"{method.get('className')}.{method.get('name')}"
    return [(names[result.get("testId")], result.get("outcome"))
            for result in root.iterfind("t:Results/t:UnitTestResult", NAMESPACE)]


def main():
    parser = argparse.ArgumentParser(description="Compares a test run with the expected tests.")
    parser.add_argument("results", nargs="+", type=pathlib.Path)
    parser.add_argument("--expected", type=pathlib.Path,
                        default=pathlib.Path(__file__).with_name("xahau-expected-tests.txt"))
    arguments = parser.parse_args()
    expected = arguments.expected
    count, listed = read_expected(expected)

    ran, not_run, files, twice = 0, set(), {}, set()
    for path in arguments.results:
        for name, outcome in read_results(path):
            if files.setdefault(name, path) != path:
                twice.add(name)
            # A failed test ran; `dotnet test` itself reports it. Every other outcome is a test that
            # checked nothing: Assert.Inconclusive and [Ignore] both come out as NotExecuted.
            if outcome in ("Passed", "Failed"):
                ran += 1
            else:
                not_run.add(name)

    print(f"{ran} tests ran, {count} expected; {len(not_run)} did not run")
    problems = [f"{name} is in the results of more than one shard" for name in sorted(twice)]
    problems += [f"{name} did not run and is not listed in {expected.name}" for name in sorted(not_run - listed)]
    problems += [f"{name} is listed in {expected.name} but was not skipped: remove its line"
                 for name in sorted(listed - not_run)]
    if ran < count:
        problems.append(f"only {ran} tests ran, {expected.name} expects {count}")
    elif ran > count:
        problems.append(f"{ran} tests ran, {expected.name} expects {count}: raise the number to {ran}")
    for problem in problems:
        print(f"::error::{problem}")
    sys.exit(1 if problems else 0)


if __name__ == "__main__":
    main()
