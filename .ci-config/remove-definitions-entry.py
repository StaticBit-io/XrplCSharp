#!/usr/bin/env python3
"""Writes a copy of a protocol file with one entry taken out, so that definitions-watch can be
made to fail on purpose.

    .ci-config/remove-definitions-entry.py field|amendment <name> <input> <output>

field removes a field from FIELDS of a definitions.json, amendment one from a source.json.
A name that is not there is an error: a comparison with an unchanged file would pass.
"""
import json
import pathlib
import sys


def main():
    kind, name, source, output = sys.argv[1:5]
    document = json.loads(pathlib.Path(source).read_text(encoding="utf-8"))
    if kind == "field":
        key, name_of = "FIELDS", lambda entry: entry[0]
    elif kind == "amendment":
        key, name_of = "amendments", lambda entry: entry["name"]
    else:
        sys.exit(f"unknown kind {kind!r}")
    kept = [entry for entry in document[key] if name_of(entry) != name]
    if len(kept) == len(document[key]):
        sys.exit(f"{source} has no {kind} {name!r}")
    document[key] = kept
    pathlib.Path(output).write_bytes((json.dumps(document, indent=2) + "\n").encode("utf-8"))
    print(f"{output}: without the {kind} {name!r}")


if __name__ == "__main__":
    main()
