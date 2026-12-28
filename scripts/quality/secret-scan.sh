#!/bin/sh
# secret-scan.sh -- run gitleaks the same way in every layer (ci-self-hosting-r1 task 021, spec FR-09).
#
# Usage: sh scripts/quality/secret-scan.sh <mode>
#   staged                 the staged changes only (.husky/pre-commit)
#   push                   the commits being pushed; reads git's pre-push ref lines on stdin (.husky/pre-push)
#   range <base> <head>    the commits in base..head (`secret-scan` job in ci-router.yml). Fails on an empty or
#                          unresolvable range instead of passing without scanning.
#   history                every commit of every ref (`secret-scan-history` job in nightly-health.yml). Prints only
#                          the count unless SECRET_SCAN_LOCATIONS=true: a public run log must not say where an
#                          unrotated secret sits.
#
# Output is path, line, rule id and commit, never the matched value (--redact and a fixed report template).
# .gitleaks.toml is the only allow-list: inline `gitleaks:allow` comments are ignored and a .gitleaksignore file
# fails the scan.
# Without gitleaks on PATH, staged and push print one line and pass; range and history fail.
# Controls: scripts/quality/tests/test_secret_scan.py.
# Exit: 0 clean (or skipped), 1 findings or the scan errored, 2 the scan could not run.

set -u

mode="${1:-}"
bin="${GITLEAKS:-gitleaks}"

fail() {
  echo "::error::secret-scan: $1" >&2
  exit 2
}

case "$mode" in
  staged | push | range | history) ;;
  *) fail "usage: secret-scan.sh staged | push | range <base> <head> | history" ;;
esac

if ! command -v "$bin" >/dev/null 2>&1; then
  case "$mode" in
    staged | push)
      echo "secret scan skipped: gitleaks is not installed. Install it with: pwsh scripts/quality/install-gitleaks.ps1"
      exit 0
      ;;
    *) fail "gitleaks is not installed" ;;
  esac
fi

root=$(git rev-parse --show-toplevel) || exit 2
cd "$root" || exit 2
[ -f .gitleaks.toml ] || fail ".gitleaks.toml is missing"

# gitleaks reads a .gitleaksignore as a second allow-list, and no flag turns off the one in the repository root
# (--gitleaks-ignore-path only adds places to look), so its presence fails the scan.
ignore_files=':(glob,icase)**/.gitleaksignore'
ignore_advice="Delete it: a false positive is allowed only in .gitleaks.toml, with its reason."
if [ -e .gitleaksignore ] || [ -n "$(git ls-files -- "$ignore_files")" ]; then
  fail "the repository holds a .gitleaksignore file. $ignore_advice"
fi

# gitleaks reads what `git log -p` and `git diff` print, so a developer's git config must not reshape it: colour makes
# it report nothing, and other prefixes change the paths that .gitleaks.toml matches. These settings win over every
# config file. GIT_CONFIG_PARAMETERS (`git -c`, which git hands to hooks) would win over them, so it is dropped.
unset GIT_CONFIG_PARAMETERS
n="${GIT_CONFIG_COUNT:-0}"
for setting in color.ui=never color.diff=never diff.noprefix=false diff.mnemonicPrefix=false diff.srcPrefix=a/ \
  diff.dstPrefix=b/; do
  export "GIT_CONFIG_KEY_$n=${setting%%=*}" "GIT_CONFIG_VALUE_$n=${setting#*=}"
  n=$((n + 1))
done
export GIT_CONFIG_COUNT="$n"

# A committed .gitattributes can mark a path `-diff` or `binary`; git then prints no content for it and gitleaks sees
# none. Attributes are read from the empty tree instead (git 2.41 or later), so none in the repository apply.
GIT_ATTR_SOURCE=$(git hash-object -t tree --stdin </dev/null) || exit 2
export GIT_ATTR_SOURCE

template=$(mktemp) || exit 2
trap 'rm -f "$template"' EXIT
printf '%s\n' '{{ range . }}{{ .File }}:{{ .StartLine }} rule={{ .RuleID }}{{ if .Commit }} commit={{ printf "%.10s" .Commit }}{{ end }}
{{ end }}' >"$template"

scan() {
  "$bin" "$@" --config .gitleaks.toml --redact --no-banner --ignore-gitleaks-allow \
    --report-format template --report-template "$template" --report-path - </dev/null
}

# Scans the commits named by the revision arguments in $1. A merge commit has no diff in `git log -p`, so a secret
# typed while resolving a conflict would pass unseen: a second pass over the merges uses remerge, which shows exactly
# what a merge commit adds beyond git's own merge of its parents. (Separate pass, so the first one stays plain
# gitleaks. A path reported by this pass can carry git's "b/" prefix, which the path patterns of .gitleaks.toml accept.)
# Before both, refuses a .gitleaksignore that any of these commits adds or changes, checked out or not.
scan_commits() {
  rc=0
  # shellcheck disable=SC2086 # $1 is a list of revision arguments
  touched=$(git log --full-history --diff-merges=first-parent --diff-filter=d --name-only --format= $1 -- \
    "$ignore_files") || fail "cannot list the files of the scanned commits"
  [ -z "$touched" ] || fail "a scanned commit adds or changes a .gitleaksignore file. $ignore_advice Then remove it from the branch's commits."
  scan git --log-opts="$1" || rc=1
  # shellcheck disable=SC2086 # $1 is a list of revision arguments
  if [ -n "$(git rev-list --merges --max-count=1 $1)" ]; then
    scan git --log-opts="--merges --diff-merges=remerge $1" || rc=1
  fi
  return "$rc"
}

is_zero() {
  case "$1" in
    *[!0]*) return 1 ;;
    *) return 0 ;;
  esac
}

case "$mode" in
  staged)
    scan protect --staged
    ;;

  push)
    status=0
    while read -r _local_ref local_sha _remote_ref remote_sha; do
      [ -n "$local_sha" ] || continue
      is_zero "$local_sha" && continue # branch deletion
      revs="$local_sha"
      if ! is_zero "$remote_sha" && git cat-file -e "$remote_sha^{commit}" 2>/dev/null; then
        revs="$revs ^$remote_sha"
      fi
      revs="$revs --not --remotes" # only what no remote-tracking branch has yet
      # shellcheck disable=SC2086 # revs is a list of revision arguments
      if ! count=$(git rev-list --count $revs); then
        echo "::error::secret-scan: cannot list the commits being pushed" >&2
        status=1
        continue
      fi
      [ "$count" -gt 0 ] || continue
      scan_commits "$revs" || status=1
    done
    exit "$status"
    ;;

  range)
    base="${2:-}"
    head="${3:-}"
    for rev in "$base" "$head"; do
      if [ -z "$rev" ] || ! git cat-file -e "$rev^{commit}" 2>/dev/null; then
        fail "cannot resolve '$rev' in range '$base..$head' (is it fetched?)"
      fi
    done
    count=$(git rev-list --count "$base..$head") || fail "cannot list commits in '$base..$head'"
    [ "$count" -gt 0 ] || fail "range '$base..$head' holds no commit: nothing would be scanned"
    echo "secret-scan: scanning $count commit(s) in $base..$head"
    scan_commits "$base..$head"
    ;;

  history)
    [ "$(git rev-parse --is-shallow-repository)" = "false" ] || fail "shallow clone: the history scan needs every commit"
    if [ "${SECRET_SCAN_LOCATIONS:-}" != "true" ]; then
      printf '%s\n' '{{ len . }} finding(s) in history. Locations are withheld from this log; list them locally with: gitleaks git --redact --verbose --config .gitleaks.toml --ignore-gitleaks-allow .' >"$template"
    fi
    status=0
    scan git || status=1
    # The same second pass as in scan_commits: `git log -p` shows nothing of a merge commit.
    if [ -n "$(git rev-list --all --merges --max-count=1)" ]; then
      scan git --log-opts="--all --merges --diff-merges=remerge" || status=1
    fi
    exit "$status"
    ;;
esac
