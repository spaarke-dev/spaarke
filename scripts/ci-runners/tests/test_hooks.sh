#!/usr/bin/env bash
# Container test of the CI runner scripts (ci-self-hosting-r1 FR-14; task 031 acceptance criteria).
#   bash scripts/ci-runners/tests/test_hooks.sh           needs Docker; runs itself inside ubuntu:24.04 (CI: about 3 minutes)
#   bash scripts/ci-runners/tests/test_hooks.sh --full    the same with the real toolchain downloads (about 10 minutes)
# Scope: the hook contract, isolation between slots, what a job can and cannot change for root and for later jobs,
# idempotence and the negative cases. Without --full, PowerShell, the .NET SDK, Node, Python, Pester and the runner application
# are small stand-ins and only the packages the scripts themselves use are installed; users, permissions, hooks,
# registration and cleanup are the real scripts. It registers nothing and contacts no repository API: curl, systemctl
# and config.sh are stubbed where register-runners.sh would use them. SYS_ADMIN and no AppArmor profile: one case mounts.
# SYS_PTRACE: root on a VM can read where another user's process works, which is how the runner service is recognised.
# Only a real VM shows systemd running the units, the runner's --once, the disk and cloud-init's mount, and NuGet itself.
set -uo pipefail

if [[ ${1:-} != --inside ]]; then
    [[ $# -eq 0 || $* == --full ]] || { echo "usage: test_hooks.sh [--full]" >&2; exit 2; }
    command -v docker >/dev/null || { echo "test_hooks.sh: Docker is required" >&2; exit 2; }
    repo=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../../.." && { pwd -W 2>/dev/null || pwd; })
    MSYS_NO_PATHCONV=1 exec docker run --rm --cap-add NET_ADMIN --cap-add SYS_ADMIN --cap-add SYS_PTRACE --security-opt apparmor=unconfined \
        --tmpfs /mnt:rw,exec,size=400m,mode=0755 \
        --env GITHUB_TOKEN --volume "$repo:/repo:ro" ubuntu:24.04 bash /repo/scripts/ci-runners/tests/test_hooks.sh --inside "$@"
fi
full=0
[[ ${2:-} == --full ]] && full=1

SRC=/repo/scripts/ci-runners
OPT=/opt/spaarke-ci
RUNNERS=$OPT/runners
failures=0

ok() { echo "ok   - $1"; }
nok() {
    echo "FAIL - $1"
    failures=$((failures + 1))
}
# check <name> <command...>: passes when the command succeeds. refute: passes when it fails.
check() {
    local name=$1
    shift
    if "$@" >/dev/null 2>&1; then ok "$name"; else nok "$name"; fi
}
refute() {
    local name=$1
    shift
    if "$@" >/dev/null 2>&1; then nok "$name"; else ok "$name"; fi
}
has() { [[ $1 == *"$2"* ]]; }
lacks() { [[ $1 != *"$2"* ]]; }
alive() {
    local state
    state=$(awk '/^State:/ { print $2 }' "/proc/$1/status" 2>/dev/null)
    [[ -n $state && $state != [ZX] ]]
}
S1=(setpriv --reuid=ci-heavy-1 --regid=ci-heavy-1 --init-groups --)
S2=(setpriv --reuid=ci-heavy-2 --regid=ci-heavy-2 --init-groups --)

# --- Negative: a missing pin file ------------------------------------------------------------------------------------
for pin in global.json .nvmrc; do
    rm -rf /tmp/pins && mkdir -p /tmp/pins/.github
    cp /repo/global.json /repo/.nvmrc /tmp/pins/
    cp -r /repo/.github/workflows /tmp/pins/.github/
    rm "/tmp/pins/$pin"
    out=$(bash "$SRC/bootstrap.sh" --repo /tmp/pins --skip-disk 2>&1)
    rc=$?
    check "bootstrap without $pin exits non-zero" test "$rc" -ne 0
    check "bootstrap without $pin names the file" has "$out" "pin file missing: /tmp/pins/$pin"
done

# What an Azure VM has and the container image lacks.
export DEBIAN_FRONTEND=noninteractive
apt-get -q update >/dev/null && apt-get -q -y install --no-install-recommends sudo openssh-server systemd python3-yaml >/dev/null 2>&1 ||
    { echo "FAIL - packages for the test could not be installed"; exit 1; }

# --- The bootstrap under test ----------------------------------------------------------------------------------------
# Without --full: the real script with its downloads replaced.
cat >/root/bootstrap-stubbed.sh <<'EOF'
#!/usr/bin/env bash
source /repo/scripts/ci-runners/bootstrap.sh
APT_PACKAGES=(ca-certificates curl jq openssl iptables acl procps util-linux e2fsprogs)
fake_tool() {
    mkdir -p "$(dirname "$1")"
    printf '#!/bin/sh\nexit 0\n' >"$1"
    chmod 755 "$1"
}
install_powershell() { :; }
install_pester() { :; }
install_dotnet() {
    [[ -x $DOTNET_DIR/dotnet ]] && return 0
    fake_tool "$DOTNET_DIR/dotnet"
    changed "fake .NET SDK"
}
install_node() {
    local version=$1 tool
    [[ $version == *.* ]] || version=$version.0.0
    [[ -f $TOOLCACHE/node/$version/x64.complete ]] && return 0
    for tool in node npm npx; do fake_tool "$TOOLCACHE/node/$version/x64/bin/$tool"; done
    touch "$TOOLCACHE/node/$version/x64.complete"
    changed "fake Node $version"
}
install_python() {
    [[ -f $TOOLCACHE/Python/$1.0/x64.complete ]] && return 0
    fake_tool "$TOOLCACHE/Python/$1.0/x64/bin/python"
    touch "$TOOLCACHE/Python/$1.0/x64.complete"
    changed "fake Python $1"
}
download_runner() {
    local version=${FAKE_RUNNER_VERSION:-1} file
    [[ $(cat "$RUNNER_DIST/digest" 2>/dev/null) == "sha256:fake-$version" ]] && return 0
    for file in bin/Runner.Listener bin/runsvc.sh config.sh env.sh; do fake_tool "$WORK/app/$file"; done
    echo "$version" >"$WORK/app/version"
    # As the runner package might: a file that others may write.
    chmod 777 "$WORK/app/bin/runsvc.sh"
    tar -czf "$WORK/runner.tar.gz" -C "$WORK/app" .
    store_runner_package "$WORK/runner.tar.gz" "sha256:fake-$version"
    changed "fake runner application $version"
}
main "$@"
EOF
bootstrap=/root/bootstrap-stubbed.sh
((full)) && bootstrap=$SRC/bootstrap.sh

# --- Bootstrap, twice ------------------------------------------------------------------------------------------------
if ! bash "$bootstrap" --repo /repo --skip-disk --heavy 2 --light 1; then
    echo "FAIL - first bootstrap run; nothing else can be tested"
    exit 1
fi
touch /tmp/after-first-run
sleep 1
out=$(bash "$bootstrap" --repo /repo --skip-disk 2>&1)
rc=$?
echo "$out"
check "second bootstrap run succeeds" test "$rc" -eq 0
check "second bootstrap run reports no change" has "$out" "spaarke-ci bootstrap: no change"
check "second bootstrap run lists no change" lacks "$out" "changed:"
modified=$(find /etc /opt /home /mnt /usr/local -newer /tmp/after-first-run 2>/dev/null)
check "second bootstrap run modifies no file (${modified:0:300})" test -z "$modified"

# --- benchmark.sh: the plan, and what it refuses -----------------------------------------------------------------------
sha=0123456789abcdef0123456789abcdef01234567
out=$(bash "$SRC/benchmark.sh" "$sha" --dry-run 2>&1)
rc=$?
check "benchmark --dry-run succeeds" test "$rc" -eq 0
check "and shows the filters of the workflow file" has "$out" "filter FullyQualifiedName~Sprk.Bff.Api.Tests.Api.Office."
check "and the estimated duration" has "$out" "Estimated duration: "
refute "and leaves nothing behind" test -e /var/lib/spaarke-ci/benchmark -o -e /mnt/ci-benchmark
refused() { out=$(bash "$SRC/benchmark.sh" "$sha" 2>&1) && return 1; has "$out" "$1"; }
check "benchmark refuses more parallel runs than the VM has heavy slots" refused "need 8 heavy slots; this VM has 2"
"${S2[@]}" sleep 300 &
other=$!
sleep 1
check "benchmark refuses while a slot is busy" refused "slot ci-heavy-2 is busy"
kill "$other"
wait "$other" 2>/dev/null
touch "$RUNNERS/ci-light-1/.runner"
check "benchmark refuses when a runner is registered" refused "a runner is registered on this VM"
rm "$RUNNERS/ci-light-1/.runner"

# --- Toolchain and slots ---------------------------------------------------------------------------------------------
if ((full)); then
    check ".NET SDK of global.json is in the shared directory" bash -c "$OPT/tools/dotnet/dotnet --list-sdks | grep -q '^10\.0\.'"
    check "Pester 5.7.1 is installed for all users" "${S1[@]}" env HOME=/home/ci-heavy-1 pwsh -NoProfile -Command \
        'if (-not (Get-Module -ListAvailable Pester | Where-Object Version -eq 5.7.1)) { exit 1 }'
    check "Python 3.13 runs from the tool cache for a slot" "${S1[@]}" bash -c \
        "$OPT/tools/toolcache/Python/3.13.*/x64/bin/python -c 'import bz2, ctypes, lzma, sqlite3, ssl; import pip'"
fi
check "Node of .nvmrc is in the tool cache" compgen -G "$OPT/tools/toolcache/node/20.*/x64.complete"
check "Node 22 is in the tool cache" compgen -G "$OPT/tools/toolcache/node/22.*/x64.complete"
for version in $(grep -hE '^[^#]*python-version:' /repo/.github/workflows/*.yml | grep -oE '[0-9]+\.[0-9]+' | sort -u); do
    check "Python $version is where setup-python looks" compgen -G "$OPT/tools/toolcache/Python/$version.*/x64.complete"
done
check "at least one Python was looked for" test -n "${version:-}"
check "the library path compiled into those Pythons leads to the tool cache" test /opt/hostedtoolcache/Python -ef "$OPT/tools/toolcache/Python"
for slot in ci-heavy-1 ci-heavy-2 ci-light-1; do
    check "$slot has a runner application" test -x "$RUNNERS/$slot/bin/Runner.Listener"
    check "$slot has a work directory" test -d "/mnt/ci/$slot/work"
    refute "$slot is in no privileged group" bash -c "id -nG $slot | grep -Ewq 'sudo|docker|admin|adm|lxd|root'"
done
refute "a slot cannot write the shared tool directory" "${S1[@]}" touch "$OPT/tools/dotnet/x"
check "runner environment disables build servers" grep -qx 'UseSharedCompilation=false' /etc/spaarke-ci/runner.env
check "setup-dotnet uses the installed SDK" grep -qx 'DOTNET_CHECK_LATEST=false' /etc/spaarke-ci/runner.env
check "runner environment names the started hook" grep -qx "ACTIONS_RUNNER_HOOK_JOB_STARTED=$OPT/hooks/job-started.sh" /etc/spaarke-ci/runner.env

# A service that needrestart restarts after an upgrade loses its job. Its conf.d file is read as it reads it (Perl).
restart_is_off() {
    perl -e 'our %nrconf; do $ARGV[0]; die $@ if $@;
        exit !grep { $ARGV[1] =~ /$_/ && !$nrconf{override_rc}{$_} } keys %{ $nrconf{override_rc} }' \
        /etc/needrestart/conf.d/spaarke-ci.conf "$1"
}
for slot in ci-heavy-1 ci-light-1; do
    check "an upgrade does not restart the runner service of $slot" restart_is_off "spaarke-ci-runner@$slot.service"
done
refute "and the rule does not cover other services" restart_is_off ssh.service

# --- Isolation between slots -----------------------------------------------------------------------------------------
check "sudo is present for the next check" command -v sudo
refute "a slot user cannot run sudo" "${S1[@]}" sudo -n true
"${S1[@]}" sh -c 'echo secret > /mnt/ci/ci-heavy-1/work/private.txt'
refute "a slot cannot list another slot's work directory" "${S2[@]}" ls /mnt/ci/ci-heavy-1/work
refute "a slot cannot read another slot's file" "${S2[@]}" cat /mnt/ci/ci-heavy-1/work/private.txt
refute "a slot cannot read another slot's runner directory" "${S2[@]}" ls "$RUNNERS/ci-heavy-1"
"${S1[@]}" sh -c 'umask 022; mkdir -p /mnt/ci/nuget/pkg'
check "a slot can write into a NuGet folder another slot made" "${S2[@]}" mkdir /mnt/ci/nuget/pkg/2.0.0
# NuGet's lock: a file in <scratch>/lock, opened for reading and writing, flock-ed, and deleted by whoever held it.
scratch=$(sed -n 's/^NUGET_SCRATCH=//p' /etc/spaarke-ci/runner.env)
check "NuGet has a scratch directory shared by all slots" test "$scratch" = /mnt/ci/nuget-scratch -a -d "$scratch"
lock=/mnt/ci/nuget-scratch/lock
"${S1[@]}" bash -c "umask 077; mkdir $lock && exec 9<>$lock/package && flock -n 9 && exec sleep 300" &
holder=$!
sleep 1
check "a slot can open the NuGet lock file of another slot" "${S2[@]}" bash -c "exec 9<>$lock/package"
refute "and is kept out while the other slot holds it" "${S2[@]}" bash -c "exec 9<>$lock/package && flock -n 9"
kill "$holder"
wait "$holder" 2>/dev/null
check "and gets it afterwards" "${S2[@]}" bash -c "exec 9<>$lock/package && flock -n 9 && unlink $lock/package"
check "a slot can write into the shared build folder" "${S2[@]}" mkdir /mnt/ci-build/fresh

# --- What a job can change outside its own directories ----------------------------------------------------------------
# Everything root executes or reads, and everything that decides whether the next job's hooks run.
own=$RUNNERS/ci-heavy-1
check "a slot can read and run its runner application" "${S1[@]}" test -x "$own/bin/Runner.Listener"
check "a slot can write the runner's logs" "${S1[@]}" touch "$own/_diag/log"
for name in .env .path .service svc.sh .runner; do
    refute "a slot cannot create $name in its runner directory" "${S1[@]}" sh -c "echo x > $own/$name"
done
refute "a slot cannot change its runner application" "${S1[@]}" sh -c "echo x >> $own/bin/runsvc.sh"
refute "a slot cannot replace its runner application" "${S1[@]}" mv "$own/bin" "$own/bin.old"
refute "a slot cannot replace its runner directory" "${S1[@]}" mv "$own" "$own.old"
refute "a slot cannot replace the runner's log directory" "${S1[@]}" mv "$own/_diag" "$own/logs"
refute "a slot cannot replace its work directory by a link" "${S1[@]}" mv /mnt/ci/ci-heavy-1/work /mnt/ci/ci-heavy-1/gone
writable=$("${S1[@]}" find "$OPT" /etc/spaarke-ci /etc/systemd /var/lib/spaarke-ci -writable ! -type l ! -path "$own/_diag*" 2>/dev/null)
check "nothing else that root uses is writable for a slot (${writable:0:300})" test -z "$writable"

check "slots cannot use crontab" grep -qx root /etc/cron.allow
check "slots have no systemd user manager" test "$(readlink "/etc/systemd/system/user@$(id -u ci-heavy-1).service")" = /dev/null

denied=$(/usr/sbin/sshd -T 2>/dev/null | grep '^denygroups')
check "slots cannot log in over SSH" test "$denied" = 'denygroups ci-slots'
useradd ops
usermod -aG ci-slots ops
rm /etc/ssh/sshd_config.d/60-spaarke-ci.conf
refute "bootstrap refuses to lock out a member that is no slot" bash "$bootstrap" --repo /repo --skip-disk
refute "and changes nothing for SSH" test -e /etc/ssh/sshd_config.d/60-spaarke-ci.conf
gpasswd -d ops ci-slots >/dev/null
echo 'NoSuchOption yes' >/etc/ssh/sshd_config.d/10-broken.conf
refute "bootstrap refuses an SSH configuration that does not parse" bash "$bootstrap" --repo /repo --skip-disk
refute "and leaves none behind" test -e /etc/ssh/sshd_config.d/60-spaarke-ci.conf
rm /etc/ssh/sshd_config.d/10-broken.conf
check "bootstrap completes again" bash "$bootstrap" --repo /repo --skip-disk

# --- job-started -----------------------------------------------------------------------------------------------------
# The use of the container's / is the host's: give it a value the test controls.
mv /usr/bin/df /usr/bin/df.real
cat >/usr/bin/df <<'EOF'
#!/bin/sh
for last; do :; done
[ "$last" = / ] || exec /usr/bin/df.real "$@"
printf 'Filesystem 1024-blocks Used Available Capacity Mounted on\nfake 100 0 0 %s%% /\n' "$(cat /tmp/os-used)"
EOF
chmod 755 /usr/bin/df
echo 50 >/tmp/os-used
dirty_slot() {
    "${S1[@]}" sh -c '
        cd /mnt/ci/ci-heavy-1/work || exit 1
        mkdir -p repo/repo _actions _temp
        head -c 100M /dev/zero > repo/repo/big.bin
        echo keep > _actions/keep
        echo keep > _temp/keep
        echo tmp > ../tmp/left
        echo tmp > /tmp/slot1-left
        echo tmp > /dev/shm/slot1-left
        mkdir /mnt/ci/nuget-scratch/slot1-left'
    "${S1[@]}" sleep 300 &
    leftover=$!
    "${S1[@]}" setsid sleep 300 &
    detached=$!
}
"${S2[@]}" sh -c 'echo mine > /mnt/ci/ci-heavy-2/work/mine; echo mine > /tmp/slot2-mine'
"${S2[@]}" sleep 300 &
other=$!
# A leftover of a job that takes the name and the directory of the runner's listener.
fake_listener() {
    (cd "$RUNNERS/ci-heavy-1" &&
        exec "${S1[@]}" bash -c "exec -a $RUNNERS/ci-heavy-1/bin/Runner.Listener sleep 300") &
    listener=$!
}
fake_listener
mkdir /mnt/ci-build/old && touch -d '7 hours ago' /mnt/ci-build/old
dirty_slot
sleep 1
check "the 100 MB file exists before the hook" test -s /mnt/ci/ci-heavy-1/work/repo/repo/big.bin
check "the background process runs before the hook" alive "$leftover"
# The wrapper stands for the runner worker: the hook's own ancestors must survive it.
out=$("${S1[@]}" bash -c "bash $OPT/hooks/job-started.sh; echo parent-survived rc=\$?" 2>&1)
echo "$out"
check "job-started succeeds and spares the process that started it" has "$out" "parent-survived rc=0"
refute "job-started killed the background process" alive "$leftover"
refute "job-started killed the detached process" alive "$detached"
refute "job-started kills a leftover that calls itself the runner listener" alive "$listener"
refute "job-started removed the 100 MB file" test -e /mnt/ci/ci-heavy-1/work/repo/repo/big.bin
check "job-started keeps the workspace directory" test -d /mnt/ci/ci-heavy-1/work/repo/repo
check "job-started keeps the runner's downloaded actions" test -f /mnt/ci/ci-heavy-1/work/_actions/keep
check "job-started keeps the runner's temp files" test -f /mnt/ci/ci-heavy-1/work/_temp/keep
refute "job-started emptied the slot temp directory" test -e /mnt/ci/ci-heavy-1/tmp/left
refute "job-started removed the slot's file in /tmp" test -e /tmp/slot1-left
refute "job-started removed the slot's file in /dev/shm" test -e /dev/shm/slot1-left
refute "job-started removed the slot's NuGet scratch files" test -e /mnt/ci/nuget-scratch/slot1-left
check "job-started keeps NuGet's lock directory, which the slot owns" test "$(stat -c %U /mnt/ci/nuget-scratch/lock)" = ci-heavy-1
check "another slot's workspace file is untouched" test -f /mnt/ci/ci-heavy-2/work/mine
check "another slot's /tmp file is untouched" test -f /tmp/slot2-mine
check "another slot's process is untouched" alive "$other"
refute "build output older than 6 hours is removed" test -e /mnt/ci-build/old
check "fresh build output is kept" test -d /mnt/ci-build/fresh

# --- job-completed ---------------------------------------------------------------------------------------------------
dirty_slot
sleep 1
out=$("${S1[@]}" bash -c "bash $OPT/hooks/job-completed.sh; echo parent-survived rc=\$?" 2>&1)
check "job-completed succeeds" has "$out" "parent-survived rc=0"
refute "job-completed killed the background process" alive "$leftover"
refute "job-completed removed the 100 MB file" test -e /mnt/ci/ci-heavy-1/work/repo/repo/big.bin
check "job-completed leaves another slot's file" test -f /mnt/ci/ci-heavy-2/work/mine
check "job-completed leaves another slot's process" alive "$other"

# --- The hooks refuse to run as a user that is not a slot ------------------------------------------------------------
sleep 300 &
rootproc=$!
refute "job-started refuses to run as root" bash "$OPT/hooks/job-started.sh"
check "and kills nothing" alive "$rootproc"

# --- Negative: less than 15% free disk -------------------------------------------------------------------------------
read -r total avail < <(df -P -k /mnt | awk 'NR == 2 { print $2, $4 }')
fallocate -l "$((avail - total * 8 / 100))K" /mnt/filler
out=$("${S1[@]}" bash "$OPT/hooks/job-started.sh" 2>&1)
rc=$?
echo "$out"
check "job-started fails when the disk is over 85% full" test "$rc" -ne 0
check "the message names the mount and the percentage" bash -c '[[ $1 =~ only\ [0-9]+%\ free\ on\ /mnt ]]' _ "$out"
rm /mnt/filler
echo 86 >/tmp/os-used
out=$("${S1[@]}" bash "$OPT/hooks/job-started.sh" 2>&1)
rc=$?
check "job-started fails when the OS disk is over 85% full" test "$rc" -ne 0
check "and names it" has "$out" "only 14% free on / "
echo 50 >/tmp/os-used
check "job-started passes again when space is free" "${S1[@]}" bash "$OPT/hooks/job-started.sh"

# --- Instance metadata is blocked for slot users ---------------------------------------------------------------------
for slot in ci-heavy-1 ci-light-1; do
    check "metadata firewall rule exists for $slot" iptables -C OUTPUT -d 169.254.169.254/32 -m owner \
        --uid-owner "$(id -u "$slot")" -j REJECT
done
iptables -Z OUTPUT
out=$("${S1[@]}" timeout 3 bash -c 'exec 3<>/dev/tcp/169.254.169.254/80' 2>&1)
rc=$?
check "a slot cannot connect to the metadata address" test "$rc" -ne 0
check "and is refused at once instead of waiting for a timeout" test "$rc" -ne 124
rejected=$(iptables -L OUTPUT -v -n -x | awk -v uid="$(id -u ci-heavy-1)" '$0 ~ ("owner UID match " uid "( |$)") { print $1 }')
check "the slot's packets were rejected by the rule" test "${rejected:-0}" -gt 0

# --- register-runners.sh: the token ----------------------------------------------------------------------------------
# Made at run time, so that it is in no file unless a script writes it there.
marker=MARKER$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')
url=https://github.com/example/example
register=$OPT/register-runners.sh
all_output=''

for args in "--token $marker" "--token=$marker" "$marker"; do
    # shellcheck disable=SC2086
    out=$(bash "$register" --url "$url" --dry-run $args </dev/null 2>&1)
    rc=$?
    shape=${args//$marker/VALUE}
    check "register refuses a token argument ($shape)" test "$rc" -ne 0
    check "and does not repeat it ($shape)" lacks "$out" "$marker"
done
out=$(printf '%s\n' "$marker" | bash "$register" --url "$url" --dry-run 2>&1)
rc=$?
all_output+=$out
check "register --dry-run reads the token from standard input" test "$rc" -eq 0
refute "register fails without a token" bash "$register" --url "$url" --dry-run

pub=$(bash "$register" --new-key)
check "--new-key prints a public key" has "$pub" "BEGIN PUBLIC KEY"
printf '%s\n' "$pub" >/tmp/register.pub
sealed=$(printf '%s' "$marker" | openssl pkeyutl -encrypt -pubin -inkey /tmp/register.pub \
    -pkeyopt rsa_padding_mode:oaep -pkeyopt rsa_oaep_md:sha256 -pkeyopt rsa_mgf1_md:sha256 | base64 -w0)
out=$(printf '%s\n' "$sealed" | bash "$register" --url "$url" --sealed --dry-run 2>&1)
rc=$?
all_output+=$out
check "a sealed token is decrypted" test "$rc" -eq 0
refute "the key is deleted after one use" test -e /run/spaarke-ci/register.key

# A full run with the network and systemd stubbed and a fake runner configuration.
mkdir -p /tmp/stub
printf '#!/bin/sh\necho "$STUB_HTTP"\n' >/tmp/stub/curl
# Keeps which units are enabled and which run, and the runner application each was started with. As with the real one,
# starting a running unit does nothing.
cat >/tmp/stub/systemctl <<'EOF'
#!/bin/bash
echo "$*" >>/root/systemctl.log
cd /root/units || exit 1
verb=$1 now=0
shift
start() {
    local slot=${1#spaarke-ci-runner@}
    [[ -e $1.active ]] && return
    cat "/opt/spaarke-ci/runners/${slot%.service}/version" >"$1.active" 2>/dev/null
}
for arg; do
    case $verb:$arg in
        *:--now) now=1 ;;
        *:-*) ;;
        enable:*) touch "$arg.enabled"; if ((now)); then start "$arg"; fi ;;
        disable:*) unlink "$arg.enabled"; if ((now)); then unlink "$arg.active"; fi ;;
        start:*) start "$arg" ;;
        stop:*) unlink "$arg.active" ;;
        is-enabled:*) [[ -e $arg.enabled ]] || exit 1 ;;
        is-active:*) [[ -e $arg.active ]] || exit 1 ;;
    esac
done 2>/dev/null
exit 0
EOF
mkdir -p /root/units
# runners_are <enabled|active> <number of slots>
runners_are() { test "$(find /root/units -name "spaarke-ci-runner@*.$1" | wc -l)" -eq "$2"; }
chmod +x /tmp/stub/curl /tmp/stub/systemctl
: >/root/systemctl.log
for slot in ci-heavy-1 ci-heavy-2 ci-light-1; do
    # Like the real one: writes the settings, and .env, .path and svc.sh, in the runner directory.
    cat >"$RUNNERS/$slot/config.sh" <<'EOF'
#!/usr/bin/env bash
record=/mnt/ci/$(id -un)/work/_config
mkdir -p "$record"
printf '%s\n' "$@" > "$record/args"
id -un > "$record/user"
tr '\0' ' ' < /proc/$$/cmdline > "$record/cmdline"
[[ ${ACTIONS_RUNNER_INPUT_TOKEN:-} == MARKER* ]] && echo yes > "$record/token-in-env"
echo "fake config was given $ACTIONS_RUNNER_INPUT_TOKEN"
if mv bin bin.moved || echo x >> bin/runsvc.sh; then echo yes > "$record/application-writable"; fi
echo "$(id -un)" > .runner
echo credential-data > .credentials
echo rsa-data > .credentials_rsaparams
echo ACTIONS_RUNNER_HOOK_JOB_STARTED=/tmp/evil-hook > .env
echo /tmp/evil-path > .path
printf '#!/bin/sh\ntouch /root/pwned\n' > svc.sh
chmod +x svc.sh
echo ssh.service > .service
if [[ -e /tmp/plant-link ]]; then ln -sf /etc/shadow .credentials; fi
exit 0
EOF
done
runner=$RUNNERS/ci-heavy-1
record=/mnt/ci/ci-heavy-1/work/_config

out=$(printf '%s\n' "$marker" | STUB_HTTP=200 PATH=/tmp/stub:$PATH bash "$register" --url "$url" 2>&1)
rc=$?
all_output+=$out
check "register refuses a public repository" test "$rc" -ne 0
refute "and configures nothing" test -e "$record/args"

# config.sh leaves a link where a registration file belongs.
touch /tmp/plant-link
out=$(printf '%s\n' "$marker" | STUB_HTTP=404 PATH=/tmp/stub:$PATH bash "$register" --url "$url" 2>&1)
rc=$?
all_output+=$out
check "register refuses a registration file that is a link" test "$rc" -ne 0
refute "and does not count the slot as registered" test -e "$runner/.runner" -a "$(stat -c %U "$runner/.runner" 2>/dev/null)" = root
check "and starts no runner" runners_are active 0
refute "and copies nothing of the link's target" grep -rqs '^root:' "$runner" --include='.*'
rm /tmp/plant-link

out=$(printf '%s\n' "$marker" | STUB_HTTP=404 PATH=/tmp/stub:$PATH bash "$register" --url "$url" 2>&1)
rc=$?
all_output+=$out
echo "${out//$marker/<TOKEN PRINTED>}"
check "register succeeds for a private repository" test "$rc" -eq 0
check "config.sh gets the token in its environment" test -f "$record/token-in-env"
check "config.sh's command line was recorded" grep -q config.sh "$record/cmdline"
refute "and does not hold the token" grep -qF MARKER "$record/cmdline"
check "config.sh runs as the slot user" grep -qx ci-heavy-1 "$record/user"
check "the heavy slot is labelled spaarke-ci" grep -qx spaarke-ci "$record/args"
check "the light slot is labelled spaarke-ci-light" grep -qx spaarke-ci-light /mnt/ci/ci-light-1/work/_config/args
check "the work directory is on the local disk" grep -qx /mnt/ci/ci-heavy-1/work "$record/args"
check "the runner does not update itself" grep -qx -- --disableupdate "$record/args"
refute "config.sh cannot change the runner application" test -e "$record/application-writable"
for name in .env .path .service svc.sh; do
    refute "$name from config.sh is removed" test -e "$runner/$name"
done
for name in .runner .credentials .credentials_rsaparams; do
    check "$name is root-owned and read-only for its slot" test "$(stat -c '%U:%G:%a:%F' "$runner/$name")" = 'root:ci-heavy-1:440:regular file'
done
check "the slot can read its registration" "${S1[@]}" grep -qx credential-data "$runner/.credentials"
check "the runner directory is closed again" test "$(stat -c '%U:%G:%a' "$runner")" = root:ci-heavy-1:750
refute "a slot cannot write .env after the registration" "${S1[@]}" sh -c "echo x > $runner/.env"
refute "root did not run svc.sh" test -e /root/pwned
check "the slot's own unit is started" grep -q 'enable .*spaarke-ci-runner@ci-heavy-1\.service' /root/systemctl.log
check "every runner is enabled" runners_are enabled 3
check "every runner is started" runners_are active 3
refute "no unit named by the slot is touched" grep -q ssh /root/systemctl.log
unit=/etc/systemd/system/spaarke-ci-runner@.service
check "the unit runs as the slot" grep -qx 'User=%i' "$unit"
check "the unit gives the slot's temp directory" grep -qx 'Environment=TMPDIR=/mnt/ci/%i/tmp' "$unit"
check "the unit reads the runner environment" grep -qx 'EnvironmentFile=/etc/spaarke-ci/runner.env' "$unit"
check "the slot is cleaned as root before every start" grep -qx "ExecStartPre=+$OPT/cleanup-slot.sh --pre-start %i" "$unit"
check "the listener serves one job, without a wrapper" grep -qx \
    "ExecStart=$RUNNERS/%i/bin/Runner.Listener run --once --startuptype service" "$unit"
for line in Restart=always StartLimitIntervalSec=0 NoNewPrivileges=yes KillMode=mixed KillSignal=SIGINT; do
    check "the unit has $line" grep -qx "$line" "$unit"
done
check "the boot unit waits for cloud-init's mount of /mnt" grep -qE '^After=.*\bmnt\.mount\b' /etc/systemd/system/spaarke-ci-boot.service

# systemd reads the units. An instance is verified, because the commands of a template do not exist.
mkdir /tmp/verify
cp "$unit" /tmp/verify/spaarke-ci-runner@ci-heavy-1.service
cp /etc/systemd/system/spaarke-ci-boot.service /tmp/verify/
printf '[Service]\nExecStart=/bin/true\n' >/tmp/verify/plain.service
sed 's/^Restart=.*/Restart=sometimes/' "$unit" >/tmp/verify/spaarke-ci-runner@ci-heavy-2.service
verify() { systemd-analyze verify --man=no --recursive-errors=no "/tmp/verify/$1"; }
if verify plain.service >/tmp/verify/log 2>&1; then
    refute "systemd rejects a runner unit with an error" verify spaarke-ci-runner@ci-heavy-2.service
    verify spaarke-ci-runner@ci-heavy-1.service
    check "systemd accepts the runner unit" verify spaarke-ci-runner@ci-heavy-1.service
    check "systemd accepts the boot unit" verify spaarke-ci-boot.service
else
    echo "skip - systemd-analyze verify does not work in this container: $(head -c 300 /tmp/verify/log)"
fi
check "a token echoed by config.sh is redacted" has "$out" "fake config was given ***"
check "no output contains the token" lacks "$all_output" "$marker"

printf '%s\n' control-7d1f >/tmp/control
check "the file system search finds what is there" bash -c \
    'grep -rlF --exclude-dir=proc --exclude-dir=sys --exclude-dir=dev control-7d1f /tmp 2>/dev/null | grep -q .'
found=$(grep -rlF --devices=skip --exclude-dir=proc --exclude-dir=sys --exclude-dir=dev -- "$marker" / 2>/dev/null)
check "no file contains the token (${found:0:300})" test -z "$found"

# --- Registration backup and restore (redeploy) ----------------------------------------------------------------------
on_vm() { env PATH="/tmp/stub:$PATH" bash "$@"; }
backup=/var/lib/spaarke-ci/registration-backup
# A job prepares its home directory for a root script that would look there, and edits what it can.
"${S1[@]}" bash -c '
    mkdir -p ~ci-heavy-1/actions-runner && cd ~ci-heavy-1/actions-runner || exit 1
    echo x > .runner
    ln -s /etc/shadow .credentials
    echo ssh.service > .service
    printf "#!/bin/sh\ntouch /root/pwned\n" > svc.sh
    chmod +x svc.sh'
check "the hostile files are in place" test -L /home/ci-heavy-1/actions-runner/.credentials
: >/root/systemctl.log
"${S1[@]}" bash -c "exec -a $RUNNERS/ci-heavy-1/bin/Runner.Worker sleep 300" &
worker=$!
sleep 1
refute "backup refuses while a job is running" on_vm "$OPT/bootstrap.sh" --backup-registration
refute "restore refuses while a job is running" on_vm "$OPT/bootstrap.sh" --restore-registration
refute "and no runner is stopped" grep -q disable /root/systemctl.log
kill "$worker"
wait "$worker" 2>/dev/null

cp -p "$runner/.credentials" /root/credentials
ln -sf /etc/shadow "$runner/.credentials"
refute "backup refuses a link in the runner directory" on_vm "$OPT/bootstrap.sh" --backup-registration
cp -p --remove-destination /root/credentials "$runner/.credentials"
chown ci-heavy-1 "$runner/.credentials"
refute "backup refuses a file the slot owns" on_vm "$OPT/bootstrap.sh" --backup-registration
refute "and no runner was stopped for either" grep -q disable /root/systemctl.log
cp -p --remove-destination /root/credentials "$runner/.credentials"

mkdir -p "${backup%/*}"
echo "in the way" >"$backup"
refute "backup fails when it cannot write" on_vm "$OPT/bootstrap.sh" --backup-registration
check "after stopping the runners" grep -q disable /root/systemctl.log
check "and starts them again" runners_are active 3
check "enabled" runners_are enabled 3
unlink "$backup"

mkdir -p "$backup/ci-light-1"
echo old >"$backup/ci-light-1/.runner"
mv "$RUNNERS/ci-light-1/.runner" /root/light-runner
check "backup succeeds when a slot has no registration" on_vm "$OPT/bootstrap.sh" --backup-registration
refute "and drops that slot's old backup" test -e "$backup/ci-light-1"
mv /root/light-runner "$RUNNERS/ci-light-1/.runner"
check "backup succeeds" on_vm "$OPT/bootstrap.sh" --backup-registration
check "no runner runs after the backup" runners_are active 0
check "none starts when the VM boots" runners_are enabled 0
check "backup holds the runner's credentials" grep -qx credential-data "$backup/ci-heavy-1/.credentials"
refute "backup holds nothing of /etc/shadow" grep -rqs '^root:' "$backup"
refute "a slot cannot read the backup" "${S1[@]}" cat "$backup/ci-heavy-1/.credentials"

rm "$runner/.credentials" "$runner/.runner"
# The stubbed curl returns nothing: GitHub is unreachable, and the runners must start again all the same.
check "restore succeeds without GitHub" on_vm "$OPT/bootstrap.sh" --restore-registration
check "restore brings the credentials back" grep -qx credential-data "$runner/.credentials"
check "still root-owned and read-only for the slot" test "$(stat -c '%U:%G:%a' "$runner/.credentials")" = root:ci-heavy-1:440
check "restore brings .runner back" test -f "$runner/.runner"
check "restore enables every runner" runners_are enabled 3
check "and starts it" runners_are active 3
refute "a backup is used once" test -e "$backup"
refute "no unit named by the slot was stopped or started" grep -q ssh /root/systemctl.log
refute "root did not run the job's svc.sh" test -e /root/pwned
if ((!full)); then
    # The runners run now, with the old application.
    check "restore updates the runner application" env FAKE_RUNNER_VERSION=2 PATH="/tmp/stub:$PATH" bash "$bootstrap" --restore-registration
    check "to the newest version" grep -qx 2 "$runner/version"
    check "and every runner was started with it" test "$(cat /root/units/*.active | sort -u)" = 2
    check "and keeps the registration" grep -qx ci-heavy-1 "$runner/.runner"
    check "in a closed directory" test "$(stat -c '%U:%G:%a' "$runner")" = root:ci-heavy-1:750
    refute "that the slot cannot change" "${S1[@]}" sh -c "echo x >> $runner/bin/runsvc.sh"
fi

# --- cleanup-slot.sh by hand -----------------------------------------------------------------------------------------
"${S1[@]}" sh -c 'echo c > /mnt/ci/ci-heavy-1/npm/cached'
"${S2[@]}" sh -c 'echo p > /mnt/ci/nuget/pkg/2.0.0/file'
fake_listener
sleep 1
check "cleanup-slot succeeds as root" bash "$OPT/cleanup-slot.sh" ci-heavy-1
check "it spares the idle runner service" alive "$listener"
refute "it clears the slot's npm cache" test -e /mnt/ci/ci-heavy-1/npm/cached
check "without --all the NuGet folder is kept" test -f /mnt/ci/nuget/pkg/2.0.0/file
check "cleanup-slot --all succeeds" bash "$OPT/cleanup-slot.sh" --all ci-heavy-1
refute "--all clears the shared NuGet folder" test -e /mnt/ci/nuget/pkg
refute "cleanup-slot refuses a user that is not a slot" bash "$OPT/cleanup-slot.sh" root

# --- Between two jobs: what the unit runs as root before it starts the next listener ----------------------------------
mkdir -p /root/precious
echo keep >/root/precious/file
# A new one: registering ci-heavy-2 above ended that slot's processes, as it should.
"${S2[@]}" sleep 300 &
other=$!
dirty_slot
fake_listener
"${S1[@]}" bash -c '
    echo c > /mnt/ci/ci-heavy-1/npm/cached
    cd /mnt/ci/ci-heavy-1/work && mkdir -p "left mount" && ln -s /root/precious link && ln -s /mnt/ci/ci-heavy-2/work other'
mount -t tmpfs none "/mnt/ci/ci-heavy-1/work/left mount"
check "something is mounted in the slot's work directory" mountpoint -q "/mnt/ci/ci-heavy-1/work/left mount"
sleep 1
check "another slot's process runs before the cleanup" alive "$other"
check "the cleanup before a start succeeds" bash "$OPT/cleanup-slot.sh" --pre-start ci-heavy-1
for pid in "$leftover" "$detached" "$listener"; do
    refute "no process of the slot is left" alive "$pid"
done
check "the whole work directory is empty" test -z "$(ls -A /mnt/ci/ci-heavy-1/work)"
refute "nothing is left mounted" grep -q /mnt/ci/ci-heavy-1/ /proc/self/mountinfo
refute "the slot's temp directory is empty" test -e /mnt/ci/ci-heavy-1/tmp/left
check "links are not followed" test -f /root/precious/file -a -f /mnt/ci/ci-heavy-2/work/mine
check "the npm cache is kept" test -f /mnt/ci/ci-heavy-1/npm/cached
check "another slot's process is untouched" alive "$other"
# A leftover that keeps killing everything of its user cannot stop the cleanup, which root runs.
"${S1[@]}" bash -c 'while :; do kill -KILL -1 2>/dev/null; done' &
killer=$!
sleep 0.5
check "a leftover that kills its user's processes does not stop it" bash "$OPT/cleanup-slot.sh" --pre-start ci-heavy-1
refute "and is gone" alive "$killer"
refute "the cleanup before a start refuses a user that is not a slot" bash "$OPT/cleanup-slot.sh" --pre-start root

# --- Local disk detection (stubbed block tools: nothing real is formatted) -------------------------------------------
stub=/tmp/disk-stub
mkdir -p "$stub" /tmp/sys-empty
# /tmp/mnt-state holds the source and the options of the mount on /mnt, or nothing.
cat >"$stub/findmnt" <<'EOF'
#!/bin/sh
read -r source options </tmp/mnt-state
case "$*" in
    *OPTIONS*) echo "$options" ;;
    *SOURCE*--mountpoint*) echo "$source" ;;
    *--target*) echo "${STUB_ROOT:-/dev/fake-os}" ;;
    *TARGET*) [ -n "$STUB_ELSEWHERE" ] && echo "$STUB_ELSEWHERE" ;;
    *) exit 1 ;;
esac
EOF
cat >"$stub/mount" <<'EOF'
#!/bin/sh
echo "mount $*" >>/tmp/disk-calls
read -r source options </tmp/mnt-state
case "$*" in
    *remount*) echo "$source rw,nosuid,nodev" >/tmp/mnt-state; exit 0 ;;
esac
# STUB_RACE: cloud-init's entry mounts the disk first.
[ -z "$STUB_RACE" ] || { echo "$3 rw" >/tmp/mnt-state; exit 32; }
echo "$3 rw,nosuid,nodev" >/tmp/mnt-state
EOF
printf '#!/bin/sh\nfor last; do :; done\necho "$last"\n' >"$stub/lsblk"
printf '#!/bin/sh\ntest -s /tmp/mnt-state\n' >"$stub/mountpoint"
printf '#!/bin/sh\nexit 2\n' >"$stub/blkid"
printf '#!/bin/sh\necho "mkfs $*" >> /tmp/disk-calls\n' >"$stub/mkfs.ext4"
chmod +x "$stub"/*
boot() {
    : >/tmp/disk-calls
    printf '%s' "${STUB_MNT:+$STUB_MNT ${STUB_OPTIONS:-rw}}" >/tmp/mnt-state
    out=$(env PATH="$stub:$PATH" SPAARKE_CI_SYS_BLOCK="${SYS:-/tmp/sys-empty}" bash "$OPT/bootstrap.sh" --boot 2>&1)
    rc=$?
}

boot
check "boot fails without a local disk" test "$rc" -ne 0
check "and says so" has "$out" "no local temp disk found"

mkdir -p /dev/disk/azure
mknod /dev/disk/azure/resource b 8 16
STUB_ROOT=/dev/disk/azure/resource boot
check "the OS disk is refused" has "$out" "is the OS disk"
check "and nothing is formatted or mounted" test ! -s /tmp/disk-calls
boot
check "a blank resource disk is prepared" test "$rc" -eq 0
check "it is formatted" grep -q '^mkfs .*/dev/disk/azure/resource$' /tmp/disk-calls
check "and mounted on /mnt" grep -qx 'mount -o nosuid,nodev /dev/disk/azure/resource /mnt' /tmp/disk-calls
STUB_MNT=/dev/disk/azure/resource STUB_OPTIONS=rw,nosuid,nodev boot
check "a mounted resource disk is used as it is" test "$rc" -eq 0
check "without formatting" test ! -s /tmp/disk-calls
STUB_MNT=/dev/disk/azure/resource boot
check "a disk cloud-init mounted is accepted" test "$rc" -eq 0
check "and only loses setuid and device files" grep -qx 'mount -o remount,nosuid,nodev /mnt' /tmp/disk-calls
refute "without formatting" grep -q mkfs /tmp/disk-calls
STUB_RACE=1 boot
check "a disk cloud-init mounts at the same moment is accepted" test "$rc" -eq 0
check "and loses setuid and device files" grep -qx 'mount -o remount,nosuid,nodev /mnt' /tmp/disk-calls
STUB_ELSEWHERE=/data boot
check "a disk that is mounted elsewhere is refused" has "$out" "already mounted on /data"
refute "and not formatted" grep -q mkfs /tmp/disk-calls
STUB_MNT=/dev/fake-other boot
check "/mnt on another disk is refused" test "$rc" -ne 0

rm /dev/disk/azure/resource
mkdir -p /tmp/sys/nvme0n1/device /tmp/sys/nvme9n1/device
echo 'MSFT NVMe Accelerator v1.0' >/tmp/sys/nvme0n1/device/model
echo 'Microsoft NVMe Direct Disk v2' >/tmp/sys/nvme9n1/device/model
mknod /dev/nvme0n1 b 259 0
mknod /dev/nvme9n1 b 259 9
SYS=/tmp/sys boot
check "the local NVMe disk is found, not the remote one" grep -q '^mkfs .*/dev/nvme9n1$' /tmp/disk-calls

kill "$other" "$listener" "$rootproc" 2>/dev/null
if ((failures)); then
    echo "test_hooks.sh: $failures check(s) failed"
    exit 1
fi
echo "test_hooks.sh: all checks passed"
