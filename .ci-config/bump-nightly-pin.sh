#!/usr/bin/env bash
# Move the nightly stand to the newest xrpld build published in the nightly apt
# channel: copy that build's .deb to this repository's mirror, rewrite the pin in
# Dockerfile.nightly and regenerate rippled.batchv11.cfg from the matching develop
# commit.
#
# Why this needs to happen regularly, not only when a new amendment is wanted:
# definitions-watch raises its stand from docker-compose.batchv11.yml, i.e. from
# THIS pin. While the pin is stale the weekly monitor diffs definitions.json
# against a build older than the one CI runs and reports "in sync" about the
# past — which is how rippled 3.3.0 renaming sfMutableFlags to sfImmutableFlags
# and moving SponsorshipSet onto delta fields reached the CI bump PR unnoticed.
#
# Why a mirror: since late November 2026 deb-develop keeps only its last seven
# builds (about two days) and deletes older .deb files from the pool, so a pin
# that installs from the channel stops building within days. The pinned .deb is
# copied to a prerelease of this repository, tag nightly-xrpld-<build>, asset
# xrpld_amd64.deb, after its SHA256 is checked against the channel's Packages
# index; Dockerfile.nightly installs that copy and checks the same digest.
#
# The generated config MUST come from the commit the pinned binary was built
# from: a newer ref can emit feature names the binary does not know, and rippled
# rejects unknown names in config at startup. The commit is taken from the
# version string itself, so the two cannot drift apart.
#
# Usage:
#   .ci-config/bump-nightly-pin.sh            # mirror and pin the newest build
#   .ci-config/bump-nightly-pin.sh --check    # report only, change nothing
#
# Bumping publishes a GitHub release, so it needs `gh` authenticated with
# contents:write on the mirror repository (taken from ARG XRPLD_MIRROR).
#
# Outputs (stdout, and $GITHUB_OUTPUT when set):
#   old_version, new_version, new_ref, age_days (age of the CURRENT pin),
#   pin_available (whether the current pin's mirror asset can be downloaded),
#   bumped, changed (whether the pin in Dockerfile.nightly moved)
#
# Exit codes: 0 done or already current (see `bumped`), 1 error.

set -euo pipefail

CHANNEL_URL="https://packages.xrplf.org/repository/deb-develop"
PACKAGES_URL="$CHANNEL_URL/dists/any/main/binary-amd64/Packages"
MIRROR_TAG_PREFIX="nightly-xrpld-"
MIRROR_ASSET="xrpld_amd64.deb"
# Mirror releases to keep besides the old and new pins: room to roll back a bump
# without letting a release per bump pile up on the repository's releases page.
MIRROR_KEEP=3
DIR="$(cd "$(dirname "$0")" && pwd)"
DOCKERFILE="$DIR/Dockerfile.nightly"
CFG="$DIR/rippled.batchv11.cfg"

check_only=false
if [ "${1:-}" = "--check" ]; then
  check_only=true
elif [ $# -gt 0 ]; then
  echo "usage: $(basename "$0") [--check]" >&2
  exit 1
fi

for f in "$DOCKERFILE" "$CFG"; do
  [ -f "$f" ] || { echo "error: not found: $f" >&2; exit 1; }
done

read_arg() {
  sed -n -E "s/^ARG $1=(.+)\$/\\1/p" "$DOCKERFILE"
}

build_of() {
  printf '%s' "$1" | sed -n -E 's/^.*-([0-9]+)\.[0-9]{8}git[0-9a-f]+$/\1/p'
}

old_version=$(read_arg XRPLD_VERSION)
mirror=$(read_arg XRPLD_MIRROR)
if [ -z "$old_version" ] || [ -z "$mirror" ]; then
  echo "error: could not read ARG XRPLD_VERSION / XRPLD_MIRROR from $DOCKERFILE" >&2
  exit 1
fi
mirror_repo=$(printf '%s' "$mirror" | sed -n -E 's#^https://github\.com/([^/]+/[^/]+)/releases/download/?$#\1#p')
if [ -z "$mirror_repo" ]; then
  echo "error: XRPLD_MIRROR '$mirror' is not a github.com releases/download URL" >&2
  exit 1
fi

mirror_url() {
  printf '%s/%s%s/%s' "$mirror" "$MIRROR_TAG_PREFIX" "$1" "$MIRROR_ASSET"
}

# The pin is only as good as the file it points at: check that its mirror asset
# still downloads, so a deleted release is caught by the weekly watch rather
# than by the next stand build.
pin_available=false
old_build=$(build_of "$old_version")
if [ -n "$old_build" ] && curl -sfL --max-time 60 -r 0-0 -o /dev/null "$(mirror_url "$old_build")"; then
  pin_available=true
fi

packages=$(curl -sf --max-time 60 "$PACKAGES_URL") || {
  echo "error: could not fetch $PACKAGES_URL" >&2
  exit 1
}

# Version strings look like 0.0.0~dev-1329.20261023git1f46f75: upstream version, a build
# number, the build date and the short develop commit it was built from. Three things follow.
#
# The upstream part carries no information on develop. Since XRPLF/rippled#8457 (merged
# 2026-10-01, first build 0.0.0~dev-1221) the version comes from a git tag only, and an
# untagged develop commit is always 0.0.0-dev. The build number is monotonic, so the sort
# below keys on it rather than on dpkg version ordering.
#
# Only the real `xrpld` package counts: `xrpld-assert` (a build with assertions on) also
# Provides xrpld and must never be picked by accident.
#
# Not every entry carries the suffix: some builds are published as bare
# "<upstream>-<build>" with no commit in them. There is no ref to generate a config from, so
# they are skipped rather than guessed at.
#
# Each line: <build> <version> <Filename> <SHA256>
newest=$(printf '%s\n' "$packages" \
  | awk '
      /^Package: / { pkg = $2; ver = ""; file = ""; sha = ""; next }
      /^Version: / { ver = $2; next }
      /^Filename: / { file = $2; next }
      /^SHA256: / { sha = $2; next }
      /^$/ { if (pkg == "xrpld" && ver != "" && file != "" && sha != "") print ver, file, sha; pkg = "" }
      END { if (pkg == "xrpld" && ver != "" && file != "" && sha != "") print ver, file, sha }' \
  | while read -r v file sha; do
      build=$(build_of "$v")
      [ -n "$build" ] && printf '%s %s %s %s\n' "$build" "$v" "$file" "$sha"
    done \
  | LC_ALL=C sort -k1,1n | tail -1)

if [ -z "$newest" ]; then
  echo "error: no parseable xrpld versions in the deb-develop Packages index" >&2
  exit 1
fi

read -r new_build new_version new_file new_sha <<< "$newest"
new_ref=$(printf '%s' "$new_version" | sed -n -E 's/^.*-[0-9]+\.[0-9]{8}git([0-9a-f]+)$/\1/p')
if [ -z "$new_ref" ]; then
  echo "error: could not extract the develop commit from '$new_version'" >&2
  exit 1
fi

# The build date is the pin's age. It carries no time of day, so the age is whole days from
# midnight UTC - which is all the allowance in nightly-pin-watch.yml is measured in anyway.
old_date=$(printf '%s' "$old_version" | sed -n -E 's/^.*-[0-9]+\.([0-9]{8})git[0-9a-f]+$/\1/p')
age_days=""
if [ -n "$old_date" ]; then
  old_epoch=$(date -u -d "$old_date" +%s 2>/dev/null || echo "")
  if [ -n "$old_epoch" ]; then
    age_days=$(( ( $(date -u +%s) - old_epoch ) / 86400 ))
  fi
fi

# Download the build from the channel, check it against the index, and publish it as
# the mirror release unless that release already holds the same bytes.
publish_mirror() {
  local tag="$MIRROR_TAG_PREFIX$new_build"
  local work
  work=$(mktemp -d)
  # shellcheck disable=SC2064 # expand now: $work is local and gone by the time EXIT fires
  trap "rm -rf '$work'" EXIT
  local deb="$work/$MIRROR_ASSET"

  if curl -sfL --max-time 300 -o "$deb" "$(mirror_url "$new_build")" \
      && echo "$new_sha  $deb" | sha256sum -c --status -; then
    echo "Mirror $tag already holds $new_version."
    return 0
  fi

  curl -fL --max-time 600 --retry 3 -o "$deb" "$CHANNEL_URL/$new_file"
  if ! echo "$new_sha  $deb" | sha256sum -c --status -; then
    echo "error: $new_file does not match the SHA256 in the Packages index" >&2
    exit 1
  fi

  local notes
  notes=$(printf 'Mirror of xrpld %s from %s, for the nightly integration stand (.ci-config/Dockerfile.nightly).\n\ndeb-develop keeps only its newest builds, so the stand installs this copy instead. SHA256: %s\n\nNot an SDK release.' \
    "$new_version" "$CHANNEL_URL" "$new_sha")
  if gh release view "$tag" --repo "$mirror_repo" >/dev/null 2>&1; then
    gh release upload "$tag" "$deb" --repo "$mirror_repo" --clobber
  else
    # --latest=false: the repository's "Latest" badge belongs to the SDK releases.
    gh release create "$tag" "$deb" --repo "$mirror_repo" \
      --title "xrpld nightly $new_version (CI stand mirror)" \
      --notes "$notes" --prerelease --latest=false
  fi

  # Read it back through the public URL the Dockerfile uses, not through gh. A fresh
  # asset answers 404 on that URL for a few minutes after the upload (seen on the
  # first mirror, nightly-xrpld-1435) while the API already lists it, hence the
  # retries on every error rather than only on transient ones.
  rm -f "$deb"
  curl -sfL --max-time 300 --retry 40 --retry-delay 15 --retry-all-errors \
    -o "$deb" "$(mirror_url "$new_build")"
  if ! echo "$new_sha  $deb" | sha256sum -c --status -; then
    echo "error: the mirror asset for $tag does not match after upload" >&2
    exit 1
  fi
  echo "Mirrored $new_version to $mirror_repo release $tag."
}

prune_mirror() {
  local keep_tags tags
  keep_tags=$(printf '%s%s\n%s%s\n' "$MIRROR_TAG_PREFIX" "$old_build" "$MIRROR_TAG_PREFIX" "$new_build")
  tags=$(gh release list --repo "$mirror_repo" --limit 200 --json tagName --jq '.[].tagName' \
    | grep -E "^${MIRROR_TAG_PREFIX}[0-9]+\$" \
    | sed "s/^${MIRROR_TAG_PREFIX}//" | LC_ALL=C sort -rn | sed "s/^/${MIRROR_TAG_PREFIX}/" || true)
  printf '%s\n' "$tags" | tail -n +"$((MIRROR_KEEP + 1))" | while IFS= read -r tag; do
    [ -n "$tag" ] || continue
    grep -qxF "$tag" <<< "$keep_tags" && continue
    echo "Deleting superseded mirror release $tag."
    gh release delete "$tag" --repo "$mirror_repo" --cleanup-tag --yes
  done
}

bumped=false
changed=false
if [ "$old_version" = "$new_version" ] && [ "$pin_available" = true ]; then
  echo "Nightly pin is already the newest build ($old_version) and its mirror is available."
elif [ "$check_only" = true ]; then
  if [ "$pin_available" != true ]; then
    echo "Nightly pin $old_version has no downloadable mirror asset; the stand cannot be built until it is re-pinned."
  fi
  if [ "$old_version" != "$new_version" ]; then
    echo "Nightly pin $old_version is behind $new_version (build ${new_build}); run without --check to bump."
  fi
else
  publish_mirror
  if [ "$old_version" != "$new_version" ]; then
    # Match whole values so a partially-rewritten pin cannot survive.
    sed -i -E \
      -e "s#^ARG XRPLD_VERSION=.+\$#ARG XRPLD_VERSION=${new_version}#" \
      -e "s#^ARG XRPLD_DEB_SHA256=.+\$#ARG XRPLD_DEB_SHA256=${new_sha}#" \
      "$DOCKERFILE"
    if [ "$(read_arg XRPLD_VERSION)" != "$new_version" ] || [ "$(read_arg XRPLD_DEB_SHA256)" != "$new_sha" ]; then
      echo "error: rewriting the pin in $DOCKERFILE failed" >&2
      exit 1
    fi
    bash "$DIR/generate-amendments.sh" "$new_ref" "$CFG"
    changed=true
    echo "Nightly pin bumped: $old_version -> $new_version (ref $new_ref)."
  fi
  prune_mirror
  bumped=true
fi

[ -n "$age_days" ] && echo "Current pin age before this run: ${age_days}d."
echo "Current pin mirror available: $pin_available."

if [ -n "${GITHUB_OUTPUT:-}" ]; then
  {
    echo "old_version=$old_version"
    echo "new_version=$new_version"
    echo "new_ref=$new_ref"
    echo "age_days=${age_days:-unknown}"
    echo "pin_available=$pin_available"
    echo "bumped=$bumped"
    echo "changed=$changed"
  } >> "$GITHUB_OUTPUT"
fi
