#!/usr/bin/env bash
# Turn a fresh Ubuntu 24.04 VM into a CI runner host (ci-self-hosting-r1 FR-13, FR-14; design sections 2.3 to 2.5).
# Run as root. Idempotent: a second run changes nothing. It registers no runner (see register-runners.sh).
#
#   bootstrap.sh [--repo DIR] [--heavy N] [--light M] [--docker-slots "ci-heavy-1 ..."] [--skip-disk]
#   bootstrap.sh --boot                              local disk, slot directories, metadata firewall (every boot)
#   bootstrap.sh --backup-registration [--force]     before a redeploy: stop and disable the runners, copy their registration
#   bootstrap.sh --restore-registration [--force]    after a redeploy: put it back, update, enable and start the runners
#
# A CI job runs as its slot user and may write anything that user can write. Root therefore never executes, sources,
# copies or follows a file a slot can write: the runner application, its settings and the systemd units are root-owned,
# and a directory of a slot is only ever created in a root-owned parent, where the slot cannot swap it for a link.
#
# Tool versions come from the repository's pins under --repo: global.json, .nvmrc and the `Install-Module Pester`,
# `node-version:` and `python-version:` lines of .github/workflows. cloud-init writes a copy of those into ./pins next to this script.
# --skip-disk is for the container test only: it leaves /mnt as it is.
set -euo pipefail

SCRIPT_DIR=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
INSTALL_DIR=/opt/spaarke-ci
DOTNET_DIR=$INSTALL_DIR/tools/dotnet
TOOLCACHE=$INSTALL_DIR/tools/toolcache
# Where hosted runners keep the tool cache. The Python builds have this path compiled in as their library path.
HOSTED_TOOLCACHE=/opt/hostedtoolcache
CONFIG=/etc/spaarke-ci/slots.env
RUNNER_ENV=/etc/spaarke-ci/runner.env
# One runner application per slot. Root-owned: a job that could write here could add a .env (which overrides the hook
# variables when the runner starts), a .path, or replace the runner itself, and so run later jobs without the hooks.
RUNNERS=$INSTALL_DIR/runners
RUNNER_DIST=$INSTALL_DIR/runner-dist
SERVICE_PATH=$DOTNET_DIR:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin
BACKUP_DIR=/var/lib/spaarke-ci/registration-backup
SYS_BLOCK=${SPAARKE_CI_SYS_BLOCK:-/sys/block}
IMDS=169.254.169.254/32
REGISTRATION_FILES=(.runner .credentials .credentials_rsaparams)

APT_PACKAGES=(
    ca-certificates curl wget git git-lfs gh jq zstd zip unzip xz-utils build-essential shellcheck
    docker.io python3 python3-pip python3-venv python-is-python3
    openssl iptables acl procps util-linux e2fsprogs unattended-upgrades
    libicu74 libssl3t64 zlib1g libkrb5-3 liblttng-ust1t64
)

CHANGES=0
RUNNERS_STOPPED=0
ARG_HEAVY='' ARG_LIGHT='' ARG_DOCKER=''
SLOTS=()

die() {
    echo "spaarke-ci: $*" >&2
    exit 1
}

changed() {
    CHANGES=$((CHANGES + 1))
    echo "changed: $*"
}

# ---------------------------------------------------------------------------
# Slot configuration: arguments, else environment, else /etc/spaarke-ci/slots.env, else 6 heavy and 8 light.
# ---------------------------------------------------------------------------
load_config() {
    local key value file_heavy='' file_light='' file_docker='' i
    if [[ -f $CONFIG ]]; then
        while IFS='=' read -r key value; do
            value=${value%\"}
            value=${value#\"}
            case $key in
                HEAVY_SLOTS) file_heavy=$value ;;
                LIGHT_SLOTS) file_light=$value ;;
                DOCKER_SLOTS) file_docker=$value ;;
            esac
        done <"$CONFIG"
    fi
    HEAVY_SLOTS=${ARG_HEAVY:-${HEAVY_SLOTS:-${file_heavy:-6}}}
    LIGHT_SLOTS=${ARG_LIGHT:-${LIGHT_SLOTS:-${file_light:-8}}}
    DOCKER_SLOTS=${ARG_DOCKER:-${DOCKER_SLOTS:-$file_docker}}
    [[ $HEAVY_SLOTS =~ ^[0-9]{1,2}$ && $LIGHT_SLOTS =~ ^[0-9]{1,2}$ ]] || die "slot counts must be numbers from 0 to 99"

    SLOTS=()
    for ((i = 1; i <= 10#$HEAVY_SLOTS; i++)); do SLOTS+=("ci-heavy-$i"); done
    for ((i = 1; i <= 10#$LIGHT_SLOTS; i++)); do SLOTS+=("ci-light-$i"); done
    ((${#SLOTS[@]})) || die "at least one slot is needed"
}

# ---------------------------------------------------------------------------
# Small idempotent helpers
# ---------------------------------------------------------------------------

# put_file <path> <mode>, content on standard input.
put_file() {
    local dst=$1 mode=$2 tmp
    tmp=$(mktemp)
    cat >"$tmp"
    if ! cmp -s "$tmp" "$dst"; then
        install -D -m "$mode" "$tmp" "$dst"
        changed "$dst"
    fi
    rm -f "$tmp"
}

# The parent must be root-owned: in a directory of a slot, the slot could swap the path for a link before the chown.
ensure_dir() {
    local path=$1 owner=$2 group=$3 mode=$4
    if [[ -L $path ]]; then
        rm -f -- "$path"
    fi
    if [[ -d $path && $(stat -c '%U:%G:%a' "$path") == "$owner:$group:$mode" ]]; then
        return 0
    fi
    mkdir -p "$path"
    chown "$owner:$group" "$path"
    chmod "$mode" "$path"
    changed "directory $path"
}

# A directory every slot can write into, whichever slot created the sub-directory.
ensure_shared_dir() {
    ensure_dir "$1" root ci-slots 2775
    if ! getfacl -cp "$1" | grep -qx 'default:group:ci-slots:rwx'; then
        setfacl -d -m 'g::rwx,g:ci-slots:rwx,o::rx' "$1"
        changed "default ACL $1"
    fi
}

ensure_link() {
    if [[ $(readlink "$2" 2>/dev/null || true) != "$1" ]]; then
        ln -sfn "$1" "$2"
        changed "link $2"
    fi
}

version_le() {
    [[ $(printf '%s\n%s\n' "$1" "$2" | sort -V | head -n 1) == "$1" ]]
}

# ---------------------------------------------------------------------------
# Toolchain
# ---------------------------------------------------------------------------
check_pins() {
    local repo=$1
    [[ -f $repo/global.json ]] || die "pin file missing: $repo/global.json"
    [[ -f $repo/.nvmrc ]] || die "pin file missing: $repo/.nvmrc"
    grep -qhE '^[^#]*Install-Module[[:space:]]+Pester\b' "$repo"/.github/workflows/*.yml 2>/dev/null ||
        die "pin missing: no 'Install-Module Pester' line in $repo/.github/workflows/*.yml"
}

install_packages() {
    local package
    local -a missing=()
    for package in "${APT_PACKAGES[@]}"; do
        dpkg-query -W -f='${Status}' "$package" 2>/dev/null | grep -q 'install ok installed' || missing+=("$package")
    done
    ((${#missing[@]})) || return 0
    apt-get -q -o DPkg::Lock::Timeout=600 update
    apt-get -q -y -o DPkg::Lock::Timeout=600 install --no-install-recommends "${missing[@]}"
    changed "packages ${missing[*]}"
}

install_powershell() {
    local version_id
    command -v pwsh >/dev/null && return 0
    version_id=$(. /etc/os-release && echo "$VERSION_ID")
    curl -fsSL --retry 3 "https://packages.microsoft.com/config/ubuntu/$version_id/packages-microsoft-prod.deb" -o "$WORK/ms.deb"
    dpkg -i "$WORK/ms.deb"
    apt-get -q -o DPkg::Lock::Timeout=600 update
    apt-get -q -y -o DPkg::Lock::Timeout=600 install powershell
    changed "PowerShell"
}

# The SDK of global.json: with a latest* roll-forward, the newest SDK of its major.minor channel.
install_dotnet() {
    local version roll channel sdk
    local -a selector
    version=$(jq -er '.sdk.version' "$1/global.json")
    roll=$(jq -r '.sdk.rollForward // "latestPatch"' "$1/global.json")
    [[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "global.json: unexpected SDK version '$version'"
    channel=${version%.*}
    if [[ $roll == latest* ]]; then
        selector=(--channel "$channel")
    else
        selector=(--version "$version")
    fi
    if [[ -x $DOTNET_DIR/dotnet ]]; then
        while read -r sdk _; do
            if [[ $sdk == "$version" ]]; then return 0; fi
            if [[ $roll == latest* && ${sdk%.*} == "$channel" && ${sdk##*.} =~ ^[0-9]+$ ]] &&
                ((10#${sdk##*.} >= 10#${version##*.})); then return 0; fi
        done < <("$DOTNET_DIR/dotnet" --list-sdks)
    fi
    curl -fsSL --retry 3 https://dot.net/v1/dotnet-install.sh -o "$WORK/dotnet-install.sh"
    bash "$WORK/dotnet-install.sh" --install-dir "$DOTNET_DIR" --no-path "${selector[@]}"
    changed ".NET SDK ${selector[*]}"
}

# .nvmrc plus every literal node-version the workflows ask for.
node_specs() {
    local repo=$1 nvmrc
    nvmrc=$(tr -d ' \r\n' <"$repo/.nvmrc")
    nvmrc=${nvmrc#v}
    [[ $nvmrc =~ ^[0-9]+(\.[0-9]+\.[0-9]+)?$ ]] || die ".nvmrc: expected a major or a full version, got '$nvmrc'"
    {
        echo "$nvmrc"
        sed -nE "s/^[^#]*node-version:[[:space:]]*['\"]?([0-9]+)(\.x)?['\"]?[[:space:]]*\r?$/\1/p" "$repo"/.github/workflows/*.yml
    } | sort -uV
}

# Installs into the layout actions/setup-node looks for: node/<version>/x64 with an x64.complete marker.
install_node() {
    local spec=$1 base sums sha file version pattern
    if [[ $spec == *.* ]]; then
        base=https://nodejs.org/dist/v$spec
        pattern=$TOOLCACHE/node/$spec/x64.complete
    else
        base=https://nodejs.org/dist/latest-v$spec.x
        pattern="$TOOLCACHE/node/$spec.*/x64.complete"
    fi
    compgen -G "$pattern" >/dev/null && return 0
    sums=$(curl -fsSL --retry 3 "$base/SHASUMS256.txt")
    read -r sha file < <(grep -E ' node-v[0-9.]+-linux-x64\.tar\.xz$' <<<"$sums")
    version=${file#node-v}
    version=${version%-linux-x64.tar.xz}
    curl -fsSL --retry 3 "$base/$file" -o "$WORK/$file"
    echo "$sha  $WORK/$file" | sha256sum -c --quiet -
    mkdir -p "$TOOLCACHE/node/$version/x64"
    tar -xJf "$WORK/$file" -C "$TOOLCACHE/node/$version/x64" --strip-components=1 --no-same-owner
    touch "$TOOLCACHE/node/$version/x64.complete"
    changed "Node $version"
}

install_nodes() {
    local repo=$1 spec default bin tool specs
    specs=$(node_specs "$repo")
    for spec in $specs; do
        install_node "$spec"
    done
    default=$(tr -d ' \r\n' <"$repo/.nvmrc")
    default=${default#v}
    bin=$(compgen -G "$TOOLCACHE/node/$default*/x64/bin" | sort -V | tail -n 1)
    for tool in node npm npx; do
        ensure_link "$bin/$tool" "/usr/local/bin/$tool"
    done
}

# Every literal python-version the workflows ask for, as major.minor.
python_specs() {
    sed -nE "s/^[^#]*python-version:[[:space:]]*['\"]?([0-9]+\.[0-9]+)(\.x)?['\"]?[[:space:]]*\r?$/\1/p" "$1"/.github/workflows/*.yml |
        sort -uV
}

# The build actions/setup-python would download. Its own setup.sh installs it where the action looks:
# Python/<version>/x64 with an x64.complete marker.
install_python() {
    local spec=$1 os_version url file tag digest
    compgen -G "$TOOLCACHE/Python/$spec.*/x64.complete" >/dev/null && return 0
    os_version=$(. /etc/os-release && echo "$VERSION_ID")
    url=$(curl -fsSL --retry 3 https://raw.githubusercontent.com/actions/python-versions/main/versions-manifest.json |
        jq -er --arg spec "$spec." --arg os "$os_version" '[.[] | select(.stable and (.version | startswith($spec))) | .files[]
            | select(.platform == "linux" and .platform_version == $os and .arch == "x64") | .download_url][0]')
    file=${url##*/}
    tag=${url%/*}
    tag=${tag##*/}
    digest=$(github_get "https://api.github.com/repos/actions/python-versions/releases/tags/$tag" |
        jq -er --arg file "$file" '.assets[] | select(.name == $file) | .digest')
    curl -fsSL --retry 3 "$url" -o "$WORK/$file"
    echo "${digest#sha256:}  $WORK/$file" | sha256sum -c --quiet -
    mkdir "$WORK/python-$spec"
    tar -xzf "$WORK/$file" -C "$WORK/python-$spec" --no-same-owner
    (cd "$WORK/python-$spec" && env -u AGENT_TOOLSDIRECTORY RUNNER_TOOL_CACHE="$TOOLCACHE" bash ./setup.sh)
    compgen -G "$TOOLCACHE/Python/$spec.*/x64.complete" >/dev/null || die "Python $spec did not reach the tool cache"
    changed "Python $spec"
}

install_pythons() {
    local spec specs
    [[ -L $HOSTED_TOOLCACHE || ! -e $HOSTED_TOOLCACHE ]] || die "$HOSTED_TOOLCACHE exists and is not a link"
    ensure_link "$TOOLCACHE" "$HOSTED_TOOLCACHE"
    specs=$(python_specs "$1")
    for spec in $specs; do
        install_python "$spec"
    done
}

pester_install() {
    pwsh -NoProfile -NonInteractive -Command "\$ErrorActionPreference = 'Stop'
        Set-PSRepository -Name PSGallery -InstallationPolicy Trusted
        Install-Module Pester -Scope AllUsers -Force -SkipPublisherCheck $*"
    changed "Pester $*"
}

pester_versions() {
    pwsh -NoProfile -NonInteractive -Command 'Get-Module -ListAvailable Pester | ForEach-Object { $_.Version.ToString() }' |
        tr -d '\r'
}

# Every -RequiredVersion, then the newest version of each -MinimumVersion/-MaximumVersion range not yet covered.
install_pester() {
    local repo=$1 line have version required minimum maximum covered
    local -a lines
    mapfile -t lines < <(grep -hE '^[^#]*Install-Module[[:space:]]+Pester\b' "$repo"/.github/workflows/*.yml)
    have=$(pester_versions)
    for line in "${lines[@]}"; do
        [[ $line =~ -RequiredVersion[[:space:]]+([0-9.]+) ]] || continue
        required=${BASH_REMATCH[1]}
        grep -qxF "$required" <<<"$have" && continue
        pester_install "-RequiredVersion $required"
        have=$(pester_versions)
    done
    for line in "${lines[@]}"; do
        [[ $line =~ -MinimumVersion[[:space:]]+([0-9.]+) ]] || continue
        minimum=${BASH_REMATCH[1]}
        maximum=''
        if [[ $line =~ -MaximumVersion[[:space:]]+([0-9.]+) ]]; then maximum=${BASH_REMATCH[1]}; fi
        covered=0
        for version in $have; do
            if version_le "$minimum" "$version" && { [[ -z $maximum ]] || version_le "$version" "$maximum"; }; then
                covered=1
            fi
        done
        ((covered)) && continue
        pester_install "-MinimumVersion $minimum ${maximum:+-MaximumVersion $maximum}"
        have=$(pester_versions)
    done
}

# GITHUB_TOKEN, when set, only raises the API rate limit.
github_get() {
    if [[ -n ${GITHUB_TOKEN:-} ]]; then
        curl -fsSL --retry 3 -H @<(printf 'Authorization: Bearer %s' "$GITHUB_TOKEN") "$1"
    else
        curl -fsSL --retry 3 "$1"
    fi
}

# Fetches the newest runner application, checked against the digest GitHub publishes, unless it is already here.
# Returns non-zero when GitHub cannot be reached.
download_runner() {
    local release asset url digest
    release=$(github_get https://api.github.com/repos/actions/runner/releases/latest) || return 1
    asset=$(jq -ec '.assets[] | select(.name | test("^actions-runner-linux-x64-[0-9.]+\\.tar\\.gz$"))' <<<"$release") || return 1
    url=$(jq -er '.browser_download_url' <<<"$asset") || return 1
    digest=$(jq -er '.digest' <<<"$asset") || return 1
    if [[ -f $RUNNER_DIST/actions-runner.tar.gz && $(cat "$RUNNER_DIST/digest" 2>/dev/null) == "$digest" ]]; then
        return 0
    fi
    curl -fsSL --retry 3 "$url" -o "$WORK/actions-runner.tar.gz" || return 1
    echo "${digest#sha256:}  $WORK/actions-runner.tar.gz" | sha256sum -c --quiet - || return 1
    store_runner_package "$WORK/actions-runner.tar.gz" "$digest" || return 1
    changed "runner application $url"
}

store_runner_package() {
    mkdir -p "$RUNNER_DIST" &&
        rm -f "$RUNNER_DIST/digest" &&
        mv "$1" "$RUNNER_DIST/actions-runner.tar.gz" &&
        printf '%s\n' "$2" >"$RUNNER_DIST/digest"
}

# ---------------------------------------------------------------------------
# Slot users. No sudo; the docker group is root on the host, so only slots named in DOCKER_SLOTS get it.
# ---------------------------------------------------------------------------
in_group() {
    [[ " $(id -nG "$1") " == *" $2 "* ]]
}

ensure_slot_users() {
    local slot group
    if ! getent group ci-slots >/dev/null; then
        groupadd ci-slots
        changed "group ci-slots"
    fi
    for slot in "${SLOTS[@]}"; do
        if ! id -u "$slot" >/dev/null 2>&1; then
            useradd --create-home --shell /bin/bash --user-group "$slot"
            changed "user $slot"
        fi
        if ! in_group "$slot" ci-slots; then
            usermod -aG ci-slots "$slot"
            changed "$slot joined ci-slots"
        fi
        for group in sudo admin adm lxd; do
            if in_group "$slot" "$group"; then
                gpasswd -d "$slot" "$group"
                changed "$slot left $group"
            fi
        done
        if [[ " ${DOCKER_SLOTS//,/ } " == *" $slot "* ]]; then
            if ! in_group "$slot" docker; then
                usermod -aG docker "$slot"
                changed "$slot joined docker"
            fi
        elif in_group "$slot" docker; then
            gpasswd -d "$slot" docker
            changed "$slot left docker"
        fi
        ensure_dir "/home/$slot" "$slot" "$slot" 700
    done
}

# Puts the stored runner application in a slot's directory and keeps its registration. The runner must be stopped.
unpack_runner() {
    local slot=$1 dir=$RUNNERS/$1 new=$RUNNERS/.new old=$RUNNERS/.old file
    rm -rf -- "$new" "$old"
    mkdir "$new"
    tar -xzf "$RUNNER_DIST/actions-runner.tar.gz" -C "$new" --no-same-owner
    chmod -R u+rwX,go+rX,go-w "$new"
    cp "$RUNNER_DIST/digest" "$new/.package-digest"
    for file in "${REGISTRATION_FILES[@]}"; do
        [[ -e $dir/$file || -L $dir/$file ]] || continue
        require_root_file "$dir/$file"
        cp -p "$dir/$file" "$new/$file"
    done
    chown "root:$slot" "$new"
    chmod 750 "$new"
    if [[ -d $dir ]]; then mv -T "$dir" "$old"; fi
    mv -T "$new" "$dir"
    rm -rf -- "$old"
    changed "runner application in $dir"
}

# The slot reads and executes its runner; only the log directory is writable for it.
install_runners() {
    local slot dir
    ensure_dir "$RUNNERS" root root 755
    for slot in "${SLOTS[@]}"; do
        dir=$RUNNERS/$slot
        if [[ ! -x $dir/bin/Runner.Listener ]]; then
            [[ -f $RUNNER_DIST/digest ]] || download_runner || die "the runner application could not be downloaded"
            unpack_runner "$slot"
        fi
        ensure_dir "$dir" root "$slot" 750
        ensure_dir "$dir/_diag" "$slot" "$slot" 700
    done
}

# The runner cannot update itself in a root-owned directory, and GitHub stops sending jobs to a runner that is more than
# 30 days behind a release. So every redeploy brings the newest one. Call it with the runners stopped.
update_runners() {
    local slot
    if ! download_runner; then
        echo "spaarke-ci: warning: the newest runner application could not be fetched; keeping the installed one" >&2
        return 0
    fi
    for slot in "${SLOTS[@]}"; do
        cmp -s "$RUNNER_DIST/digest" "$RUNNERS/$slot/.package-digest" || unpack_runner "$slot"
    done
    install_runners
}

# ---------------------------------------------------------------------------
# Local temp disk. Azure wipes it on redeploy and deallocate, so this runs at every boot.
# ---------------------------------------------------------------------------

# SCSI resource disk (D16ads_v5) or local NVMe disk (v6 sizes). The remote NVMe OS disk has another model name.
find_local_disk() {
    local link sys name model
    for link in /dev/disk/azure/resource /dev/disk/cloud/azure_resource; do
        if [[ -b $link ]]; then
            readlink -f "$link"
            return 0
        fi
    done
    for sys in "$SYS_BLOCK"/nvme*; do
        name=${sys##*/}
        model=$(cat "$sys/device/model" 2>/dev/null || true)
        if [[ $model == *"NVMe Direct Disk"* && -b /dev/$name ]]; then
            echo "/dev/$name"
            return 0
        fi
    done
    return 1
}

# Refuses a disk that carries /, /boot or the EFI partition.
assert_not_os_disk() {
    local disk=$1 mount_point source device os_devices='' disk_devices
    for mount_point in / /boot /boot/efi; do
        source=$(findmnt -n -o SOURCE --target "$mount_point") || continue
        os_devices+=$(lsblk -n -s -l -o PATH "$source") || die "cannot identify the OS disk from $source; nothing formatted"
        os_devices+=$'\n'
    done
    [[ -n $os_devices ]] || die "cannot identify the OS disk; nothing formatted"
    disk_devices=$(lsblk -n -l -o PATH "$disk")
    for device in $disk $disk_devices; do
        if grep -qxF "$device" <<<"$os_devices"; then
            die "$disk is the OS disk (or part of it); it is never formatted"
        fi
    done
}

# Formats a blank disk and mounts it on /mnt. cloud-init's own /mnt entry can win the race at any point: then the disk is
# mounted, which is all that is wanted, and mkfs and mount refuse to touch it.
mount_disk() {
    local part=$1 target fstype
    target=$(findmnt -n -o TARGET -S "$part" || true)
    [[ $target != /mnt ]] || return 0
    [[ -z $target ]] || die "$part is already mounted on $target, not on /mnt; nothing formatted"
    fstype=$(blkid -o value -s TYPE "$part" || true)
    case $fstype in
        ext4) ;;
        # A fresh Azure temp disk is blank, or NTFS with only Azure's data-loss warning file.
        '' | ntfs)
            if ! mkfs.ext4 -F -q "$part"; then
                mountpoint -q /mnt && return 0
                die "$part could not be formatted"
            fi
            changed "formatted $part"
            ;;
        *) die "$part holds an unexpected $fstype filesystem; nothing formatted" ;;
    esac
    if ! mount -o nosuid,nodev "$part" /mnt; then
        mountpoint -q /mnt && return 0
        die "$part could not be mounted on /mnt"
    fi
    changed "mounted $part on /mnt"
}

prepare_disk() {
    local disk part source options
    disk=$(find_local_disk) ||
        die "no local temp disk found (no Azure resource disk and no 'NVMe Direct Disk'). Use a VM size with a local disk."
    assert_not_os_disk "$disk"
    part=$(lsblk -n -l -o PATH "$disk" | sed -n 2p)
    part=${part:-$disk}

    mountpoint -q /mnt || mount_disk "$part"
    source=$(findmnt -n -o SOURCE --mountpoint /mnt)
    source=$(readlink -f "$source")
    [[ $source == "$disk" || $source == "$part" ]] ||
        die "/mnt is mounted from $source, which is not the local disk $disk"
    # No setuid file of one slot may give another slot its identity.
    options=,$(findmnt -n -o OPTIONS --mountpoint /mnt),
    if [[ $options != *,nosuid,* || $options != *,nodev,* ]]; then
        mount -o remount,nosuid,nodev /mnt
        changed "/mnt is nosuid,nodev"
    fi
    chmod 755 /mnt
}

setup_slot_dirs() {
    local slot name
    ensure_dir /mnt/ci root root 755
    ensure_shared_dir /mnt/ci/nuget
    # NuGet's lock files for that folder. Without this every slot locks in its own home directory, that is, not at all.
    ensure_shared_dir /mnt/ci/nuget-scratch
    ensure_shared_dir /mnt/ci-build
    for slot in "${SLOTS[@]}"; do
        # Root-owned, so that the slot cannot replace the directories below, which root checks at every boot.
        ensure_dir "/mnt/ci/$slot" root "$slot" 750
        for name in work tmp npm; do
            ensure_dir "/mnt/ci/$slot/$name" "$slot" "$slot" 700
        done
    done
}

# Jobs must not reach the instance metadata service. REJECT, not DROP: a refused connection fails at once, while a dropped
# one hangs until the caller's timeout, and tests that try a managed identity then fail or take minutes.
ensure_firewall() {
    local slot uid
    for slot in "${SLOTS[@]}"; do
        uid=$(id -u "$slot")
        if ! iptables -w -C OUTPUT -d "$IMDS" -m owner --uid-owner "$uid" -j REJECT 2>/dev/null; then
            iptables -w -I OUTPUT -d "$IMDS" -m owner --uid-owner "$uid" -j REJECT
            changed "metadata firewall rule for $slot"
        fi
        # The rule of an earlier version; removed only once the new one is in place.
        while iptables -w -D OUTPUT -d "$IMDS" -m owner --uid-owner "$uid" -j DROP 2>/dev/null; do :; done
    done
}

# ---------------------------------------------------------------------------
# Files on the OS disk
# ---------------------------------------------------------------------------
install_scripts() {
    local file
    for file in bootstrap.sh register-runners.sh cleanup-slot.sh hooks/job-started.sh hooks/job-completed.sh; do
        if ! cmp -s "$SCRIPT_DIR/$file" "$INSTALL_DIR/$file"; then
            install -D -m 0755 "$SCRIPT_DIR/$file" "$INSTALL_DIR/$file"
            changed "$INSTALL_DIR/$file"
        fi
    done
}

write_config() {
    put_file "$CONFIG" 0644 <<EOF
HEAVY_SLOTS=$HEAVY_SLOTS
LIGHT_SLOTS=$LIGHT_SLOTS
DOCKER_SLOTS="$DOCKER_SLOTS"
EOF
    # No build server or reused MSBuild node may outlive a job. DOTNET_CHECK_LATEST: setup-dotnet takes the installed SDK
    # instead of installing a newer one into the read-only directory.
    put_file "$RUNNER_ENV" 0644 <<EOF
MSBUILDDISABLENODEREUSE=1
DOTNET_CLI_USE_MSBUILD_SERVER=0
UseSharedCompilation=false
DOTNET_NOLOGO=1
DOTNET_INSTALL_DIR=$DOTNET_DIR
DOTNET_ROOT=$DOTNET_DIR
DOTNET_CHECK_LATEST=false
RUNNER_TOOL_CACHE=$TOOLCACHE
NUGET_PACKAGES=/mnt/ci/nuget
NUGET_SCRATCH=/mnt/ci/nuget-scratch
ACTIONS_RUNNER_HOOK_JOB_STARTED=$INSTALL_DIR/hooks/job-started.sh
ACTIONS_RUNNER_HOOK_JOB_COMPLETED=$INSTALL_DIR/hooks/job-completed.sh
EOF
    # One unit for every slot, in place of the svc.sh and unit that config.sh writes in the runner directory. The instance
    # names come from slots.env. --once: the listener exits after one job. systemd then kills what the job left in the
    # service (mixed), cleans the slot as root (the + in ExecStartPre) and starts a fresh listener, whatever the exit code
    # (5 is a session conflict, which the listener itself retries for 4 minutes first). A job GitHub assigns in between is
    # queued again. SIGINT is how the listener is asked to stop. No sudo or other setuid program works in a job.
    put_file /etc/systemd/system/spaarke-ci-runner@.service 0644 <<EOF
[Unit]
Description=Spaarke CI: GitHub Actions runner of slot %i
Requires=spaarke-ci-boot.service
Wants=network-online.target
After=network-online.target spaarke-ci-boot.service
StartLimitIntervalSec=0

[Service]
User=%i
WorkingDirectory=$RUNNERS/%i
ExecStartPre=+$INSTALL_DIR/cleanup-slot.sh --pre-start %i
ExecStart=$RUNNERS/%i/bin/Runner.Listener run --once --startuptype service
Restart=always
RestartSec=5
NoNewPrivileges=yes
Environment=PATH=$SERVICE_PATH
Environment=TMPDIR=/mnt/ci/%i/tmp
Environment=npm_config_cache=/mnt/ci/%i/npm
EnvironmentFile=$RUNNER_ENV
UMask=0002
KillMode=mixed
KillSignal=SIGINT
TimeoutStartSec=10min
TimeoutStopSec=5min

[Install]
WantedBy=multi-user.target
EOF
    put_file /etc/apt/apt.conf.d/20auto-upgrades 0644 <<'EOF'
APT::Periodic::Update-Package-Lists "1";
APT::Periodic::Unattended-Upgrade "1";
EOF
    # After an upgrade, Ubuntu's needrestart restarts the services that use an old library. Restarting a runner service
    # cancels its job, so it must leave them alone. A listener exits after every job and systemd starts a new one, so the
    # runners still pick up new libraries. The file is Perl; needrestart reads it.
    put_file /etc/needrestart/conf.d/spaarke-ci.conf 0644 <<'EOF'
$nrconf{override_rc}{qr(^spaarke-ci-runner@.+\.service$)} = 0;
EOF
    put_file /etc/systemd/system/spaarke-ci-boot.service 0644 <<EOF
[Unit]
Description=Spaarke CI: local disk, slot directories and metadata firewall
After=local-fs.target mnt.mount cloud-init.service cloud-init-network.service

[Service]
Type=oneshot
RemainAfterExit=yes
ExecStart=$INSTALL_DIR/bootstrap.sh --boot

[Install]
WantedBy=multi-user.target
EOF
}

enable_boot_unit() {
    [[ -d /run/systemd/system ]] || return 0
    systemctl daemon-reload
    if ! systemctl is-enabled --quiet spaarke-ci-boot.service; then
        systemctl enable spaarke-ci-boot.service
        changed "enabled spaarke-ci-boot.service"
    fi
}

# ---------------------------------------------------------------------------
# Registration survives a redeploy (which wipes the local disk). The files never leave the VM.
# ---------------------------------------------------------------------------
# Outside the runner service a process of a slot would outlive the job, unseen by the hooks: no crontab, no at job and no
# systemd user manager (which a user can keep running with loginctl enable-linger) for slots.
block_slot_schedulers() {
    local slot
    put_file /etc/cron.allow 0644 <<<root
    put_file /etc/at.allow 0644 <<<root
    mkdir -p /etc/systemd/system
    for slot in "${SLOTS[@]}"; do
        ensure_link /dev/null "/etc/systemd/system/user@$(id -u "$slot").service"
    done
}

# Nor an SSH login from the VM to itself, with a key a job puts in its home directory. Only members of ci-slots are denied.
block_slot_ssh() {
    local conf=/etc/ssh/sshd_config.d/60-spaarke-ci.conf sshd members before=$CHANGES
    sshd=$(command -v sshd) || return 0
    members=$(getent group ci-slots | cut -d: -f4 | tr ',' '\n' | grep -vE '^ci-(heavy|light)-[0-9]+$' || true)
    [[ -z $members ]] || die "ci-slots has members that are not slots, and SSH would lock them out: $members"
    put_file "$conf" 0644 <<<'DenyGroups ci-slots'
    ((CHANGES != before)) || return 0
    install -d -m 755 /run/sshd
    if ! "$sshd" -t || [[ $("$sshd" -T) != *'denygroups ci-slots'* ]]; then
        rm -f "$conf"
        die "sshd does not accept $conf; removed it"
    fi
    if [[ -d /run/systemd/system ]]; then
        systemctl try-reload-or-restart ssh.service
    fi
}

require_root_file() {
    [[ -f $1 && ! -L $1 && $(stat -c %u "$1") == 0 ]] || die "$1 is not a regular file owned by root; refusing to use it"
}

# runner_services <systemctl arguments>, for every registered slot, also when one of them fails.
runner_services() {
    local slot rc=0
    for slot in "${SLOTS[@]}"; do
        [[ -f $RUNNERS/$slot/.runner ]] || continue
        systemctl "$@" "spaarke-ci-runner@$slot.service" || rc=1
    done
    return $rc
}

# Disabled as well as stopped: the runners must not come back when the VM boots, before the restore has updated them.
stop_runners() {
    local force=$1
    if ((!force)) && pgrep -f '/bin/Runner\.Worker' >/dev/null; then
        die "a job is running (Runner.Worker); wait for it, or pass --force to stop it"
    fi
    RUNNERS_STOPPED=1
    runner_services disable --now
}

start_runners() {
    runner_services enable --now
    RUNNERS_STOPPED=0
}

on_exit() {
    rm -rf "$WORK"
    if ((RUNNERS_STOPPED)); then
        echo "spaarke-ci: failed after the runners were stopped; starting them again" >&2
        runner_services enable --now || true
    fi
}

backup_registration() {
    local force=$1 slot file count=0
    # Everything that can be refused is refused before a runner is stopped.
    for slot in "${SLOTS[@]}"; do
        for file in "${REGISTRATION_FILES[@]}"; do
            [[ -e $RUNNERS/$slot/$file || -L $RUNNERS/$slot/$file ]] || continue
            require_root_file "$RUNNERS/$slot/$file"
        done
    done
    stop_runners "$force"
    install -d -m 700 "$BACKUP_DIR"
    for slot in "${SLOTS[@]}"; do
        rm -rf -- "${BACKUP_DIR:?}/$slot"
        [[ -f $RUNNERS/$slot/.runner ]] || continue
        install -d -m 700 "$BACKUP_DIR/$slot"
        for file in "${REGISTRATION_FILES[@]}"; do
            [[ -f $RUNNERS/$slot/$file ]] || continue
            install -m 600 "$RUNNERS/$slot/$file" "$BACKUP_DIR/$slot/$file"
        done
        count=$((count + 1))
    done
    RUNNERS_STOPPED=0
    echo "spaarke-ci: backed up the registration of $count runner(s); they stay stopped until --restore-registration"
}

# Also right when nothing was backed up or the runners run: it stops them (unless a job runs), updates and starts them.
restore_registration() {
    local force=$1 slot file count=0
    stop_runners "$force"
    update_runners
    for slot in "${SLOTS[@]}"; do
        [[ -f $BACKUP_DIR/$slot/.runner ]] || continue
        for file in "${REGISTRATION_FILES[@]}"; do
            if [[ -f $BACKUP_DIR/$slot/$file ]]; then
                install -m 440 -o root -g "$slot" "$BACKUP_DIR/$slot/$file" "$RUNNERS/$slot/$file"
            fi
        done
        count=$((count + 1))
    done
    start_runners
    # A later restore must not bring back a registration that has been replaced since.
    rm -rf -- "$BACKUP_DIR"
    echo "spaarke-ci: restored the registration of $count runner(s)"
}

# ---------------------------------------------------------------------------
main() {
    local mode=install repo='' skip_disk=0 force=0
    while (($#)); do
        case $1 in
            --repo) repo=${2:?--repo needs a directory}; shift ;;
            --heavy) ARG_HEAVY=${2:?--heavy needs a number}; shift ;;
            --light) ARG_LIGHT=${2:?--light needs a number}; shift ;;
            --docker-slots) ARG_DOCKER=${2:?--docker-slots needs a list}; shift ;;
            --skip-disk) skip_disk=1 ;;
            --boot) mode=boot ;;
            --backup-registration) mode=backup ;;
            --restore-registration) mode=restore ;;
            --force) force=1 ;;
            *) die "unknown argument: $1" ;;
        esac
        shift
    done

    if [[ $mode == install ]]; then
        if [[ -z $repo ]]; then
            if [[ -d $SCRIPT_DIR/pins ]]; then repo=$SCRIPT_DIR/pins; else repo=$SCRIPT_DIR/../..; fi
        fi
        check_pins "$repo"
    fi
    ((EUID == 0)) || die "run as root"
    # cloud-init runs without HOME; dotnet and pwsh need one.
    export HOME=${HOME:-/root} DEBIAN_FRONTEND=noninteractive DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
    umask 022
    load_config
    WORK=$(mktemp -d)
    trap on_exit EXIT

    case $mode in
        backup) backup_registration "$force" ;;
        restore) restore_registration "$force" ;;
        boot)
            ((skip_disk)) || prepare_disk
            setup_slot_dirs
            ensure_firewall
            ;;
        install)
            install_packages
            install_powershell
            ensure_dir "$INSTALL_DIR" root root 755
            install_dotnet "$repo"
            ensure_link "$DOTNET_DIR/dotnet" /usr/local/bin/dotnet
            install_nodes "$repo"
            install_pythons "$repo"
            install_pester "$repo"
            ensure_slot_users
            block_slot_schedulers
            block_slot_ssh
            ((skip_disk)) || prepare_disk
            setup_slot_dirs
            install_runners
            install_scripts
            write_config
            enable_boot_unit
            ensure_firewall
            ;;
    esac

    if [[ $mode == install || $mode == boot ]]; then
        if ((CHANGES)); then
            echo "spaarke-ci bootstrap: $CHANGES change(s)"
        else
            echo "spaarke-ci bootstrap: no change"
        fi
    fi
}

if [[ ${BASH_SOURCE[0]} == "$0" ]]; then
    main "$@"
fi
