import json, sys, collections
work = sys.argv[1]
names = ["published", "0ba69cc1", "e1278720", "33a2999c", "8841cab2", "484a2a2c", "7d5e9131", "3b5426e6"]
files = [open(f"{work}/{i}.tsv", encoding="utf-8") for i in range(len(names))]
SEP = "\x1f"

def fields(text):
    return dict(f.split("=", 1) for f in text.split(SEP) if f)

def is_flag(path):
    return path.endswith(".NeedsDeeperBooks") or ".PartialBooks" in path

steps = collections.Counter()
with open(f"{work}/attribution.tsv", "w", encoding="utf-8") as out:
    for lines in zip(*files):
        parts = [l.rstrip("\n").split("\t") for l in lines]
        case, tags = parts[0][0], parts[0][3]
        assert all(p[0] == case and p[1] == parts[0][1] for p in parts), case
        changed = []
        for i in range(1, len(names)):
            if parts[i][2] == parts[i - 1][2]:
                continue
            old, new = fields(parts[i - 1][2]), fields(parts[i][2])
            paths = [k for k in set(old) | set(new) if old.get(k) != new.get(k)]
            kinds = []
            if any(not is_flag(k) for k in paths):
                kinds.append("happens")
            if any(is_flag(k) for k in paths):
                kinds.append("flag")
            for kind in kinds:
                steps[(names[i], kind)] += 1
            changed.append(names[i] + ":" + "+".join(kinds))
        if changed:
            total = "differs" if parts[-1][2] != parts[0][2] else "same-as-published"
            out.write(f"{case}\t{tags}\t{' '.join(changed)}\t{total}\n")
print("Cases changed by each step")
for name in names[1:]:
    for kind in ("happens", "flag"):
        print(f"  {name} {kind} {steps[(name, kind)]}")
