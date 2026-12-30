#!/usr/bin/env bash
# The Xahau half of release-watch.yml: is there a xahaud release newer than the one the
# repository describes, and if so, move the repository to it.
#
#   .ci-config/xahau-release-watch.sh --check
#   .ci-config/xahau-release-watch.sh bump <release>
#   .ci-config/xahau-release-watch.sh changes <old release> <new release>
#
# --check reads the release in Xahau/Protocol/source.json and the newest release of
# Xahau/xahaud that is neither a draft nor a prerelease, or XAHAU_RELEASE instead of the
# latter when it is set. It writes old_release, new_release, drift (the two differ) and
# newer (the new one is ahead) to $GITHUB_OUTPUT, or to stdout without it.
#
# bump rewrites Dockerfile.xahaud, the files of Xahau/Protocol that `update` writes (definitions,
# source.json, the tables, the list of amendments and the sources they are made from) and
# xahau-genesis.json, which have to move together: TestUStandImage compares the first with
# source.json. The order follows from `update` refusing a node of another release: the new
# binary first runs from the current genesis file, `update` reads its protocol, the genesis
# file is regenerated, and the stand is started again to prove the result. The current
# genesis holds the last known mainnet amendments, so the enabled state stays that of
# mainnet; how mainnet has moved since is for definitions-watch to report.
#
# changes prints, for the pull request of a bump, the comparison of the two release commits,
# which of the files in xahau-watched-sources.txt differ between them or are gone, and what
# the move of the pin leaves to be done by hand.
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
WATCHED=.ci-config/xahau-watched-sources.txt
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

# `path sha` of every file at a commit. A cut list would report files as gone.
tree_of() {
  local answer
  answer=$(gh api "repos/$UPSTREAM/git/trees/$1?recursive=1") || return 1
  python3 -c '
import json, sys
tree = json.load(sys.stdin)
if tree["truncated"] or not tree["tree"]:
    sys.exit("the list of files of " + sys.argv[1] + " is cut or empty")
for entry in tree["tree"]:
    if entry["type"] == "blob":
        print(entry["path"], entry["sha"])' "$1" <<< "$answer" | tr -d '\r'
}

# The amendments of which the new list says something else than the committed one of the old release.
amendment_changes() {
  local list=Xahau/Protocol/amendments.json committed
  committed=$(git show "HEAD:$SOURCE" 2>/dev/null | python3 -c 'import json, sys; print(json.load(sys.stdin)["release"])' 2>/dev/null | tr -d '\r') || committed=""
  if [ "$committed" != "$1" ] || ! git cat-file -e "HEAD:$list" 2>/dev/null; then
    printf 'The committed `%s` is not that of %s, so compare the two lists by hand.\n\n' "$list" "$1"
    return
  fi
  python3 -c '
import json, sys
def read(text):
    return {a["name"]: a for a in json.loads(text)["amendments"]}
old = read(sys.stdin.buffer.read().decode("utf-8"))
new = read(open(sys.argv[1], encoding="utf-8").read())
lines = []
for name in sorted(old.keys() | new.keys()):
    before, after = old.get(name), new.get(name)
    if before is None:
        lines.append(f"- `{name}`: new")
    elif after is None:
        lines.append(f"- `{name}`: gone")
    else:
        parts = [f"{key} {before[key]} -> {after[key]}".lower() for key in ("supported", "retired") if before[key] != after[key]]
        added = sorted(set(after["askedIn"]) - set(before["askedIn"]))
        dropped = sorted(set(before["askedIn"]) - set(after["askedIn"]))
        parts += [f"now asked in `{path}`" for path in added] + [f"no longer asked in `{path}`" for path in dropped]
        if parts:
            lines.append(f"- `{name}`: " + "; ".join(parts))
if lines:
    print("Read the classes of these again:\n\n" + "\n".join(lines) + "\n")
else:
    print("No amendment is new or gone, or has another state or other places that ask for it.\n")
' "$list" < <(git show "HEAD:$list")
}

changes() {
  require_release "$1"
  require_release "$2"
  local old new watched old_tree new_tree kind path differ="" gone=""
  old=$(gh api "repos/$UPSTREAM/commits/${1//+/%2B}" --jq .sha)
  new=$(gh api "repos/$UPSTREAM/commits/${2//+/%2B}" --jq .sha)
  [[ "$old" =~ ^[0-9a-f]{40}$ && "$new" =~ ^[0-9a-f]{40}$ ]] \
    || { echo "::error::no commit for $1 or $2" >&2; exit 1; }
  watched=$(sed -E 's/\r$//; /^[[:space:]]*(#|$)/d' "$WATCHED")
  [ -n "$watched" ] || { echo "::error::no paths in $WATCHED" >&2; exit 1; }
  old_tree=$(tree_of "$old")
  new_tree=$(tree_of "$new")

  # A path that neither release has is one of dev, which the watch of dev looks after.
  while read -r kind path; do
    case "$kind" in
      gone) gone+="- \`$path\`"$'\n' ;;
      new) differ+="- \`$path\` (new)"$'\n' ;;
      changed) differ+="- \`$path\`"$'\n' ;;
    esac
  done < <(awk '
    FILENAME == ARGV[1] { before[$1] = $2; next }
    FILENAME == ARGV[2] { after[$1] = $2; next }
    ($0 in before) && !($0 in after) { print "gone", $0; next }
    !($0 in before) && ($0 in after) { print "new", $0; next }
    before[$0] != after[$0] { print "changed", $0 }
  ' <(echo "$old_tree") <(echo "$new_tree") <(echo "$watched"))

  printf '## Amendments\n\n'
  printf '`Xahau/Protocol/amendments.json` is rewritten with the release. `TestUAmendmentClasses` is red until every new amendment has a class in `Xahau/Engine/AmendmentClasses.cs`, and `Tests/Xahau.Engine.Tests/ReviewedAskedIn.txt` holds the places that were read.\n\n'
  amendment_changes "$1"
  printf '## Sources of the rules\n\n'
  printf 'All changes between the two releases: https://github.com/%s/compare/%s...%s\n\n' "$UPSTREAM" "$old" "$new"
  if [ -n "$differ" ]; then
    printf 'Watched files that differ. Read them before merging: the library copies rules and limits from them.\n\n%s\n' "$differ"
  else
    printf 'No file of `%s` differs.\n\n' "$WATCHED"
  fi
  if [ -n "$gone" ]; then
    printf 'Gone in the new release. They have to leave `%s`, and their new location has to be added:\n\n%s\n' "$WATCHED" "$gone"
  else
    printf 'No watched path is gone in the new release.\n\n'
  fi
  quotes_by_hand
}

# What the quotes rest on and the bump does not move.
quotes_by_hand() {
  cat <<'STEPS'
## Quotes: by hand, before merging

- [ ] Table: class every new amendment in `Xahau/Engine/AmendmentClasses.cs` and keep its `NotInTheRelease` (the `Supported::no` ones) right, read the changed places again, correct `Tests/Xahau.Engine.Tests/ReviewedAskedIn.txt` and the count and lists of `TestUAmendmentClasses`
- [ ] Vectors: when a file that `Tools/XahauArithmetic/run.sh` reads is among the watched files that differ, listed above, run it (Docker) and set `VectorsCommit` of `TestUArithmetic`
- [ ] Large books (group G): `gh workflow run xahau-stand-large.yml --ref <this branch>`
- [ ] Sample of the replay: `Tests/Xahau.Engine.Tests/TestUReplaySample.cs` passes in `unit`; if it does not, find out why before recording it again (`Tools/XahauReplay/runs/README.md`)
- [ ] Mutations: `bash .ci-config/check-engine-mutations.sh` (Docker) finds every fault; make anew a patch that no longer applies

STEPS
}

case "${1:-}" in
  --check) check ;;
  changes) changes "${2:?usage: xahau-release-watch.sh changes <old> <new>}" "${3:?usage: xahau-release-watch.sh changes <old> <new>}" ;;
  bump) bump "${2:?usage: xahau-release-watch.sh bump <release>}" ;;
  *) echo "usage: xahau-release-watch.sh --check | bump <release> | changes <old> <new>" >&2; exit 2 ;;
esac
