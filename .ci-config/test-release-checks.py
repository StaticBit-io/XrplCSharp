#!/usr/bin/env python3
"""Shows that the checks of the shared engine files in a release can fail.

Usage: test-release-checks.py

A release cannot show it: they act only once a version is published and a shared file has changed.
Here they run on a temporary repository with a release tag, with the answers of nuget.org
replaced. It covers check_shared_engine of check-packages.py, release-changed-sources.sh, which
release-dry-run.sh asks, and shared-engine-files.sh. Needs git and bash; takes a few seconds.
"""
import contextlib
import importlib.util
import io
import json
import pathlib
import shutil
import subprocess
import sys
import tempfile
import urllib.error

SCRIPTS = pathlib.Path(__file__).resolve().parent
BASH = shutil.which("bash")
LIST = "Xrpl.Engine.Shared.props"
VERSIONS = {"Xrpl": "1.0.0", "Xahau": "1.0.0"}

spec = importlib.util.spec_from_file_location("check_packages", SCRIPTS / "check-packages.py")
checks = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checks)

failures = []
count = 0


def expect(what, actual, expected):
    global count
    count += 1
    if actual != expected:
        failures.append(f"{what}: expected {expected!r}, got {actual!r}")


def nuget(published):
    """Stands for urlopen: the ids of published have the version, the others are unknown."""
    def urlopen(url, timeout):
        package = url.split("/")[-2]
        for name in published:
            if name.lower() == package:
                return io.BytesIO(json.dumps({"versions": [VERSIONS[name]]}).encode())
        raise urllib.error.HTTPError(url, 404, "not found", {}, None)
    return urlopen


def shared_check(published):
    """(ids that fail, what was printed)."""
    checks.urllib.request.urlopen = nuget(published)
    printed = io.StringIO()
    with contextlib.redirect_stdout(printed):
        errors = checks.check_shared_engine(VERSIONS)
    return [error.split()[0] for error in errors], printed.getvalue().strip()


def run(repository, *arguments):
    return subprocess.run(arguments, cwd=repository, capture_output=True, encoding="utf-8")


def git(repository, *arguments):
    result = run(repository, "git", "-c", "user.name=test", "-c", "user.email=test@localhost",
                 "-c", "commit.gpgsign=false", "-c", "tag.gpgsign=false", "-c", "core.autocrlf=false", *arguments)
    if result.returncode != 0:
        raise RuntimeError(f"git {' '.join(arguments)}: {result.stderr}")


def write(repository, path, text):
    file = repository / path
    file.parent.mkdir(parents=True, exist_ok=True)
    file.write_text(text, encoding="utf-8", newline="\n")


def list_of(*names):
    items = "".join(f'    <SharedEngineFile Include="$(MSBuildThisFileDirectory){n}" />\n' for n in names)
    return f"<Project>\n  <ItemGroup>\n{items}  </ItemGroup>\n</Project>\n"


def changed_sources(repository, project):
    script = (SCRIPTS / "release-changed-sources.sh").as_posix()
    return run(repository, BASH, script, "v1.0.0", project).returncode


def main():
    a, b = "Xrpl/Amounts/A.cs", "Xrpl/Amounts/B.cs"

    def change(repository):
        write(repository, a, "changed\n")

    def new(repository):
        write(repository, "Xrpl/Amounts/C.cs", "c\n")
        write(repository, LIST, list_of(a, b, "Xrpl/Amounts/C.cs"))

    def renamed(repository):
        git(repository, "mv", b, "Xrpl/Amounts/D.cs")
        write(repository, LIST, list_of(a, "Xrpl/Amounts/D.cs"))

    def deleted(repository):
        git(repository, "rm", "-q", b)
        write(repository, LIST, list_of(a))

    def enters_the_list(repository):
        write(repository, LIST, list_of(a, b, "Xrpl/Other.cs"))

    def other_file(repository):
        write(repository, "Xrpl/Other.cs", "changed\n")

    # (change since the tag, whether the shared files differ)
    cases = {"unchanged": (None, False), "changed file": (change, True), "new file": (new, True),
             "renamed file": (renamed, True), "deleted file": (deleted, True),
             "file that enters the list": (enters_the_list, True), "file not shared": (other_file, False)}

    with tempfile.TemporaryDirectory() as directory:
        for number, (name, (edit, differs)) in enumerate(cases.items()):
            repository = pathlib.Path(directory) / str(number)
            write(repository, a, "a\n")
            write(repository, b, "b\n")
            write(repository, "Xrpl/Other.cs", "other\n")
            write(repository, LIST, list_of(a, b))
            write(repository, "Xahau/Xahau.csproj", f'<Project><Import Project="..\\{LIST}" /></Project>\n')
            write(repository, "Plain/Plain.csproj", "<Project />\n")
            git(repository, "init", "-q")
            git(repository, "add", "-A")
            git(repository, "commit", "-qm", "release")
            git(repository, "tag", "v1.0.0")
            if edit:
                edit(repository)
                git(repository, "add", "-A")
                git(repository, "commit", "-qm", name)
            checks.ROOT = repository

            ids, printed = shared_check(["Xrpl", "Xahau"])
            expect(f"{name}, both published", ids, ["Xrpl", "Xahau"] if differs else [])
            expect(f"{name}, says what it compared", printed.startswith("shared engine: compared "), True)
            expect(f"{name}, only Xahau published", shared_check(["Xahau"])[0], ["Xahau"] if differs else [])
            expect(f"{name}, unpublished", shared_check([]),
                   ([], "shared engine: not compared, versions not published"))
            expect(f"{name}, sources of Xahau", changed_sources(repository, "Xahau/Xahau.csproj"), int(differs))
            expect(f"{name}, sources of a project without the list",
                   changed_sources(repository, "Plain/Plain.csproj"), 0)

        git(repository, "tag", "-d", "v1.0.0")
        expect("no tag, published", len(shared_check(["Xrpl"])[0]), 1)
        expect("no tag, unpublished", shared_check([])[0], [])

        item = '<SharedEngineFile Include="$(MSBuildThisFileDirectory)A.cs" />'
        lists = {"one item to a line": (item, 0), "two items on a line": (item + item, 2),
                 "an item over two lines": (item + "\n<SharedEngineFile\n Include=\"B.cs\" />", 2),
                 "no item": ("<Project />", 2)}
        script = (SCRIPTS / "shared-engine-files.sh").as_posix()
        for name, (text, code) in lists.items():
            write(repository, "list.props", text + "\n")
            expect(f"list with {name}", run(repository, BASH, script, "list.props").returncode, code)

    for failure in failures:
        print(f"::error::{failure}")
    if failures:
        return 1
    print(f"release checks self-test: {count} expectations met; a changed, new, renamed or deleted shared file "
          f"fails a published version and counts for Xahau")
    return 0


if __name__ == "__main__":
    sys.exit(main())
