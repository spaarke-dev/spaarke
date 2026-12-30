#!/usr/bin/env bash
# Register every runner slot of this VM at repository level and start it as a systemd service running as the slot user
# (ci-self-hosting-r1 FR-13, NFR-04). An owner step: run it only after the repository is private.
#
#   register-runners.sh --url https://github.com/<owner>/<repo> [--dry-run]     token on standard input
#   register-runners.sh --new-key                                               print a one-use public key
#   register-runners.sh --url ... --sealed [--dry-run]                          encrypted token on standard input
#
# The registration token is read from standard input only. It is never an argument, never written to a file and never
# printed; config.sh receives it in ACTIONS_RUNNER_INPUT_TOKEN, which exists only for that process (the runner reads,
# masks and clears it). `az vm run-command` stores and echoes what it is given, so from outside the VM use
# Register-CiRunners.ps1: it sends the token encrypted with the --new-key key, whose private half lives in /run (memory)
# and is deleted after one use.
set +x
unset BASH_XTRACEFD ACTIONS_RUNNER_INPUT_TOKEN
# shellcheck source=bootstrap.sh
source "$(dirname -- "${BASH_SOURCE[0]}")/bootstrap.sh"
set -euo pipefail

KEY_DIR=/run/spaarke-ci
KEY=$KEY_DIR/register.key
OAEP=(-pkeyopt rsa_padding_mode:oaep -pkeyopt rsa_oaep_md:sha256 -pkeyopt rsa_mgf1_md:sha256)

new_key() {
    ((EUID == 0)) || die "run as root"
    install -d -m 700 "$KEY_DIR"
    (
        umask 077
        openssl genrsa -out "$KEY" 3072 2>/dev/null
    )
    openssl rsa -in "$KEY" -pubout 2>/dev/null
}

require_private_repository() {
    local slug=$1 code
    code=$(curl -sS -o /dev/null -w '%{http_code}' --max-time 20 "https://api.github.com/repos/$slug") || code=000
    case $code in
        404) ;;
        200) die "repository $slug is public: a self-hosted runner never serves a public repository. Nothing registered." ;;
        *) die "cannot confirm that $slug is private (HTTP $code). Nothing registered." ;;
    esac
}

start_service() {
    systemctl daemon-reload
    # --now starts a stopped service and leaves a running one (and its job) alone.
    systemctl enable --quiet --now "spaarke-ci-runner@$1.service"
}

is_registered() {
    [[ -f $RUNNERS/$1/.runner && ! -L $RUNNERS/$1/.runner && $(stat -c %u "$RUNNERS/$1/.runner") == 0 ]]
}

kill_slot() {
    local attempt
    for attempt in {1..25}; do
        pgrep -U "$1" >/dev/null || return 0
        pkill -KILL -U "$1" || true
        sleep 0.2
    done
    die "processes of $1 survived $attempt kill attempts"
}

# Removes what the slot user wrote at the top of its runner directory (.env, .path, svc.sh, ...), except the logs.
discard_slot_files() {
    find -P "$RUNNERS/$1" -mindepth 1 -maxdepth 1 ! -user root ! -name _diag -exec rm -rf -- {} +
}

# Replaces the registration files config.sh wrote as the slot user by root-owned copies the slot can only read. They are
# read as the slot user, so a link in their place gives nothing the slot could not read itself.
adopt_registration() {
    local slot=$1 dir=$RUNNERS/$1 file copy
    # .runner last: a root-owned .runner means the slot is registered.
    for file in .credentials .credentials_rsaparams .runner; do
        [[ -f $dir/$file && ! -L $dir/$file ]] || die "config.sh left no regular file $dir/$file"
        copy=$(mktemp "$dir/.adopt.XXXXXX")
        setpriv --reuid="$slot" --regid="$slot" --init-groups -- head -c 65536 -- "$dir/$file" | cat >"$copy"
        chown "root:$slot" "$copy"
        chmod 440 "$copy"
        mv -fT "$copy" "$dir/$file"
    done
}

# config.sh writes in the runner directory, so the slot user may add files there while it runs; the sticky bit keeps the
# root-owned application out of its reach. No job of the slot runs then: the slot is not registered yet.
# The token travels in the shell variable and in config.sh's environment only. Output is redacted as a second guard.
configure_slot() {
    local slot=$1 url=$2 token=$3 label=spaarke-ci dir=$RUNNERS/$1 name line rc=0
    [[ $slot == ci-light-* ]] && label=spaarke-ci-light
    name=$(hostname)-$slot
    kill_slot "$slot"
    discard_slot_files "$slot"
    chmod 1770 "$dir"
    (
        cd "$dir"
        export HOME="/home/$slot" USER="$slot" LOGNAME="$slot" PATH="$SERVICE_PATH"
        export ACTIONS_RUNNER_INPUT_TOKEN="$token"
        # --disableupdate: the runner cannot write its own directory; bootstrap.sh updates it.
        exec setpriv --reuid="$slot" --regid="$slot" --init-groups -- ./config.sh --unattended --replace \
            --disableupdate --url "$url" --name "$name" --labels "$label" --work "/mnt/ci/$slot/work"
    ) </dev/null 2>&1 | while IFS= read -r line || [[ -n $line ]]; do
        printf '%s\n' "${line//"$token"/***}"
    done || rc=$?
    chmod 0750 "$dir"
    kill_slot "$slot"
    if ((rc == 0)); then
        adopt_registration "$slot"
    fi
    discard_slot_files "$slot"
    ((rc == 0)) || die "config.sh failed for $slot"
}

register_main() {
    local url='' dry_run=0 sealed=0 new=0 input='' token='' slot slug
    while (($#)); do
        case $1 in
            --url) url=${2:?--url needs a value}; shift ;;
            --dry-run) dry_run=1 ;;
            --sealed) sealed=1 ;;
            --new-key) new=1 ;;
            *)
                # The argument is deliberately not repeated: it may be the token.
                echo "register-runners.sh: unexpected argument. The registration token is read from standard input only," \
                    "never from an argument. If you passed a token, treat it as exposed (it expires after one hour)." >&2
                return 2
                ;;
        esac
        shift
    done
    if ((new)); then
        new_key
        return 0
    fi
    [[ $url =~ ^https://github\.com/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$ ]] ||
        die "--url must be a repository: https://github.com/<owner>/<repo>"
    slug=${url#https://github.com/}
    load_config

    if [[ -t 0 ]]; then
        read -rsp 'Registration token (input hidden): ' input
        echo >&2
    else
        IFS= read -r input || true
    fi
    input=${input%$'\r'}
    [[ -n $input ]] || die "no token on standard input"

    if ((sealed)); then
        [[ -f $KEY ]] || die "no key: run --new-key first (a key works once, and is lost on reboot)"
        token=$(printf '%s' "$input" | base64 -d 2>/dev/null |
            openssl pkeyutl -decrypt -inkey "$KEY" "${OAEP[@]}" 2>/dev/null) || token=''
        rm -f "$KEY"
        [[ -n $token ]] || die "the sealed token could not be decrypted with this VM's key"
    else
        token=$input
    fi
    [[ $token =~ ^[^[:space:]]+$ ]] || die "the token contains white space"

    if ((dry_run)); then
        for slot in "${SLOTS[@]}"; do
            echo "dry run: would register $slot at $url"
        done
        echo "dry run: a token was read; nothing was contacted or changed"
        return 0
    fi

    ((EUID == 0)) || die "run as root"
    umask 022
    for slot in "${SLOTS[@]}"; do
        [[ -x $RUNNERS/$slot/config.sh ]] || die "no runner application for $slot: run bootstrap.sh first"
    done
    require_private_repository "$slug"
    for slot in "${SLOTS[@]}"; do
        if is_registered "$slot"; then
            echo "$slot is already registered"
        else
            configure_slot "$slot" "$url" "$token"
        fi
        start_service "$slot"
    done
    echo "spaarke-ci: ${#SLOTS[@]} runner(s) registered and started"
}

register_main "$@"
