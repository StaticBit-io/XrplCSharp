#!/usr/bin/env python3
"""Checks the packages of a release, packed into one directory, against what they must hold.

Usage: check-packages.py <directory>

Also the order of packages.txt: every own dependency of a .nuspec stands earlier and is waited for.
And the engine files of Xrpl.Engine.Shared.props, which Xrpl and Xahau both compile: once one of
them differs from the last release tag, neither package may keep a version that nuget.org has.
This needs git with the release tags, and nuget.org.

For each package: exactly the dependencies listed here, per target group, at the versions its
project names (own packages: their PackageVersion); the README, the licence, and the assembly
with its XML documentation per target. Xahau.xml holds no member of Xrpl.*: those are the types of
the engine, internal in Xahau, and Xahau.csproj takes them out. A dependency that appears or disappears has to be changed
here by hand, on purpose: Xrpl and Xahau must never come to reference each other.
"""
import json
import pathlib
import subprocess
import sys
import time
import urllib.error
import urllib.request
import xml.etree.ElementTree as ET
import zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent

MODERN = ["net10.0", "net11.0"]

# id: (targets, dependencies of every target)
EXPECTED = {
    "Xrpl.AddressCodec": (["netstandard2.0"], ["Chaos.NaCl.Standard", "Microsoft.CSharp"]),
    "Xrpl.BinaryCodec": (["netstandard2.0"],
                         ["Xrpl.AddressCodec", "System.Text.Json", "Chaos.NaCl.Standard", "Microsoft.CSharp"]),
    "Xrpl.Keypairs": (["netstandard2.1"],
                      ["Xrpl.AddressCodec", "Chaos.NaCl.Standard", "NBitcoin.Secp256k1", "Microsoft.CSharp"]),
    "Xrpl.Core": (MODERN, ["Xrpl.Keypairs", "NBitcoin"]),
    "Xahau": (MODERN, ["Xrpl.BinaryCodec", "Xrpl.Core"]),
    "Xrpl": (MODERN, ["Xrpl.BinaryCodec", "Xrpl.Keypairs", "Xrpl.Core", "NBitcoin", "Chaos.NaCl.Standard"]),
    "Xrpl.X402": (MODERN, ["Xrpl"]),
    "Xrpl.X402.AspNetCore": (MODERN, ["Xrpl.X402", "Xrpl"]),
}

GROUP_NAMES = {"netstandard2.0": ".NETStandard2.0", "netstandard2.1": ".NETStandard2.1"}


def normalize(version):
    """The form NuGet writes: a fourth component of zero is dropped."""
    parts = version.split(".")
    if len(parts) == 4 and parts[3] == "0":
        parts.pop()
    return ".".join(parts)


def projects():
    """id: (project, ids its push waits for), in the order of the push."""
    result = {}
    for line in (ROOT / ".ci-config" / "packages.txt").read_text(encoding="utf-8").splitlines():
        if line.strip() and not line.startswith("#"):
            package, project, *waits = line.split()
            result[package] = (ET.parse(ROOT / project).getroot(), waits)
    return result


# The packages that compile the shared engine files.
ENGINE_PACKAGES = ["Xrpl", "Xahau"]

SHARED_LIST = "Xrpl.Engine.Shared.props"


def git(*arguments):
    return subprocess.run(["git", "-C", str(ROOT), *arguments], check=True, capture_output=True,
                          encoding="utf-8").stdout


def shared_files(props):
    """The paths of SharedEngineFile, from the root of the repository."""
    prefix = "$(MSBuildThisFileDirectory)"
    return {item.get("Include").removeprefix(prefix) for item in ET.fromstring(props).iter("SharedEngineFile")}


def is_published(package, version):
    """An answer other than "these versions" or "no such package" stops the run."""
    url = f"https://api.nuget.org/v3-flatcontainer/{package.lower()}/index.json"
    for attempt in range(4):
        try:
            with urllib.request.urlopen(url, timeout=30) as response:
                return version.lower() in json.load(response)["versions"]
        except urllib.error.HTTPError as error:
            if error.code == 404:
                return False
            if error.code < 500 or attempt == 3:
                raise
        except urllib.error.URLError:
            if attempt == 3:
                raise
        time.sleep(5)


def check_shared_engine(own):
    """A shared file changes both packages, so neither may keep a published version after it."""
    published = [p for p in ENGINE_PACKAGES if is_published(p, own[p])]
    if not published:
        print("shared engine: not compared, versions not published")
        return []
    tags = git("tag", "-l", "v*", "--sort=-v:refname").split()
    if not tags:
        return ["no release tag in this checkout: the shared engine files cannot be compared with the last release"]
    tag = tags[0]

    now = shared_files((ROOT / SHARED_LIST).read_text(encoding="utf-8-sig"))
    if not now:
        return [f"{SHARED_LIST} lists no SharedEngineFile"]
    # A release from before the list has none to compare.
    then = now
    if git("ls-tree", "--name-only", tag, "--", SHARED_LIST).strip():
        then = shared_files(git("show", f"{tag}:{SHARED_LIST}"))
    changed = set(git("diff", "--name-only", "--no-renames", tag, "--", *sorted(now | then)).split())
    # A file that enters or leaves the list changes what Xahau holds, even if its text does not.
    changed |= now ^ then
    print(f"shared engine: compared {len(now | then)} files with {tag}, {len(changed)} differ")
    if not changed:
        return []
    return [f"{package} {own[package]} is on nuget.org, but {len(changed)} shared engine files differ from {tag}, "
            f"e.g. {min(changed)}: raise its PackageVersion" for package in published]


def main(directory):
    errors = []
    listed = projects()
    order = list(listed)
    all_projects = {package: project for package, (project, _) in listed.items()}
    if set(all_projects) != set(EXPECTED):
        errors.append(f"packages.txt and check-packages.py differ: {sorted(set(all_projects) ^ set(EXPECTED))}")
    own = {package: normalize(p.findtext(".//PackageVersion")) for package, p in all_projects.items()}
    errors += check_shared_engine(own)

    expected_files = {f"{package}.{version}.nupkg" for package, version in own.items()}
    found_files = {path.name for path in pathlib.Path(directory).glob("*.nupkg")}
    if expected_files != found_files:
        errors.append(f"packed files differ: missing {sorted(expected_files - found_files)}, "
                      f"unexpected {sorted(found_files - expected_files)}")

    for package, (targets, dependencies) in EXPECTED.items():
        path = pathlib.Path(directory) / f"{package}.{own.get(package)}.nupkg"
        if not path.is_file():
            continue
        referenced = {r.get("Include"): r.get("Version")
                      for r in all_projects[package].iter("PackageReference")}
        wanted = {d: own[d] if d in own else referenced.get(d) for d in dependencies}
        wanted_groups = {GROUP_NAMES.get(t, t): wanted for t in targets}

        with zipfile.ZipFile(path) as archive:
            names = set(archive.namelist())
            nuspec = ET.fromstring(archive.read(f"{package}.nuspec"))
            if package == "Xahau":
                for entry in sorted(n for n in names if n.endswith(f"/{package}.xml")):
                    # A member name is its kind, a colon and the full name.
                    left = [m.get("name") for m in ET.fromstring(archive.read(entry)).iter("member")
                            if m.get("name")[2:].startswith("Xrpl.")]
                    if left:
                        errors.append(f"{package}: {entry} documents {len(left)} members of Xrpl.*, e.g. {left[0]}")
        for element in nuspec.iter():
            element.tag = element.tag.rsplit("}", 1)[-1]
        metadata = nuspec.find("metadata")

        groups = {g.get("targetFramework"): {d.get("id"): d.get("version") for d in g.findall("dependency")}
                  for g in metadata.findall("dependencies/group")}
        print(f"{package} {metadata.findtext('version')}")
        for name, group in sorted(groups.items()):
            print(f"  {name}: " + ", ".join(f"{i} {v}" for i, v in sorted(group.items())))

        if metadata.findtext("id") != package or metadata.findtext("version") != own[package]:
            errors.append(f"{package}: nuspec names {metadata.findtext('id')} {metadata.findtext('version')}")
        # A dependency pushed later, or not waited for, would be public before it restores.
        waits = listed[package][1]
        for dependency in sorted({d for group in groups.values() for d in group if d in own}):
            if dependency not in waits or order.index(dependency) >= order.index(package):
                errors.append(f"packages.txt: {package} depends on {dependency}, which has to stand "
                              f"before it and in its wait list")
        if groups != wanted_groups:
            errors.append(f"{package}: dependencies are {groups}, expected {wanted_groups}")
        license_element = metadata.find("license")
        if license_element is None or license_element.text != "Apache-2.0":
            errors.append(f"{package}: no Apache-2.0 licence expression")
        if metadata.findtext("readme") != "README.md" or "README.md" not in names:
            errors.append(f"{package}: no README.md")
        for target in targets:
            for extension in ("dll", "xml"):
                entry = f"lib/{target}/{package}.{extension}"
                if entry not in names:
                    errors.append(f"{package}: {entry} is missing")

    for error in errors:
        print(f"::error::{error}")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
