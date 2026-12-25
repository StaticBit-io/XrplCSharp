#!/usr/bin/env bash
# Pushes the packages of .ci-config/packages.txt, one at a time in the order of that file.
# Usage: publish-packages.sh <directory> <source> <api key> [--wait-for-nuget-org]
# With --wait-for-nuget-org a package is pushed only once nuget.org serves the versions of the
# packages it depends on, so that nobody is offered a version that does not restore.
# A version the source already has is skipped, so a run that stopped half way can be repeated.
set -euo pipefail
dir=${1:?usage: publish-packages.sh <directory> <source> <api key> [--wait-for-nuget-org]}
source=${2:?missing source}
key=${3:?missing api key}
wait=${4:-}
list=$(dirname "$0")/packages.txt

# Indexing on nuget.org takes minutes; its temporary key is valid for an hour. Past that the
# push fails, and a new run takes up where this one stopped.
attempts=${PUBLISH_WAIT_ATTEMPTS:-60}
pause=${PUBLISH_WAIT_SECONDS:-30}

# The one file of a package: the digit keeps "Xrpl" from matching "Xrpl.Core".
package_file() {
    local files=("$dir/$1".[0-9]*.nupkg)
    if [ "${#files[@]}" -ne 1 ] || [ ! -f "${files[0]}" ]; then
        echo "::error::expected one package of $1 in $dir" >&2
        return 1
    fi
    echo "${files[0]}"
}

version_of() {
    local file
    file=$(basename "$(package_file "$1")" .nupkg)
    echo "${file#"$1".}"
}

wait_for() {
    local id=$1 version url try
    version=$(version_of "$id")
    url="https://api.nuget.org/v3-flatcontainer/${id,,}/index.json"
    for ((try = 1; try <= attempts; try++)); do
        if curl -fsS "$url" 2>/dev/null | jq -e --arg v "${version,,}" '.versions | index($v)' > /dev/null; then
            return 0
        fi
        echo "Waiting for nuget.org to serve $id $version ($try/$attempts)."
        sleep "$pause"
    done
    echo "::error::nuget.org does not serve $id $version. Nothing that depends on it was pushed; run the workflow again once it does."
    return 1
}

# Before the first push: every package of the list is there.
while read -r id _ <&3; do
    [[ -z "$id" || "$id" == \#* ]] && continue
    package_file "$id" > /dev/null
done 3< "$list"

while read -r id _ dependencies <&3; do
    [[ -z "$id" || "$id" == \#* ]] && continue
    if [ "$wait" = "--wait-for-nuget-org" ]; then
        for dependency in $dependencies; do
            wait_for "$dependency"
        done
    fi
    dotnet nuget push "$(package_file "$id")" --skip-duplicate --source "$source" --api-key "$key"
done 3< "$list"
