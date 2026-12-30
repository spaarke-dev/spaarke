#!/usr/bin/env bash
# Time the real CI commands on a runner VM, alone and in parallel (ci-self-hosting-r1 task 032, FR-15; design section 2.6).
# Run as root on a VM that bootstrap.sh prepared and that has no registered runner. It registers nothing and needs no
# credential: it clones the public repository over HTTPS, once. How to start it detached and fetch the results: README.md.
#
#   benchmark.sh <commit SHA> [--parallel "1 4 6 8"] [--commands "shard-rest build"] [--output DIR]
#   benchmark.sh <commit SHA> --one <command>       one cold run, as a trial
#   benchmark.sh <commit SHA> ... --dry-run         print the commands, passes and estimate; run nothing. Reads the workflow
#                                                   files of the repository this script is in, whatever the commit
#
# Commands: the names in hosted-medians.json. The steps come from the workflow files of the cloned commit.
# Slots: every parallel run needs its own heavy slot (own user, work directory and npm cache, as a runner has). The script
# refuses when the VM has fewer than the highest parallelism; it adds none, because a slot is what bootstrap.sh makes of
# it. For the default list prepare the VM with `bootstrap.sh --heavy 8`.
# Each run: cleanup-slot.sh --pre-start as root, then a transient systemd unit with the settings of the runner unit, in
# which the slot user runs the job-started hook, the checkout, the workflow's steps and the job-completed hook.
# Passes: with cold caches (NuGet, npm, page cache emptied before the pass, filled by its first runs) and with warm ones.
# A failed run is recorded and never repeated.
# Output (default /var/lib/spaarke-ci/benchmark/<commit>-<time>): results.jsonl (one line per run), failed-tests.jsonl,
# summary.txt, environment.json, progress.log, machine.jsonl (samples every 5 seconds), logs/.
# Exit code: 0 when every run gave a result, also when tests failed; 1 otherwise.
# shellcheck source=bootstrap.sh
source "$(dirname -- "${BASH_SOURCE[0]}")/bootstrap.sh"
set -euo pipefail

PYTHON=${PYTHON:-python3}
LIB=$SCRIPT_DIR/benchmark_lib.py
HOSTED=$SCRIPT_DIR/hosted-medians.json
URL=https://github.com/spaarke-dev/spaarke
RUNNER_UNIT=/etc/systemd/system/spaarke-ci-runner@.service
# Root-owned, on the local disk: the clone and what the slots execute. Removed at the end.
STATE=/mnt/ci-benchmark
RUN_LIMIT=60min
UNIT=spaarke-ci-bench

SHA='' OUT='' SAMPLER='' STARTED=0 ERRORS=0
USED=()
declare -A RUN_OF=() # process of `systemd-run --wait` -> its run: "slot command start-time run-name"

say() {
    printf '%s %s\n' "$(date -u +%H:%M:%SZ)" "$*" | tee -a "$OUT/progress.log"
}

# ---------------------------------------------------------------------------
# Refusals
# ---------------------------------------------------------------------------
refuse_registered() {
    if compgen -G "$RUNNERS/*/.runner" >/dev/null || compgen -G "$BACKUP_DIR/*/.runner" >/dev/null ||
        [[ -n $(systemctl list-units --all --plain --no-legend 'spaarke-ci-runner@*' 2>/dev/null) ]]; then
        die "a runner is registered on this VM (or was, with a backup to restore): the benchmark never shares a VM with CI jobs"
    fi
}

refuse_busy() {
    local slot
    for slot in $(getent group ci-slots | cut -d: -f4 | tr ',' ' '); do
        if pgrep -U "$slot" >/dev/null; then
            die "slot $slot is busy: it has running processes (pgrep -a -U $slot)"
        fi
    done
}

check_vm() {
    local highest=$1 file
    ((EUID == 0)) || die "run as root"
    for file in "$CONFIG" "$RUNNER_ENV" "$RUNNER_UNIT" "$INSTALL_DIR/cleanup-slot.sh" "$INSTALL_DIR/hooks/job-started.sh"; do
        [[ -f $file ]] || die "$file is missing: prepare this VM with bootstrap.sh first"
    done
    refuse_registered
    refuse_busy
    ((10#$HEAVY_SLOTS >= highest)) ||
        die "$highest runs in parallel need $highest heavy slots; this VM has $HEAVY_SLOTS. Run: $INSTALL_DIR/bootstrap.sh --heavy $highest"
    [[ -d /run/systemd/system ]] || die "systemd is not running"
    mountpoint -q /mnt || die "/mnt is not mounted (is spaarke-ci-boot.service running?)"
    "$PYTHON" -c 'import yaml' || die "PyYAML is missing: apt-get install python3-yaml"
}

# ---------------------------------------------------------------------------
# Preparation
# ---------------------------------------------------------------------------
clone_once() {
    local mirror=$STATE/mirror.git
    # No credential helper: the repository is public. No background maintenance: it would run during a measurement.
    local -a git=(env GIT_TERMINAL_PROMPT=0 git -C "$STATE/mirror.git" -c credential.helper= -c gc.auto=0 -c maintenance.auto=false)
    rm -rf -- "$STATE"
    install -d -m 755 "$STATE" "$STATE/source"
    install -m 644 "$LIB" "$STATE/benchmark_lib.py"
    git init -q --bare "$mirror"
    git -C "$mirror" remote add origin "$URL"
    # Full history, because the unit-test shards check it out.
    "${git[@]}" fetch -q --no-tags origin "+$SHA:refs/heads/master" '+refs/tags/*:refs/tags/*'
    "${git[@]}" lfs fetch origin refs/heads/master
    chmod -R a+rX "$mirror"
    git -C "$mirror" archive "$SHA" .github/workflows | tar -x -C "$STATE/source"
}

write_environment() {
    "$PYTHON" - "$SHA" "$PARALLEL" "$HEAVY_SLOTS" "$(DOTNET_NOLOGO=1 "$DOTNET_DIR/dotnet" --version)" "$(node --version)" >"$OUT/environment.json" <<'PY'
import json, os, platform, re, sys
cpu = re.search(r"^model name\s*:\s*(.*)$", open("/proc/cpuinfo").read(), re.M)
memory = re.search(r"^MemTotal:\s+(\d+)", open("/proc/meminfo").read(), re.M)
keys = ("commit", "parallel", "heavy_slots", "dotnet", "node")
print(json.dumps({**dict(zip(keys, sys.argv[1:])), "vcpus": os.cpu_count(), "cpu": cpu and cpu[1],
                  "memory_bytes": int(memory[1]) * 1024, "kernel": platform.release()}, indent=1))
PY
}

# What cleanup-slot.sh leaves: the NuGet HTTP cache and tool caches in the slot's home directory.
clean_home() {
    setpriv --reuid="$1" --regid="$1" --init-groups -- rm -rf -- \
        "/home/$1/.local/share/NuGet" "/home/$1/.nuget" "/home/$1/.npm" "/home/$1/.cache"
}

clean_slots() {
    local slot
    for slot in "${USED[@]}"; do
        clean_home "$slot"
        # Each slot removes what it can of the shared NuGet folder; the caller checks what is left.
        "$INSTALL_DIR/cleanup-slot.sh" --all "$slot" >>"$OUT/progress.log" 2>&1 || true
    done
}

empty_caches() {
    clean_slots
    [[ -z $(ls -A /mnt/ci/nuget) ]] || die "/mnt/ci/nuget could not be emptied: a cold pass would not be cold"
    sync
    echo 3 >/proc/sys/vm/drop_caches
}

# ---------------------------------------------------------------------------
# Runs
# ---------------------------------------------------------------------------
start_run() {
    local slot=$1 command=$2 parallel=$3 cache=$4 run line
    local -a properties=()
    run=p$parallel-$cache-$command
    "$INSTALL_DIR/cleanup-slot.sh" --pre-start "$slot" >>"$OUT/progress.log" 2>&1 || die "slot $slot could not be cleaned"
    # User, environment and limits of a job come from the unit the runners use.
    while IFS= read -r line; do
        properties+=("--property=$line")
    done < <(sed -nE "s/%i/$slot/g; /^(User|WorkingDirectory|NoNewPrivileges|Environment|EnvironmentFile|UMask|KillMode)=/p" "$RUNNER_UNIT")
    # systemd opens the two files as root, so the slot needs no access to the output directory.
    systemd-run --quiet --wait --collect --unit="$UNIT-$run" "${properties[@]}" \
        --property=CPUAccounting=yes --property=MemoryAccounting=yes --property=RuntimeMaxSec=$RUN_LIMIT --property=TimeoutStopSec=30s \
        --property=StandardOutput=append:"$OUT/raw/$run.json" --property=StandardError=append:"$OUT/logs/$run.log" \
        /usr/bin/python3 -I "$STATE/benchmark_lib.py" job --plan "$STATE/plan.json" --command "$command" --sha "$SHA" \
        --slot "$slot" --mirror "$STATE/mirror.git" --hooks "$INSTALL_DIR/hooks" </dev/null &
    RUN_OF[$!]="$slot $command $(date +%s.%N) $run"
}

# Waits for one run to end, records it and puts its slot in FREED.
finish_run() {
    local pid='' rc=0 slot command started run result
    # Not `wait -n`: it can miss a process that ended while another command ran.
    while :; do
        for pid in "${!RUN_OF[@]}"; do
            kill -0 "$pid" 2>/dev/null || break 2
        done
        sleep 1
    done
    wait "$pid" || rc=$?
    read -r slot command started run <<<"${RUN_OF[$pid]}"
    unset "RUN_OF[$pid]"
    result=$("$PYTHON" "$LIB" record --out "$OUT" --run "$run" --sha "$SHA" --command "$command" --parallel "$1" --cache "$2" \
        --slot "$slot" --unit "$UNIT-$run" --exit "$rc" --started "$started" --finished "$(date +%s.%N)")
    [[ $result != error* ]] || ERRORS=$((ERRORS + 1))
    say "$run on $slot: $result"
    FREED=$slot
}

run_pass() {
    local parallel=$1 cache=$2 command slot
    local -a free=("${USED[@]:0:parallel}")
    shift 2
    refuse_registered
    say "pass: $parallel in parallel, $cache caches, $# run(s)"
    [[ $cache != cold ]] || empty_caches
    for command in "$@"; do
        if ((${#free[@]} == 0)); then
            finish_run "$parallel" "$cache"
            free=("$FREED")
        fi
        slot=${free[0]}
        free=("${free[@]:1}")
        start_run "$slot" "$command" "$parallel" "$cache"
    done
    while ((${#RUN_OF[@]})); do
        finish_run "$parallel" "$cache"
    done
    kill -0 "$SAMPLER" 2>/dev/null || say "warning: the sampler has stopped; load, free memory and free disk are missing"
}

# Also after an error or a stop: no run, process, checkout or cache of the benchmark stays.
finish() {
    local rc=$?
    trap - EXIT
    trap '' TERM INT HUP
    set +e
    if ((STARTED)); then
        systemctl stop "$UNIT-*.service" 2>/dev/null
        [[ -z $SAMPLER ]] || kill "$SAMPLER" 2>/dev/null
        clean_slots
        rm -rf -- "$STATE"
        say "ended with exit code $rc; results in $OUT"
    fi
    exit "$rc"
}

# ---------------------------------------------------------------------------
main() {
    local dry_run=0 one='' commands='' highest=1 number line
    local -a selection passes
    PARALLEL='1 4 6 8'
    while (($#)); do
        case $1 in
            --parallel) PARALLEL=${2:?--parallel needs a list}; shift ;;
            --commands) commands=${2:?--commands needs a list}; shift ;;
            --one) one=${2:?--one needs a command}; shift ;;
            --output) OUT=${2:?--output needs a directory}; shift ;;
            --dry-run) dry_run=1 ;;
            -*) die "unknown option: $1" ;;
            *)
                [[ -z $SHA ]] || die "one commit is expected"
                SHA=$1
                ;;
        esac
        shift
    done
    [[ $SHA =~ ^[0-9a-f]{40}$ ]] || die "give the full 40-digit SHA of a commit on GitHub"
    PARALLEL=${PARALLEL//,/ } commands=${commands//,/ }
    [[ -z $one || -z $commands ]] || die "--one and --commands exclude each other"
    [[ -z $one ]] || PARALLEL=1
    [[ $PARALLEL =~ ^\ *[1-9][0-9]?(\ +[1-9][0-9]?)*\ *$ ]] || die "--parallel needs numbers from 1 to 99"
    for number in $PARALLEL; do
        ((number <= highest)) || highest=$number
    done
    [[ $(tr -s ' ' '\n' <<<"$PARALLEL" | sort | uniq -d) == '' ]] || die "--parallel names a number twice"
    selection=(--hosted "$HOSTED" --parallel "$PARALLEL" --commands "$commands" --one "$one")

    if ((dry_run)); then
        "$PYTHON" "$LIB" plan "${selection[@]}" --workflows "$SCRIPT_DIR/../../.github/workflows"
        echo "Needs $highest heavy slot(s). Dry run: nothing was run or changed."
        return 0
    fi

    load_config
    check_vm "$highest"
    export HOME=${HOME:-/root}
    umask 022
    exec 9>/run/spaarke-ci-benchmark.lock
    flock -n 9 || die "another benchmark is running"
    line=$("$PYTHON" "$LIB" passes "${selection[@]}" --lines)
    mapfile -t passes <<<"$line"
    for ((number = 1; number <= highest; number++)); do USED+=("ci-heavy-$number"); done
    OUT=${OUT:-/var/lib/spaarke-ci/benchmark/${SHA:0:12}-$(date -u +%Y%m%dT%H%M%SZ)}
    [[ $OUT == /* ]] || die "--output needs an absolute path"
    [[ ! -e $OUT/results.jsonl ]] || die "$OUT already holds results"
    install -d -m 755 "$OUT" "$OUT/raw" "$OUT/logs"

    trap finish EXIT
    trap 'exit 143' TERM INT HUP
    STARTED=1
    say "output: $OUT"
    "$PYTHON" "$LIB" passes "${selection[@]}" | tee -a "$OUT/progress.log"
    say "cloning $URL at $SHA"
    clone_once
    "$PYTHON" "$LIB" plan "${selection[@]}" --workflows "$STATE/source/.github/workflows" --out "$STATE/plan.json"
    write_environment
    "$PYTHON" "$LIB" sample --out "$OUT/machine.jsonl" --units "/sys/fs/cgroup/system.slice/$UNIT-*.service" --disk /mnt &
    SAMPLER=$!

    for line in "${passes[@]}"; do
        read -ra selection <<<"$line"
        run_pass "${selection[@]}"
    done
    "$PYTHON" "$LIB" summary --out "$OUT" --hosted "$HOSTED" | tee "$OUT/summary.txt"
    ((ERRORS == 0)) || die "$ERRORS run(s) gave no usable result: see the ERR entries above and $OUT/logs"
}

if [[ ${BASH_SOURCE[0]} == "$0" ]]; then
    main "$@"
fi
