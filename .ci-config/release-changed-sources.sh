#!/usr/bin/env bash
# Tells whether the sources of a package differ from a release tag: the directory of its project
# and, for a project that imports Xrpl.Engine.Shared.props, that list and the files it links.
# Run from the root of the repository.
#
#   .ci-config/release-changed-sources.sh <tag> <project>
#
# Exit codes: 0 the same; 1 they differ; anything else, they could not be compared.
set -euo pipefail

tag="${1:?usage: release-changed-sources.sh <tag> <project>}"
project="${2:?usage: release-changed-sources.sh <tag> <project>}"

sources=("$(dirname "$project")")
if grep -q 'Xrpl\.Engine\.Shared\.props' "$project"; then
    shared=$(bash "$(dirname "$0")/shared-engine-files.sh" Xrpl.Engine.Shared.props) || exit 2
    mapfile -t linked <<< "$shared"
    sources+=(Xrpl.Engine.Shared.props "${linked[@]}")
fi
git diff --quiet "$tag" -- "${sources[@]}"
