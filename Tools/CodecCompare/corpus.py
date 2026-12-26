"""Inputs for CodecCompare and the comparison of its results.

    corpus.py fetch <network.jsonl>                      reads real data of the XRP Ledger main network from a public server
    corpus.py build <repository> <network.jsonl> <dir>   writes corpus.jsonl and bench.jsonl, the same for every run
    corpus.py compare <corpus.jsonl> <old.tsv> <new.tsv> [<differences.tsv>]
    corpus.py messages <old-messages.tsv> <new-messages.tsv>
    corpus.py times <label>=<times.tsv> ...
"""
import collections
import copy
import hashlib
import json
import pathlib
import random
import re
import sys
import time
import urllib.request

SERVER = "https://s2.ripple.com:51234/"
# A rippled node: it takes any key as a marker of ledger_data, which the server above does not.
OBJECT_SERVER = "https://xrplcluster.com/"
SEED = 20261225
# Thirty validated ledgers of the main network, about eight hours apart.
LEDGERS = [109230000 - i * 7919 for i in range(30)]


def call(method, params, server=SERVER):
    body = json.dumps({"method": method, "params": [params]}).encode()
    for attempt in range(6):
        time.sleep(0.6)
        try:
            request = urllib.request.Request(server, body, {"Content-Type": "application/json", "User-Agent": "codec-compare"})
            with urllib.request.urlopen(request, timeout=90) as response:
                return json.load(response)["result"]
        except Exception as error:  # a public server refuses now and then
            print(method, "failed:", error, file=sys.stderr)
            time.sleep(5 * (attempt + 1))
    raise SystemExit("the server does not answer")


def fetch(target):
    rows = []
    # Objects of every type that a transaction of these ledgers has touched, up to a dozen of each.
    touched = collections.defaultdict(dict)
    for index in LEDGERS:
        for binary in (False, True):
            result = call("ledger", {"ledger_index": index, "transactions": True, "expand": True, "binary": binary})
            for number, tx in enumerate(result["ledger"]["transactions"]):
                rows.append({"source": "tx", "binary": binary, "id": f"{index}/{number}", "v": tx})
                for node in ((tx.get("metaData") or {}).get("AffectedNodes", []) if not binary else []):
                    for change, content in node.items():
                        found = touched[content["LedgerEntryType"]]
                        if change != "DeletedNode" and len(found) < 12:
                            found[content["LedgerIndex"]] = index
    for found in touched.values():
        for key, index in found.items():
            for binary in (False, True):
                result = call("ledger_entry", {"index": key, "ledger_index": index, "binary": binary}, OBJECT_SERVER)
                value = result if binary else result.get("node")
                if value and "error" not in result:
                    rows.append({"source": "object", "binary": binary, "id": key, "v": dict(value, data=value["node_binary"]) if binary else value})
    chooser = random.Random(SEED)
    for _ in range(10):
        marker = "%064X" % chooser.getrandbits(256)
        for binary in (False, True):
            result = call("ledger_data", {"ledger_index": LEDGERS[0], "limit": 256, "marker": marker, "binary": binary}, OBJECT_SERVER)
            if "error" in result:
                raise SystemExit(result["error"])
            for entry in result["state"]:
                rows.append({"source": "object", "binary": binary, "id": entry["index"], "v": entry})
    with open(target, "w", encoding="utf-8") as output:
        for row in rows:
            output.write(json.dumps(row) + "\n")
    print(len(rows), "rows")


ALPHABET = "rpshnaf39wBUDNEGHJKLM4PQRST7VWXYZ2bcdeCg65jkm8oFqi1tuvAxyz"


def base58(payload):
    data = payload + hashlib.sha256(hashlib.sha256(payload).digest()).digest()[:4]
    number, text = int.from_bytes(data, "big"), ""
    while number:
        number, rest = divmod(number, 58)
        text = ALPHABET[rest] + text
    return ALPHABET[0] * (len(data) - len(data.lstrip(b"\0"))) + text


def classic(account):
    return base58(b"\0" + account)


def x_address(account, tag, test=False):
    prefix = b"\x04\x93" if test else b"\x05\x44"
    return base58(prefix + account + bytes([0 if tag is None else 1]) + (tag or 0).to_bytes(8, "little"))


ACCOUNT_BYTES = bytes(range(1, 21))
ACCOUNT = classic(ACCOUNT_BYTES)
OTHER = "rG1QQv2nh2gr7RCZ1P8YYcBUKCCN633jCn"
ZERO_ACCOUNT = "rrrrrrrrrrrrrrrrrrrrrhoLvTp"
ONE_ACCOUNT = "rrrrrrrrrrrrrrrrrrrrBZbvji"
X_ADDRESSES = [x_address(ACCOUNT_BYTES, tag, test) for tag in (None, 0, 1, 4294967295, 4294967296) for test in (False, True)]
HASH = "4482DEE5362332F54A4036ED57EE1767C9F33CF7CE5A6670355C16CECE381D46"
MPT = "000004C463C52827307480341125DA0577DEFC38405B0E3E"
XRP_ISO = "0000000000000000000000005852500000000000"
CURRENCIES = [
    "XRP", "xrp", "Xrp", "USD", "usd", "BTC", "ABC", "A1$", "???", "a b", "", " ", "US", "USDT", "\u20acUR", "0" * 40, XRP_ISO,
    "0000000000000000000000005553440000000000", "015841551A748AD2C1F76FF6ECB0CCCD00000000", "FF" * 20, "01" + "00" * 19,
    "0000000000000000000000000000000000000001", "0000000000000000000000007852700000000000", "a" * 40, "Z" * 40, "0" * 39, "0" * 41,
]
NUMBERS = [
    "0", "-0", "1", "-1", "0.1", "-0.1", "1.0", "1e0", "1E2", "15e-1", "1e-81", "1e-96", "9999999999999999e80", "1e96", "1e-100", "1e100",
    "9999999999999999", "10000000000000000", "99999999999999999", "1234567890.1234567890", "100000000000000000", "100000000000000001",
    "9223372036854775807", "9223372036854775808", "-9223372036854775808", "18446744073709551615", "18446744073709551616",
    "4294967295", "4294967296", "2147483647", "2147483648", "-2147483648", "-2147483649", "255", "256", "65535", "65536",
    "1,5", "+1", " 1", "1 ", ".5", "5.", "0x10", "NaN", "Infinity", "", "abc", "1e", "--1", "00", "01", "1_000", "\u0661",
]


def amounts():
    for value in NUMBERS[:36]:
        yield value
        yield {"value": value, "currency": "USD", "issuer": ACCOUNT}
        yield {"value": value, "mpt_issuance_id": MPT}
    for currency in CURRENCIES:
        yield {"value": "1", "currency": currency, "issuer": ACCOUNT}
        yield {"currency": currency, "issuer": ACCOUNT}
        yield {"currency": currency}
        yield {"value": "1", "currency": currency}
    for issuer in [ZERO_ACCOUNT, ONE_ACCOUNT, "", "r", OTHER + "x", None, 5] + X_ADDRESSES:
        yield {"value": "1", "currency": "USD", "issuer": issuer}
        yield {"currency": "USD", "issuer": issuer}
        yield {"value": "1", "currency": "XRP", "issuer": issuer}
    for extra in ("", "00", MPT[:-2], MPT + "00", "zz" * 24, None, 7):
        yield {"value": "1", "mpt_issuance_id": extra}
        yield {"mpt_issuance_id": extra}
    yield {"value": "1", "mpt_issuance_id": MPT, "currency": "USD"}
    yield {"value": "1", "mpt_issuance_id": MPT, "issuer": ACCOUNT}
    yield {"value": "1", "currency": "USD", "issuer": ACCOUNT, "extra": 1}


def fields(repository):
    result = []
    for path in sorted((repository / "Base/Xrpl.BinaryCodec/Enums").glob("Field*.cs")):
        for kind, name in re.findall(r"static readonly (\w+?)Field (\w+) =", path.read_text(encoding="utf-8-sig")):
            result.append((kind, name))
    return result


def values_for(kind):
    wrong = [None, True, False, 0, 1, -1, 1.5, "", "x", [], {}, [1], {"a": 1}]
    specific = {
        "Uint8": [0, 1, 255, 256, "1", "tesSUCCESS", "tecNO_DST", "temBAD_FEE", "nothing"],
        "Uint16": [0, 1, 65535, 65536, "1", "Payment", "payment", "AccountRoot", "Batch", "Nothing", "Invalid", -2, 40000],
        "Uint32": [0, 1, 21337, 21338, 2147483648, 4294967295, 4294967296, "1", "4294967295", "Payment", "AccountDomainSet", "TrustlineAuthorize", "Nothing", 1e3],
        "Uint64": ["0", "1", "FFFFFFFFFFFFFFFF", "10000000000000000", "ff", "0x1", "-1", 4294967296, 9223372036854775807, 18446744073709551615, 18446744073709551616],
        "Int32": [0, -1, 2147483647, -2147483648, 2147483648, "-5", "5"],
        "Int64": ["0", "-1", "9223372036854775807", "-9223372036854775808", "9223372036854775808", -5],
        "Hash128": ["0" * 32, "AB" * 16, "ab" * 16, "AB" * 15, "AB" * 17, "ZZ" * 16],
        "Hash160": ["0" * 40, "AB" * 20, "AB" * 19, "USD", XRP_ISO, ACCOUNT],
        "Hash192": [MPT, "0" * 48, "AB" * 23, "AB" * 25],
        "Hash256": [HASH, HASH.lower(), "0" * 64, "AB" * 31, "AB" * 33, "G" * 64],
        "AccountId": [ACCOUNT, OTHER, ZERO_ACCOUNT, ONE_ACCOUNT, "AB" * 20, "r", OTHER[:-1] + "x"] + X_ADDRESSES,
        "Blob": ["", "00", "ABCD", "abcd", "A", "XY", "AB" * 192, "AB" * 193, "AB" * 12480, "AB" * 12481],
        "Amount": list(amounts()),
        "Currency": CURRENCIES,
        "Issue": [{"currency": c} for c in CURRENCIES] + [{"currency": c, "issuer": i} for c in CURRENCIES for i in (ACCOUNT, ZERO_ACCOUNT, "", X_ADDRESSES[0])]
        + [{"mpt_issuance_id": MPT}, {"mpt_issuance_id": MPT, "currency": "USD"}, {"issuer": ACCOUNT}],
        "Number": NUMBERS + [5, -5, 1.25, 1e300],
        "Vector256": [[HASH], [HASH, "0" * 64], ["AB"], [""], [None], [5], HASH],
        "PathSet": [
            [[{"account": ACCOUNT}]], [[{"currency": "USD", "issuer": ACCOUNT}]], [[{"currency": "XRP"}]], [[{"issuer": ACCOUNT}]],
            [[{"mpt_issuance_id": MPT}]], [[{"mpt_issuance_id": MPT, "issuer": ACCOUNT}]], [[{"mpt_issuance_id": MPT, "currency": "USD"}]],
            [[{"account": ACCOUNT}], [{"account": OTHER}, {"currency": XRP_ISO}]], [[{"account": ""}]], [[{"issuer": ""}]],
            [[{"account": X_ADDRESSES[2]}]], [[{}]], [[]], [[{"account": ACCOUNT, "currency": "USD", "issuer": OTHER, "type": 49, "type_hex": "31"}]],
            [[{"account": 5}]], [{"account": ACCOUNT}],
        ],
        "XChainBridge": [
            {"LockingChainDoor": a, "IssuingChainDoor": b, "LockingChainIssue": {"currency": "XRP"}, "IssuingChainIssue": i}
            for a in (ACCOUNT, "", X_ADDRESSES[2]) for b in (OTHER, ZERO_ACCOUNT)
            for i in ({"currency": "XRP"}, {"currency": "USD", "issuer": ACCOUNT}, {"currency": "XRP", "issuer": ACCOUNT})
        ] + [{}, {"LockingChainDoor": ACCOUNT}],
        "StObject": [{"MemoData": "AB"}, {"Account": ACCOUNT, "Flags": 0}, {"Memo": {"MemoData": "AB"}}, {"Nothing": 1}],
        "StArray": [
            [{"Memo": {"MemoData": "AB"}}], [{"Memo": {}}], [{}], [{"Memo": {"MemoData": "AB"}, "Signer": {}}], [{"MemoData": "AB"}],
            [{"Nothing": {}}], [None], [5], [{"Memo": None}], [{"SignerEntry": {"Account": ACCOUNT, "SignerWeight": 1}}],
        ],
    }
    return specific.get(kind, []) + wrong


def payment(**more):
    tx = {"TransactionType": "Payment", "Account": ACCOUNT, "Destination": OTHER, "Amount": "1000000", "Fee": "12", "Sequence": 5}
    tx.update(more)
    return tx


def handmade(repository):
    for kind, name in fields(repository):
        for number, value in enumerate(values_for(kind)):
            yield f"field/{name}/{number}", payment(**{name: value})
    for number, name in enumerate(["Nothing", "nothing", "hash", "date", "Hash", "taker_gets_funded", "index", "account", "ACCOUNT"]):
        yield f"unknown/{number}", payment(**{name: "1"})
        yield f"unknownObject/{number}", payment(Memos=[{"Memo": {name: "AB"}}])
    for number, value in enumerate(X_ADDRESSES):
        for tag in (None, 0, 1, 7):
            for field, tagged in (("Account", "SourceTag"), ("Destination", "DestinationTag")):
                tx = payment(**{field: value})
                if tag is not None:
                    tx[tagged] = tag
                yield f"xaddress/{number}/{field}/{tag}", tx
    deep = {"MemoData": "AB"}
    for depth in range(1, 16):
        deep = {"Memo": deep}
        yield f"deep/{depth}", payment(Memos=[deep])
        yield f"deepArray/{depth}", payment(Signers=[deep])
    for network in (None, 0, 1, 1024, 1025, 21336, 21337, 21338, 21339, 4294967295):
        inners = [{"RawTransaction": payment(Flags=0x40000000, Fee="0", SigningPubKey="", Sequence=6 + i)} for i in range(2)]
        batch = {"TransactionType": "Batch", "Account": ACCOUNT, "Flags": 0x00010000, "Fee": "100", "Sequence": 5, "RawTransactions": inners}
        if network is not None:
            batch["NetworkID"] = network
            yield f"network/{network}", payment(NetworkID=network)
            inner = copy.deepcopy(batch)
            del inner["NetworkID"]
            inner["RawTransactions"][1]["RawTransaction"]["NetworkID"] = network
            yield f"batch/inner/{network}", inner
        yield f"batch/{network}", batch
        yield f"batch/signers/{network}", dict(batch, BatchSigners=[{"BatchSigner": {"Account": OTHER, "SigningPubKey": "ED" + "AB" * 32, "TxnSignature": "AB"}}])
    for channel in (HASH, HASH.lower(), "AB", "", None, 5):
        for amount in ["1000000", "0", "-1", "100000000000000001", "1.5", 5, None, "", {"value": "1", "currency": "USD", "issuer": ACCOUNT},
                       {"value": "1", "currency": "XRP"}, {"value": "1", "mpt_issuance_id": MPT}]:
            yield f"claim/{channel}/{json.dumps(amount)}", {"channel": channel, "amount": amount}
    for account in (ACCOUNT, X_ADDRESSES[0], "", "x"):
        for flags in (0, 65536, 4294967295):
            for ids in ([], [HASH], [HASH, HASH], ["AB"], None):
                yield f"signingBatch/{account}/{flags}/{len(ids or [])}{ids is None}", {"account": account, "sequence": 3, "flags": flags, "txIDs": ids}


def paths(node, prefix=()):
    """Every member and element of a JSON value."""
    children = node.items() if isinstance(node, dict) else enumerate(node) if isinstance(node, list) else ()
    for key, child in children:
        yield prefix + (key,)
        yield from paths(child, prefix + (key,))


def mutate_json(chooser, value):
    value = copy.deepcopy(value)
    for _ in range(chooser.choice((1, 1, 1, 2, 3))):
        every = list(paths(value))
        if not every:
            break
        path = chooser.choice(every)
        parent = value
        for key in path[:-1]:
            parent = parent[key]
        key, old = path[-1], parent[path[-1]]
        action = chooser.randrange(8)
        if action == 0:
            del parent[key]
        elif action == 1 and isinstance(parent, dict):
            parent[chooser.choice(["Nothing", "SourceTag", "Flags", "Amount", "Account", "Memos", "NetworkID", "TxnSignature", "Paths"])] = copy.deepcopy(old)
        elif action == 2:
            parent[key] = chooser.choice([None, True, 0, -1, 1.5, "", "x", [], {}, [old], {"a": old}, str(old), old if not isinstance(old, str) else len(old)])
        elif action == 3:
            parent[key] = chooser.choice(NUMBERS)
        elif action == 4:
            parent[key] = chooser.choice(CURRENCIES + X_ADDRESSES + [ZERO_ACCOUNT, ""])
        elif action == 5 and isinstance(old, str) and old:
            at = chooser.randrange(len(old))
            parent[key] = chooser.choice([old[:at], old + old[at], old[:at] + chooser.choice("0F9g r") + old[at + 1:], old.lower(), old.upper()])
        elif action == 6:
            parent[key] = chooser.choice(list(amounts()))
        else:
            parent[key] = chooser.choice([0, 1, 255, 256, 65536, 4294967295, 4294967296, -2147483649, 9223372036854775807, 18446744073709551616])
    return value


def mutate_hex(chooser, text):
    data = bytearray.fromhex(text)
    for _ in range(chooser.choice((1, 1, 1, 2, 4))):
        if not data:
            break
        at = chooser.randrange(len(data))
        action = chooser.randrange(7)
        if action == 0:
            data[at] ^= 1 << chooser.randrange(8)
        elif action == 1:
            data[at] = chooser.choice((0, 0x7F, 0x80, 0xC0, 0xE0, 0xE1, 0xF0, 0xF1, 0xFE, 0xFF))
        elif action == 2:
            del data[at:]
        elif action == 3:
            data += bytes(chooser.getrandbits(8) for _ in range(chooser.choice((1, 2, 20, 33))))
        elif action == 4:
            del data[at:at + chooser.choice((1, 2, 20))]
        elif action == 5:
            data[at:at] = bytes(chooser.getrandbits(8) for _ in range(chooser.choice((1, 2, 20))))
        else:
            data += data[at:at + chooser.randrange(1, 40)]
    return data.hex().upper()


def fixtures(repository):
    """Every transaction, object, metadata and blob that the JSON fixtures of the tests hold."""
    seen = set()

    def walk(node):
        if isinstance(node, dict):
            if {"TransactionType", "LedgerEntryType", "AffectedNodes", "txIDs", "channel"} & node.keys():
                yield "json", node
            for child in node.values():
                yield from walk(child)
        elif isinstance(node, list):
            for child in node:
                yield from walk(child)
        elif isinstance(node, str) and len(node) >= 40 and len(node) % 2 == 0 and re.fullmatch("[0-9A-Fa-f]+", node):
            yield "hex", node

    for path in sorted((repository / "Tests").rglob("*.json")):
        if {"bin", "obj", "node_modules"} & set(path.parts) or path.name == "RecordedBytes.json":
            continue
        try:
            document = json.loads(path.read_text(encoding="utf-8-sig"))
        except ValueError:
            continue
        found = list(walk(document))
        if path.name == "RecordedInputs.json":
            found += [("json", item["json"]) for item in document["inputs"]]
        for number, (kind, value) in enumerate(found):
            key = json.dumps(value, sort_keys=True)
            if key not in seen:
                seen.add(key)
                yield kind, f"fixture/{path.name}/{number}", value
    # The recorded bytes of task 0.3 are inputs of decoding.
    recorded = repository / "Tests/Xrpl.BinaryCodec.Test/Fixtures/RecordedBytes.json"
    for number, value in enumerate(json.loads(recorded.read_text(encoding="utf-8-sig")).values()):
        if re.fullmatch("(?:[0-9A-F]{2})+", value):
            yield "hex", f"recorded/{number}", value


def network(path):
    for line in open(path, encoding="utf-8"):
        row = json.loads(line)
        value, name = row["v"], f"net/{row['source']}/{row['id']}"
        if row["binary"]:
            for part in ("tx_blob", "meta", "data", "meta_blob"):
                if isinstance(value.get(part), str):
                    yield "hex", f"{name}/{part}", value[part]
            continue
        # As the server sends it, members a transaction does not have included, and without them.
        yield "raw", name + "/raw", value
        # DeliverMax is what the API calls the Amount of a Payment; no field of the protocol has this name.
        body = {k: v for k, v in value.items() if k[:1].isupper() and k not in ("DeliveredAmount", "DeliverMax")}
        yield "json", name, body
        meta = value.get("metaData") or value.get("meta")
        if isinstance(meta, dict):
            yield "json", name + "/meta", {k: v for k, v in meta.items() if k[:1].isupper()}


def build(repository, network_file, target):
    repository, target = pathlib.Path(repository), pathlib.Path(target)
    target.mkdir(parents=True, exist_ok=True)
    chooser = random.Random(SEED)
    rows = list(fixtures(repository))
    real = list(network(network_file))
    bench = [(kind, name, value) for kind, name, value in real if kind != "raw"]
    rows += [("json" if kind == "raw" else kind, name, value) for kind, name, value in real]
    rows += [("json", name, value) for name, value in handmade(repository)]

    json_bases = [(name, value) for kind, name, value in rows if kind == "json" and not name.startswith("field/")]
    transactions = [(name, value) for name, value in json_bases if "TransactionType" in value]
    others = [(name, value) for name, value in json_bases if "TransactionType" not in value]
    hex_bases = [(name, value) for kind, name, value in rows if kind == "hex"]
    for group, count in ((transactions, 9000), (others, 3000)):
        for number in range(count):
            name, value = chooser.choice(group)
            rows.append(("json", f"mutated/{number}/{name}", mutate_json(chooser, value)))
    for number in range(20000):
        name, value = chooser.choice(hex_bases)
        rows.append(("hex", f"mutatedHex/{number}/{name}", mutate_hex(chooser, value)))
    for number in range(3000):
        junk = bytes(chooser.getrandbits(8) for _ in range(chooser.choice((1, 2, 3, 5, 9, 17, 33, 70))))
        rows.append(("hex", f"junk/{number}", junk.hex().upper()))

    words = "abandon ability able about above absent absorb abstract absurd abuse access accident".split()
    texts = CURRENCIES + NUMBERS[:10]
    texts += ["sEdVJXQmtqNy1pp8uMqsqgxMGL9QdzP", "snoPBrXtMeMyMHUVTgbuqAfg1SUTb", "sEdTTqBarUA64vciRMqd1KwpBguQuXJ", "snoPBrXtMeMyMHUVTgbuqAfg1SUTc"]
    texts += [" ".join(["abandon"] * 11 + ["about"]), " ".join(words), "554872 394230 209376 323698 140250 387423 652803 258676"]
    for number in range(200):
        length = chooser.choice((16, 16, 16, 15, 17, 32))
        texts.append(bytes(chooser.getrandbits(8) for _ in range(length)).hex())
    for number in range(100):
        entropy = bytes(chooser.getrandbits(8) for _ in range(16))
        texts.append(base58(b"\x21" + entropy))
        texts.append(base58(b"\x01\xe1\x4b" + entropy))
    rows += [("text", f"text/{number}", value) for number, value in enumerate(texts)]

    for file, content in (("corpus.jsonl", rows), ("bench.jsonl", bench)):
        with open(target / file, "w", encoding="utf-8") as output:
            for kind, name, value in content:
                output.write(json.dumps({"id": name, "kind": kind, "v": value}) + "\n")
    counts = collections.Counter((name.split("/")[0], kind) for kind, name, _ in rows)
    for key, count in sorted(counts.items()):
        print(f"{key[0]:14} {key[1]:5} {count}")
    real_counts = collections.Counter(
        (value.get("TransactionType") or value.get("LedgerEntryType") or "metadata") for kind, _, value in bench if kind == "json")
    print("real by type:", dict(sorted(real_counts.items())))
    print("total", len(rows))


def results(path):
    table = {}
    for line in open(path, encoding="utf-8"):
        name, operation, result = line.rstrip("\n").split("\t", 2)
        table[(name, operation)] = result
    return table


def shape(result):
    # An operation is absent when the one it needs the result of has thrown.
    return result if result.startswith("throws ") or result == "<absent>" else "value"


def compare(corpus, old_path, new_path, report=None):
    inputs = {}
    for line in open(corpus, encoding="utf-8"):
        row = json.loads(line)
        inputs[row["id"]] = row["v"]
    old, new = results(old_path), results(new_path)
    per_operation = collections.Counter(operation for _, operation in old.keys() | new.keys())
    groups = collections.defaultdict(list)
    for key in sorted(old.keys() | new.keys()):
        a, b = old.get(key, "<absent>"), new.get(key, "<absent>")
        if a != b:
            groups[(key[1], shape(a), shape(b), key[0].split("/")[0])].append((key[0], a, b))
    print(f"results: {len(old)} old, {len(new)} new; thrown in old: {sum(v.startswith('throws ') for v in old.values())}")
    print("compared by operation:", dict(sorted(per_operation.items())))
    print("differences:", sum(len(v) for v in groups.values()))
    for key, found in sorted(groups.items()):
        print(f"\n## {key}: {len(found)}")
        for name, a, b in sorted(found, key=lambda x: len(json.dumps(inputs[x[0]])))[:4]:
            print(f"  {name}\n    in : {json.dumps(inputs[name])[:600]}\n    old: {a[:300]}\n    new: {b[:300]}")
    if report:
        with open(report, "w", encoding="utf-8") as output:
            for key, found in sorted(groups.items()):
                for name, a, b in found:
                    output.write("\t".join((key[0], name, a, b)) + "\n")


def messages(old_path, new_path):
    """Texts of exceptions, only as a list of the differing pairs."""
    old, new = results(old_path), results(new_path)
    pairs = collections.Counter((old[k], new[k]) for k in old.keys() & new.keys() if old[k] != new[k])
    print("differing texts:", sum(pairs.values()), "in", len(pairs), "pairs")
    for (a, b), count in pairs.most_common(60):
        print(f"  {count}x\n    old: {a[:300]}\n    new: {b[:300]}")


def times(*arguments):
    """times <label>=<times.tsv> ...: the median over the runs of one label."""
    runs = collections.defaultdict(list)
    for argument in arguments:
        label, path = argument.split("=", 1)
        for line in open(path, encoding="utf-8"):
            operation, count, milliseconds, allocated = line.split("\t")
            runs[(operation, label)].append((int(count), float(milliseconds), int(allocated)))
    labels = list(dict.fromkeys(argument.split("=", 1)[0] for argument in arguments))
    middle = lambda values: sorted(values)[len(values) // 2]
    print(f"{'operation':18} {'build':10} {'inputs':>7} {'ms/pass':>9} {'spread':>17} {'MB/pass':>9} {'time':>7} {'bytes':>7}")
    for operation in dict.fromkeys(key[0] for key in runs):
        base = None
        for label in labels:
            found = runs[(operation, label)]
            elapsed, allocated = middle([x[1] for x in found]), middle([x[2] for x in found])
            base = base or (elapsed, allocated)
            spread = f"{min(x[1] for x in found):.1f}-{max(x[1] for x in found):.1f}"
            print(f"{operation:18} {label:10} {found[0][0]:7} {elapsed:9.2f} {spread:>17} {allocated / 1e6:9.2f} "
                  f"{elapsed / base[0]:7.3f} {allocated / base[1]:7.3f}")


if __name__ == "__main__":
    {"fetch": fetch, "build": build, "compare": compare, "messages": messages, "times": times}[sys.argv[1]](*sys.argv[2:])
