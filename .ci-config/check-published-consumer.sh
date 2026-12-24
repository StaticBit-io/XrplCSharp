#!/usr/bin/env bash
# Binary compatibility with the published package: builds Tests/PublishedConsumer against the
# Xrpl package on nuget.org, replaces the assemblies in its output with those of this repository's
# Release build and runs it without rebuilding. Exits non-zero when a member it uses is gone or an
# assembly it loaded is not the repository's.
# Arguments are passed on to "dotnet publish" and "dotnet build" (e.g. -maxcpucount:4).
# Needs jq.
# Limits: only the top-level DLLs of the publish output are copied, not subfolders such as
# runtimes/. The list of assemblies that must be loaded (at the end) has to be updated if one of
# them turns into type forwarders only: the runtime then never loads it.
set -euo pipefail
cd "$(dirname "$0")/.."

work=Tests/PublishedConsumer/bin/compatibility
repo=$work/repository
app=$work/consumer
rm -rf "$work"

# Publish, not build: the output then holds every assembly the library needs, third-party ones
# included, so a dependency that is added or upgraded reaches the consumer too.
dotnet publish Xrpl/Xrpl.csproj -c Release -f net10.0 -o "$repo" "$@"
dotnet build Tests/PublishedConsumer/PublishedConsumer.csproj -c Release -o "$app" "$@"

echo "Published assemblies, before the swap:"
(cd "$app" && sha256sum Xrpl*.dll)

# On the published package first: an expected value that is not the published one proves nothing.
dotnet "$app/PublishedConsumer.dll" > "$work/published.log" || {
    cat "$work/published.log"
    echo "::error::the checks expect something the published package does not give"
    exit 1
}

# A published Xrpl assembly the repository no longer produces must not stay behind and satisfy
# the consumer: an upgraded application would not have it either.
rm "$app"/Xrpl*.dll
cp "$repo"/*.dll "$app"/

# The host loads only what deps.json lists: add an entry for every assembly it does not know yet.
deps=$app/PublishedConsumer.deps.json
for dll in "$repo"/*.dll; do
    file=$(basename "$dll")
    jq --arg file "$file" --arg id "${file%.dll}/0.0.0" '
        .runtimeTarget.name as $target
        | if any(.targets[$target][] | .runtime // {} | keys[]; split("/")[-1] == $file) then .
          else .targets[$target][$id] = { runtime: { ($file): {} } }
             | .libraries[$id] = { type: "project", serviceable: false, sha512: "" }
          end' "$deps" > "$deps.tmp"
    mv "$deps.tmp" "$deps"
done

status=0
dotnet "$app/PublishedConsumer.dll" | tee "$work/run.log" || status=$?

# The run proves something only if it loaded this repository's files.
for name in Xrpl Xrpl.Core Xrpl.AddressCodec Xrpl.BinaryCodec Xrpl.Keypairs; do
    if ! grep -q "^assembly $name " "$work/run.log"; then
        echo "::error::the consumer did not load $name"
        status=1
    fi
done
while read -r _ name hash _; do
    expected=$(sha256sum "$repo/$name.dll" | cut -d' ' -f1)
    if [ "$hash" != "$expected" ]; then
        echo "::error::$name loaded by the consumer is not the repository's build ($hash != $expected)"
        status=1
    fi
done < <(grep '^assembly ' "$work/run.log")

exit "$status"
