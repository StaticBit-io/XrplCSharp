#!/usr/bin/env python3
"""Writes xahau-genesis.json, the ledger the Xahau stand starts from.

    .ci-config/generate-xahau-genesis.py [--source FILE] [--base FILE] [--output FILE]

The base is cfg/genesis.json of the xahaud release, which the project ships for local use. It is
downloaded at the commit named in source.json unless --base gives a copy. Taken from it are the
funded account rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh and the fees.

The amendments are replaced by those source.json marks enabledInLedger, retired ones included:
the base lags behind mainnet and lists some that mainnet never enabled.

The governance and reward hooks the base installs on the funded account are dropped, so that no
hook takes part in its transactions. A test that needs a hook installs it.

Run it again whenever source.json changes.
"""
import argparse
import json
import pathlib
import re
import sys
import urllib.request

FUNDED_ACCOUNT = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh"
BASE_URL = "https://raw.githubusercontent.com/Xahau/xahaud/{commit}/cfg/genesis.json"
CI_CONFIG = pathlib.Path(__file__).resolve().parent


def read_base(path, commit):
    if path is not None:
        return json.loads(path.read_text(encoding="utf-8"))
    with urllib.request.urlopen(BASE_URL.format(commit=commit), timeout=60) as response:
        return json.load(response)


def single_entry(state, entry_type):
    entries = [entry for entry in state if entry["LedgerEntryType"] == entry_type]
    if len(entries) != 1:
        sys.exit(f"the base has {len(entries)} {entry_type} entries, expected 1")
    return entries[0]


def main():
    parser = argparse.ArgumentParser(description="Writes the ledger the Xahau stand starts from.")
    parser.add_argument("--source", type=pathlib.Path,
                        default=CI_CONFIG.parent / "Xahau" / "Protocol" / "source.json")
    parser.add_argument("--base", type=pathlib.Path,
                        help="cfg/genesis.json of the release; downloaded when omitted")
    parser.add_argument("--output", type=pathlib.Path, default=CI_CONFIG / "xahau-genesis.json")
    arguments = parser.parse_args()

    source = json.loads(arguments.source.read_text(encoding="utf-8"))
    enabled = sorted(entry["id"] for entry in source["amendments"] if entry["enabledInLedger"])
    if not enabled or not all(re.fullmatch("[0-9A-F]{64}", identifier) for identifier in enabled):
        sys.exit(f"{arguments.source} has no usable list of enabled amendments")

    base = read_base(arguments.base, source["commit"])["ledger"]
    state = base["accountState"]

    account = single_entry(state, "AccountRoot")
    if account["Account"] != FUNDED_ACCOUNT:
        sys.exit(f"the base funds {account['Account']}, expected {FUNDED_ACCOUNT}")
    amendments = dict(single_entry(state, "Amendments"), Amendments=enabled)

    # Only the members the node reads. The hashes of the base would describe another state, and
    # the node computes its own.
    genesis = {
        "generated": f"by .ci-config/generate-xahau-genesis.py from xahaud {source['release']}",
        "ledger": {
            "ledger_index": base["ledger_index"],
            "close_time": base["close_time"],
            "close_time_resolution": base["close_time_resolution"],
            "total_coins": base["total_coins"],
            "accountState": [account, amendments, single_entry(state, "FeeSettings")],
        },
    }
    arguments.output.write_bytes((json.dumps(genesis, indent=2) + "\n").encode("utf-8"))
    print(f"{arguments.output}: {len(enabled)} amendments")


if __name__ == "__main__":
    main()
