#!/usr/bin/env python3
"""Temporary: runs the stand tests that coverage.json names for an amendment on a stand without it."""
import json, pathlib, subprocess, sys, xml.etree.ElementTree as ET

shard, shards = int(sys.argv[1]), int(sys.argv[2])
root = pathlib.Path(__file__).resolve().parent.parent
compose = ["docker", "compose", "-f", str(root / ".ci-config" / "docker-compose.xahau.yml")]
genesis = root / ".ci-config" / "xahau-genesis.json"
original = genesis.read_text(encoding="utf-8")
source = json.loads((root / "Xahau" / "Protocol" / "source.json").read_text(encoding="utf-8-sig"))
amendments = {a["name"]: a for a in source["amendments"]}
table = json.loads((root / "Tests" / "Xahau.Tests" / "coverage.json").read_text(encoding="utf-8-sig"))

rows = []
for entry in table:
    name = entry["amendment"]
    tests = sorted({o[c] for o in entry["operations"] for c in ("succeeds", "refused")
                    if ".Integration." in o[c] and "Testnet" not in o[c]})
    if tests and not amendments[name]["retired"]:
        rows.append((name, tests))

subprocess.run(compose + ["build"], check=True)
ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
for name, tests in rows[shard::shards]:
    data = json.loads(original)
    entry = next(e for e in data["ledger"]["accountState"] if e["LedgerEntryType"] == "Amendments")
    entry["Amendments"].remove(amendments[name]["id"])
    genesis.write_text(json.dumps(data), encoding="utf-8")
    subprocess.run(compose + ["up", "-d"], check=True)
    results = root / "TestResults" / name
    try:
        subprocess.run(["dotnet", "test", str(root / "Tests" / "Xahau.Tests" / "Xahau.Tests.csproj"), "--no-build",
                        "--settings", str(root / "test.runsettings"),
                        "--filter", "|".join(f"FullyQualifiedName={t}" for t in tests),
                        "--logger", "trx;LogFileName=r.trx", "--results-directory", str(results)],
                       timeout=900, stdout=subprocess.DEVNULL)
        tree = ET.parse(results / "r.trx").getroot()
        ids = {u.get("id"): u.find("t:TestMethod", ns).get("name")
               for u in tree.iterfind("t:TestDefinitions/t:UnitTest", ns)}
        for r in tree.iterfind("t:Results/t:UnitTestResult", ns):
            message = r.findtext(".//t:ErrorInfo/t:Message", "", ns)
            print(f"MUT|{name}|{ids[r.get('testId')]}|{r.get('outcome')}|{' '.join(message.split())[:260]}", flush=True)
    except Exception as error:
        print(f"MUT|{name}|-|NoResult|{error}"[:400], flush=True)
    subprocess.run(compose + ["down"], check=True)
