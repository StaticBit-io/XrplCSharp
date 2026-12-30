#!/usr/bin/env python3
"""Writes Tests/Xahau.Tests/Vectors/stand.json from the ledgers of a stand on which the integration tests ran.

    python3 Tools/XahauVectors/record_stand.py [--node URL] [--output FILE]

For the types that the ledgers of the public networks did not give, so that the readers are compared with bytes of a
node all the same. A line has the form of those of the other files, with the network "stand". The file is a record:
it does not have to be made again, and XahauVectors does not touch it.
"""
import argparse
import json
import pathlib
import sys
import urllib.request

TRANSACTIONS = ["CheckCash", "OracleDelete", "PaymentChannelClaim", "PaymentChannelFund"]
ENTRIES = ["AppLoader", "ImportVLSequence", "LedgerHashes", "PayChannel"]
# The id of the newest LedgerHashes object. No metadata names it, because closing a ledger writes it.
LEDGER_HASHES = "B4979A36CDC7F3D3D5C31A4EAE2AC7D7209DDA877588B9AFC66799692AB0D66B"


def call(node, method, **parameters):
    body = json.dumps({"method": method, "params": [dict(parameters, api_version=2)]}).encode()
    request = urllib.request.Request(node, body, {"Content-Type": "application/json"})
    with urllib.request.urlopen(request, timeout=60) as response:
        return json.load(response)["result"]


def line(kind, type_, ledger, hash_, blob, value):
    return {"kind": kind, "type": type_, "network": "stand", "ledger": ledger, "hash": hash_, "blob": blob,
            "json": value}


def entry(node, type_, ledger, index):
    as_json = call(node, "ledger_entry", index=index, ledger_index=ledger, binary=False)
    as_bytes = call(node, "ledger_entry", index=index, ledger_index=ledger, binary=True)
    if "node" not in as_json or "node_binary" not in as_bytes:
        return None
    return line("entry", type_, ledger, index, as_bytes["node_binary"], as_json["node"])


def main():
    root = pathlib.Path(__file__).resolve().parents[2]
    parser = argparse.ArgumentParser(description="Records vectors from the stand.")
    parser.add_argument("--node", default="http://127.0.0.1:5105")
    parser.add_argument("--output", type=pathlib.Path, default=root / "Tests" / "Xahau.Tests" / "Vectors" / "stand.json")
    arguments = parser.parse_args()
    node = arguments.node

    last = call(node, "ledger", ledger_index="validated")["ledger_index"]
    transactions, entries = {}, {}
    for ledger in range(2, int(last) + 1):
        as_json = call(node, "ledger", ledger_index=ledger, transactions=True, expand=True, binary=False)
        as_json = as_json["ledger"].get("transactions", [])
        if not as_json:
            continue
        as_bytes = call(node, "ledger", ledger_index=ledger, transactions=True, expand=True, binary=True)
        as_bytes = {item["hash"]: item for item in as_bytes["ledger"]["transactions"]}
        for item in as_json:
            tx, meta, hash_ = item["tx_json"], item["meta"], item["hash"]
            if meta["TransactionResult"] != "tesSUCCESS":
                continue
            type_ = tx["TransactionType"]
            # The one with the most members says the most about a reader.
            size = len(json.dumps(tx))
            if type_ in TRANSACTIONS and size > transactions.get(type_, (0,))[0]:
                transactions[type_] = (size, ledger, hash_, tx, meta, as_bytes[hash_])
            for affected in meta["AffectedNodes"]:
                (change, fields), = affected.items()
                kind = fields["LedgerEntryType"]
                if change != "DeletedNode" and kind in ENTRIES and kind not in entries:
                    if found := entry(node, kind, ledger, fields["LedgerIndex"]):
                        entries[kind] = found
    if found := entry(node, "LedgerHashes", int(last), LEDGER_HASHES):
        entries["LedgerHashes"] = found

    missing = [t for t in TRANSACTIONS if t not in transactions] + [e for e in ENTRIES if e not in entries]
    lines = []
    for type_ in sorted(transactions):
        _, ledger, hash_, tx, meta, blobs = transactions[type_]
        lines.append(line("tx", type_, ledger, hash_, blobs["tx_blob"], tx))
        lines.append(line("meta", type_, ledger, hash_, blobs["meta_blob"], meta))
    lines += [entries[type_] for type_ in sorted(entries)]
    text = ",\n".join(json.dumps(item, separators=(",", ":"), ensure_ascii=False) for item in lines)
    arguments.output.write_text(f"[\n{text}\n]\n", encoding="utf-8", newline="\n")
    print(f"{len(lines)} vectors; not found: {', '.join(missing) or 'none'}")
    return 1 if missing else 0


if __name__ == "__main__":
    sys.exit(main())
