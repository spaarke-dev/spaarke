#!/usr/bin/env bash
# ACTIONS_RUNNER_HOOK_JOB_STARTED (ci-self-hosting-r1 FR-14). Runs as the slot user before the first job step; a
# non-zero exit fails the job. Leaves the slot with no leftover process, an empty workspace and enough free disk.
set +e
set -uo pipefail
PATH=/usr/sbin:/usr/bin:/sbin:/bin
MIN_FREE_PERCENT=15

here=$(dirname -- "$(readlink -f -- "${BASH_SOURCE[0]}")")
# shellcheck source=../cleanup-slot.sh
source "$here/../cleanup-slot.sh" || exit 1
cd / || exit 1

fail() {
    echo "::error::spaarke-ci: $1"
    exit 1
}

slot=$(id -un)
require_slot_name "$slot" || exit 1
[[ -d $CI_ROOT/$slot ]] || fail "$CI_ROOT/$slot is missing (is spaarke-ci-boot.service running?): job refused"

kill_slot_processes "$slot" || fail "leftover processes of $slot could not be killed: job refused"
wipe_workspace "$slot" || fail "the workspace of $slot could not be emptied: job refused"
wipe_temp "$slot" || fail "the temp directory of $slot could not be emptied: job refused"

# Build outputs shared between the jobs of one run (design section 2.4). Another slot may be pruning at the same time.
if [[ -d /mnt/ci-build ]]; then
    find /mnt/ci-build -mindepth 1 -maxdepth 1 -mmin +360 -exec rm -rf -- {} + ||
        echo "::warning::spaarke-ci: some old build outputs under /mnt/ci-build could not be removed"
fi

# /mnt holds the job's files; / holds the home directories, /tmp and the runner's logs.
for disk in / /mnt; do
    used=$(df -P "$disk" | awk 'NR == 2 { sub("%", "", $5); print $5 }')
    [[ $used =~ ^[0-9]+$ ]] || fail "could not read the free space on $disk: job refused"
    free=$((100 - used))
    ((free >= MIN_FREE_PERCENT)) || fail "only ${free}% free on $disk (minimum ${MIN_FREE_PERCENT}%): job refused"
done
echo "spaarke-ci: slot $slot is clean, ${free}% free on /mnt"
