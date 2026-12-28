#!/usr/bin/env bash
# Clean one CI runner slot (ci-self-hosting-r1 FR-14). The job hooks source this file; it can also be run by hand:
#   cleanup-slot.sh [--all] [<slot-user>]      (as the slot user, or as root with the slot user named)
#   cleanup-slot.sh --pre-start <slot-user>    (as root, by the runner service before every start, so after every job)
# Kills the slot's leftover processes and empties its workspace, temp directory and npm cache. --all also empties the
# NuGet folder that every slot shares: use it only when no slot is running a job. --pre-start spares no process of the
# slot, empties the whole work directory and keeps the npm cache.

CI_ROOT=/mnt/ci
RUNNERS=/opt/spaarke-ci/runners
SLOT_PATTERN='^ci-(heavy|light)-[1-9][0-9]*$'
shopt -s nullglob dotglob

require_slot_name() {
    if [[ ! $1 =~ $SLOT_PATTERN ]]; then
        echo "::error::spaarke-ci: '$1' is not a runner slot user; refusing to clean" >&2
        return 1
    fi
}

# Sets P_UID, P_PPID and P_STATE for a process; fails when it is gone. No subshell, so the caller lists no child of its own.
read_proc() {
    local key value
    P_UID='' P_PPID=0 P_STATE=''
    {
        while read -r key value _; do
            case $key in
                State:) P_STATE=$value ;;
                PPid:) P_PPID=$value ;;
                Uid:) P_UID=$value ;;
            esac
        done <"/proc/$1/status"
    } 2>/dev/null || return 1
    [[ -n $P_UID ]]
}

# True for the slot's own runner service (Runner.Listener), working from the runner directory.
# A job can give its process the same name, so the hooks do not use this: there the service is an ancestor.
is_runner_service() {
    local pid=$1 runner_dir=$2 cwd arg
    local -a argv=()
    { mapfile -d '' -t argv <"/proc/$pid/cmdline"; } 2>/dev/null || return 1
    for arg in "${argv[@]:0:2}"; do
        case ${arg##*/} in
            Runner.Listener)
                cwd=$(readlink "/proc/$pid/cwd" 2>/dev/null) || return 1
                [[ $cwd == "$runner_dir" || $cwd == "$runner_dir"/* ]]
                return
                ;;
        esac
    done
    return 1
}

# Kills every process of the slot user except this one and its ancestors: for a hook, the runner service, listener and
# worker that started it. With spare-service (cleaning by hand) also except the runner service, found by name.
kill_slot_processes() {
    local user=$1 spare=${2:-} uid pid dir attempt
    local -A keep=()
    local -a targets=()
    require_slot_name "$user" || return 1
    uid=$(id -u "$user") || return 1

    pid=$BASHPID
    while ((pid > 1)); do
        keep[$pid]=1
        read_proc "$pid" || break
        pid=$P_PPID
    done

    for attempt in 1 2 3 4 5 6 7 8 9 10; do
        targets=()
        for dir in /proc/[0-9]*; do
            pid=${dir#/proc/}
            [[ -z ${keep[$pid]:-} ]] || continue
            read_proc "$pid" || continue
            [[ $P_UID == "$uid" && $P_STATE != [ZX] ]] || continue
            if [[ $spare == spare-service ]] && is_runner_service "$pid" "$RUNNERS/$user"; then
                continue
            fi
            targets+=("$pid")
        done
        ((${#targets[@]})) || return 0
        kill -KILL "${targets[@]}" 2>/dev/null
        sleep 0.2
    done
    echo "::error::spaarke-ci: processes of $user survived $attempt kill attempts: ${targets[*]}" >&2
    return 1
}

# Removes everything inside a directory and keeps the directory. Symbolic links are removed, never followed.
empty_dir() {
    [[ -d $1 && ! -L $1 ]] || return 0
    chmod -R u+rwX -- "$1" 2>/dev/null
    find -P "$1" -mindepth 1 -delete
}

# Empties the repository checkouts under work/<repo>/<repo>. The runner's own folders (_actions, _temp, _tool,
# _PipelineMapping) are already filled for the current job when the job-started hook runs, so they are left alone.
wipe_workspace() {
    local user=$1 work entry sub rc=0
    require_slot_name "$user" || return 1
    work=$CI_ROOT/$user/work
    if [[ -L $work ]]; then
        rm -f -- "$work" || return 1
    fi
    for entry in "$work"/*; do
        [[ ${entry##*/} != _* ]] || continue
        if [[ -L $entry || ! -d $entry ]]; then
            rm -f -- "$entry" || rc=1
            continue
        fi
        chmod u+rwx -- "$entry" 2>/dev/null
        for sub in "$entry"/*; do
            if [[ -d $sub && ! -L $sub ]]; then
                empty_dir "$sub" || rc=1
            else
                rm -f -- "$sub" || rc=1
            fi
        done
    done
    return $rc
}

# The slot's TMPDIR, plus what the slot user left in the shared temp directories. NuGet's lock directory belongs to
# whichever slot came first and stays: other slots may be holding locks in it.
wipe_temp() {
    local user=$1 rc=0
    require_slot_name "$user" || return 1
    empty_dir "$CI_ROOT/$user/tmp" || rc=1
    find /tmp /var/tmp /dev/shm "$CI_ROOT/nuget-scratch" -mindepth 1 -maxdepth 1 -user "$user" \
        ! -path "$CI_ROOT/nuget-scratch/lock" -exec rm -rf -- {} + 2>/dev/null
    return $rc
}

# Detaches what is still mounted in the slot's directories, and the slot's FUSE mounts anywhere: they would make every
# later cleanup fail. As root, when the slot has no process left. The last mount goes first.
unmount_slot() {
    local user=$1 uid target rest i rc=0
    local -a targets=()
    require_slot_name "$user" || return 1
    uid=$(id -u "$user") || return 1
    while read -r _ _ _ _ target rest; do
        printf -v target '%b' "$target" # the kernel writes a space as \040
        case $target/ in
            "$CI_ROOT/$user"/* | "/home/$user"/* | "$RUNNERS/$user"/*) targets+=("$target") ;;
            *) [[ ",$rest," != *",user_id=$uid,"* ]] || targets+=("$target") ;;
        esac
    done </proc/self/mountinfo
    for ((i = ${#targets[@]} - 1; i >= 0; i--)); do
        umount --lazy --internal-only --no-canonicalize -- "${targets[i]}" || rc=1
    done
    return $rc
}

cleanup_main() {
    local all=0 pre_start=0 slot='' arg rc=0
    for arg in "$@"; do
        case $arg in
            --all) all=1 ;;
            --pre-start) pre_start=1 ;;
            -h | --help)
                echo "usage: cleanup-slot.sh [--all | --pre-start] [<slot-user>]"
                return 0
                ;;
            -*)
                echo "cleanup-slot.sh: unknown option $arg" >&2
                return 2
                ;;
            *) slot=$arg ;;
        esac
    done
    [[ -n $slot ]] || slot=$(id -un)
    require_slot_name "$slot" || return 2
    local self
    self=$(readlink -f -- "${BASH_SOURCE[0]}") || return 1
    cd / || return 1
    if ((EUID == 0)); then
        # Root kills, because a process of the slot could kill a cleanup that runs as the slot. Everything that touches a
        # path the slot controls then runs as the slot user.
        unset TMPDIR
        if ((pre_start)); then
            kill_slot_processes "$slot" || return 1
        else
            kill_slot_processes "$slot" spare-service || return 1
        fi
        unmount_slot "$slot" || return 1
        exec setpriv --reuid="$slot" --regid="$slot" --init-groups -- bash "$self" "$@"
    fi
    if [[ $(id -un) != "$slot" ]]; then
        echo "cleanup-slot.sh: run as $slot or as root" >&2
        return 2
    fi

    kill_slot_processes "$slot" spare-service || rc=1
    wipe_temp "$slot" || rc=1
    if ((pre_start)); then
        empty_dir "$CI_ROOT/$slot/work" || rc=1
    else
        wipe_workspace "$slot" || rc=1
        empty_dir "$CI_ROOT/$slot/npm" || rc=1
    fi
    if ((all)); then
        empty_dir "$CI_ROOT/nuget" || rc=1
    fi
    if ((rc == 0)); then
        echo "spaarke-ci: cleaned $slot"
    fi
    return $rc
}

if [[ ${BASH_SOURCE[0]} == "$0" ]]; then
    set -uo pipefail
    cleanup_main "$@"
fi
