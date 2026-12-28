#!/usr/bin/env bash
# ACTIONS_RUNNER_HOOK_JOB_COMPLETED (ci-self-hosting-r1 FR-14). Repeats the job-started cleanup, so that nothing of a
# job stays on the slot while it is idle. Touches only this slot's files.
set +e
set -uo pipefail
PATH=/usr/sbin:/usr/bin:/sbin:/bin

here=$(dirname -- "$(readlink -f -- "${BASH_SOURCE[0]}")")
# shellcheck source=../cleanup-slot.sh
source "$here/../cleanup-slot.sh" || exit 1
cd / || exit 1

slot=$(id -un)
require_slot_name "$slot" || exit 1

rc=0
kill_slot_processes "$slot" || rc=1
wipe_workspace "$slot" || rc=1
wipe_temp "$slot" || rc=1
if ((rc != 0)); then
    echo "::error::spaarke-ci: slot $slot could not be fully cleaned after the job"
fi
exit $rc
