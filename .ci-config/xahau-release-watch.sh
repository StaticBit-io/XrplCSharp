#!/usr/bin/env bash
# The Xahau half of release-watch.yml: is there a xahaud release newer than the one the
# repository describes, and if so, move the repository to it.
#
#   .ci-config/xahau-release-watch.sh --check
#   .ci-config/xahau-release-watch.sh bump <release>
#
# --check reads the release in Xahau/Protocol/source.json and the newest release of
# Xahau/xahaud that is neither a draft nor a prerelease, or XAHAU_RELEASE instead of the
# latter when it is set. It writes old_release, new_release, drift (the two differ) and
# newer (the new one is ahead) to $GITHUB_OUTPUT, or to stdout without it.
#
# bump rewrites Dockerfile.xahaud, the files of Xahau/Protocol that `update` writes (definitions,
# source.json, the table of transaction fields and the sources it is made from) and
# xahau-genesis.json, which have to move together: TestUStandImage compares the first with
# source.json. The order follows from `update` refusing a node of another release: the new
# binary first runs from the current genesis file, `update` reads its protocol, the genesis
# file is regenerated, and the stand is started again to prove the result. The current
# genesis holds the last known mainnet amendments, so the enabled state stays that of
# mainnet; how mainnet has moved since is for definitions-watch to report.
#
# bump leaves the stand up, also after a failure, so that its log can be read.
# Needs: gh (GH_TOKEN), docker compose, dotnet, python3, curl. Set XAHAU_WARNINGS to keep
# what `update` warned about.
set -euo pipefail

cd "$(dirname "$0")/.."

UPSTREAM=Xahau/xahaud
SOURCE=Xahau/Protocol/source.json
DOCKERFILE=.ci-config/Dockerfile.xahaud
COMPOSE=.ci-config/docker-compose.xahau.yml
NODE=http://127.0.0.1:5105
# The tag ends up in a URL, a sed replacement and a branch name, and may come from a
# workflow input: nothing but this form is accepted.
RELEASE_FORM='^[0-9]{4}\.[0-9]+\.[0-9]+-release\+[0-9]+$'

require_release() {
  # @Q keeps a line break in the value from starting a workflow command of its own.
  [[ "$1" =~ $RELEASE_FORM ]] || { echo "::error::not a xahaud release tag: ${1@Q}" >&2; exit 2; }
}

check() {
  local old new drift=false newer=false
  old=$(python3 -c 'import json, sys; print(json.load(open(sys.argv[1], encoding="utf-8"))["release"])' "$SOURCE")
  require_release "$old"
  if [ -n "${XAHAU_RELEASE:-}" ]; then
    new=$XAHAU_RELEASE
  else
    # GitHub's "latest" leaves out drafts and prereleases.
    new=$(gh api "repos/$UPSTREAM/releases/latest" --jq .tag_name)
  fi
  require_release "$new"

  if [ "$new" != "$old" ]; then
    drift=true
    if [ "$(printf '%s\n%s\n' "$old" "$new" | LC_ALL=C sort -V | tail -1)" = "$new" ]; then
      newer=true
    else
      echo "::warning::the newest release $new is behind $old, which the repository describes; nothing is moved back" >&2
    fi
  fi
  echo "Repository: $old. Newest release: $new." >&2
  printf 'old_release=%s\nnew_release=%s\ndrift=%s\nnewer=%s\n' "$old" "$new" "$drift" "$newer" \
    >> "${GITHUB_OUTPUT:-/dev/stdout}"
}

# Ledger 3 or later: before it the close time of the parent is 0 and the node is not ready.
start_stand() {
  docker compose -f "$COMPOSE" up -d --build
  local i seq
  for i in $(seq 1 60); do
    # A release that dropped an amendment of the genesis file cannot follow its ledger.
    if [ -n "$(node_info amendment_blocked 2>/dev/null)" ]; then
      echo "::error::the node is amendment blocked: the genesis file holds an amendment this release does not know (dropped by it, or newer than it)" >&2
      return 1
    fi
    seq=$(node_info validated_ledger seq 2>/dev/null) || seq=0
    if [ "${seq:-0}" -ge 3 ]; then return 0; fi
    sleep 2
  done
  echo "::error::the stand did not validate ledger 3" >&2
  return 1
}

# A member of server_info's "info", empty when the node does not send it.
node_info() {
  curl -sf --max-time 5 -d '{"method":"server_info"}' "$NODE" | python3 -c '
import json, sys
value = json.load(sys.stdin)["result"]["info"]
for name in sys.argv[1:]:
    value = value.get(name, "") if isinstance(value, dict) else ""
print(value)' "$@"
}

protocol_tool() {
  dotnet run --project Tools/XahauProtocol -- "$@"
}

bump() {
  local release=$1 digest sha warnings build
  require_release "$release"
  warnings=${XAHAU_WARNINGS:-$(mktemp)}

  # The asset is named like the tag, and its "+" has to be sent as %2B.
  digest=$(gh api "repos/$UPSTREAM/releases/tags/${release//+/%2B}" \
    --jq ".assets[] | select(.name == \"$release\") | .digest")
  [[ "$digest" =~ ^sha256:[0-9a-f]{64}$ ]] \
    || { echo "::error::GitHub states no SHA-256 for the asset of $release" >&2; exit 1; }
  sha=${digest#sha256:}

  sed -i -E "s#^ARG XAHAUD_RELEASE=.+\$#ARG XAHAUD_RELEASE=$release#; s#^ARG XAHAUD_SHA256=.+\$#ARG XAHAUD_SHA256=$sha#" "$DOCKERFILE"
  grep -qxF "ARG XAHAUD_RELEASE=$release" "$DOCKERFILE" && grep -qxF "ARG XAHAUD_SHA256=$sha" "$DOCKERFILE" \
    || { echo "::error::rewriting the pin in $DOCKERFILE failed" >&2; exit 1; }

  echo "== The new binary on the current genesis file"
  start_stand

  # A new type or flag stops `update` until Tools/XahauProtocol/TransactionCategories.cs names it.
  echo "== Definitions, source.json and the table of transaction fields"
  protocol_tool update "$NODE" "$release" 2> "$warnings" || { cat "$warnings" >&2; exit 1; }
  cat "$warnings" >&2

  echo "== Genesis file"
  python3 .ci-config/generate-xahau-genesis.py

  echo "== The stand on the new genesis file"
  docker compose -f "$COMPOSE" down
  start_stand
  build=$(node_info build_version)
  [ "$build" = "$release" ] || { echo "::error::the stand runs '$build', not $release" >&2; exit 1; }
  protocol_tool diff "$NODE"
  echo "The stand runs $release and agrees with the files."
}

case "${1:-}" in
  --check) check ;;
  bump) bump "${2:?usage: xahau-release-watch.sh bump <release>}" ;;
  *) echo "usage: xahau-release-watch.sh --check | bump <release>" >&2; exit 2 ;;
esac
