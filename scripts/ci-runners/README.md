# CI runner scripts (ci-self-hosting-r1)

Self-hosted GitHub Actions runners on Azure VMs. Design: `projects/ci-self-hosting-r1/design.md` sections 2 and 3. Infrastructure: `infrastructure/bicep/stacks/ci-runners.bicep`.

## In order

| Step | Script | What it does | Who |
|---|---|---|---|
| 1 | `Build-CloudInit.py` | Regenerates `cloud-init.yaml` from the scripts and the tool pins. Run after changing any of them; `--check` verifies. | Anyone |
| 2 | `Deploy-CiRunners.ps1` | Deploys the VMs that do not exist yet (`-VmNumber 2` picks one). Billed. `-WhatIf` shows the plan. | **Owner** |
| 3 | `bootstrap.sh` | Run by cloud-init on first boot: toolchain, slot users (`ci-heavy-1..6`, `ci-light-1..8`), directories, job hooks, metadata firewall. Idempotent. Log: `/var/log/cloud-init-output.log`. | Automatic |
| 4 | `Register-CiRunners.ps1` | Registers every slot and starts its service. Only after the repository is private (the VM refuses a public one). | **Owner** |

Before step 2, set `CRITICAL_ALERTS_EMAIL`, `CI_RUNNERS_BUDGET_AMOUNT` and `CI_RUNNERS_BUDGET_START_DATE` in the shell. The start date is the first day of the month of the first deployment (`yyyy-MM-01`); never change it afterwards, also on a later redeploy or rebuild.

When you set the repository variable `CI_SELF_HOSTED` to `true`, dispatch `runner-disk` by hand at once (`gh workflow run runner-disk.yml --ref master`). Its last run from before was `skipped`, so `runner-health` would report `runner-health/runner-disk` as failing until the next hourly run.

## On a registered VM

| Script | Use | Who |
|---|---|---|
| `hooks/job-started.sh`, `hooks/job-completed.sh` | Run by the runner around every job: kill the slot's leftover processes, empty its workspace and temp directory. job-started refuses the job under 15% free disk on `/mnt` or `/`. | Automatic |
| `cleanup-slot.sh --pre-start <slot>` | Run as root by the runner service before every start, so after every job: kills everything of the slot, detaches leftover mounts, empties its work and temp directories. | Automatic |
| `bootstrap.sh --boot` | `spaarke-ci-boot.service`: prepares the local disk, slot directories and firewall at every boot. Runner services require it. | Automatic |
| `cleanup-slot.sh [--all] <slot>` | Clean one slot by hand, including its npm cache; kills a job that runs on it. `--all` also empties the shared NuGet folder: only when no job is running. | Coordinator |
| `Redeploy-CiRunner.ps1` | `az vm redeploy`, keeping the registration, then installs the newest runner application. Refuses while a job runs unless `-Force`. If it is interrupted, run `bootstrap.sh --restore-registration` on the VM: the runners stay disabled until then. Run it at least every 30 days (see Known limits). | Owner, or the coordinator after hand-over |
| `bootstrap.sh` (no argument) | Install whatever is missing (for example after a failed first boot). It does not upgrade what is already there. | Coordinator |

## Rebuild a VM

Azure refuses to change the custom data of an existing VM, so a changed script, tool pin or `HEAVY_SLOTS` reaches a VM only by deleting and recreating it. `Deploy-CiRunners.ps1` therefore never touches a VM that exists. An owner step, one VM at a time, with no job running on it:

1. `az vm delete --resource-group rg-spaarke-ci-runners --name vm-ci-runner-01`. The OS disk and the registration go with it; the network interface and public IP stay and are reused.
2. `Deploy-CiRunners.ps1`: creates the missing VM, with the current `cloud-init.yaml` and the newest Ubuntu image.
3. `Register-CiRunners.ps1 -VMName vm-ci-runner-01`, when cloud-init is done. It replaces the runners of the same name.

A change to the network rules reaches Azure with the next VM that is deployed.

## What a job can and cannot change

A job runs as its slot user. Root never executes, sources, copies or follows a file that a slot can write:

- The runner application is root-owned in a root-owned directory. A job cannot add `.env` (the runner loads it over the hook variables), `.path` or `.service` there, or edit a script. Only `_diag` (logs) is writable.
- The registration files are root-owned, readable by their slot. `register-runners.sh` reads what `config.sh` wrote as the slot user and refuses links.
- systemd starts `spaarke-ci-runner@<slot>.service`, a template that `bootstrap.sh` writes. `svc.sh` and the runner's Node service wrapper are never run.
- The listener runs with `--once`: it exits after one job. systemd then kills what is left in the service, runs `cleanup-slot.sh --pre-start` as root and starts a new listener. So a job cannot reach the hooks of a later job through a process, a mount or a variable it leaves behind. The exception is a job that keeps its own listener from exiting: see Known limits.
- The hooks spare only the processes that started them. A leftover process that calls itself `Runner.Listener` is killed.
- Slots have no crontab, no `at`, no systemd user manager and no SSH login, and `NoNewPrivileges` disables sudo and every other setuid program in a job. These are the known ways to leave the runner service; what gets out anyway is killed with the slot's other processes before the next start.
- `/mnt` is mounted `nosuid,nodev`, so a job of one slot cannot leave a program there that gives another slot its identity.

## The registration token

`register-runners.sh` reads it from standard input only. Run-command stores and echoes its script, so from outside the VM always use `Register-CiRunners.ps1`, which sends the token encrypted with a one-use key that the VM holds in memory. Never put a token in a run-command, a file or an argument.

## Layout on the VM

| Path | Disk | Content |
|---|---|---|
| `/opt/spaarke-ci` | OS | Scripts, hooks, pins, shared read-only .NET, Node and Python |
| `/opt/spaarke-ci/runners/<slot>` | OS | Runner application and its registration; root-owned |
| `/etc/spaarke-ci` | OS | Slot counts and the environment of the runner services; root-owned |
| `/mnt/ci/<slot>/{work,tmp,npm}` | local | Per slot, readable by that slot only |
| `/mnt/ci/nuget`, `/mnt/ci-build` | local | Shared between slots |
| `/mnt/ci/nuget-scratch` | local | NuGet's temp files and the lock files that keep parallel restores into `/mnt/ci/nuget` apart |

The local disk is wiped on redeploy and deallocate.

## Known limits

- The shared .NET and tool directories are read-only for jobs. A `setup-*` step that wants a version the VM lacks fails instead of installing it. The VM has the SDK of `global.json` and the literal `node-version` and `python-version` pins of the workflows. After `setup-python`, `pip install` goes to the slot's home directory.
- No job can use sudo, and none can use Docker unless its slot is in `DOCKER_SLOTS`. These need Docker and stay on hosted runners: `verdict-script-tests` in `ci-standalone-checks.yml` (the container test below) `build-test-scan` in `build-rules-job-image.yml`, and `build-scan-push` in `build-intake-engine-image.yml` and `build-provisioning-sidecar.yml`.
- After every job a slot is offline for a few seconds. GitHub queues a job again when its runner does not pick it up within 60 seconds, so a job assigned in that gap starts later but is not lost.
- The runner prints that `--once` may be removed one day. Without it the listener would keep running between jobs and only the hooks would clean up. After a new runner version, check that the service restarts after a job (`journalctl -u spaarke-ci-runner@ci-light-1`).
- The runners do not update themselves, because they cannot write their own directory. `Redeploy-CiRunner.ps1` brings the newest version; GitHub sends no job to a runner more than 30 days behind a release.
- Ubuntu installs security updates unattended. `needrestart` is told to leave the runner services running, because a restart would cancel their job (`/etc/needrestart/conf.d/spaarke-ci.conf`); each listener restarts after its next job and then uses the new libraries.
- A slot's home directory (tool settings such as `~/.gitconfig`) is not emptied between jobs, so a job can influence later jobs of the same slot. It is on the OS disk: when job-started refuses jobs because `/` is full, clear the caches there (`~/.local/share/NuGet`, `~/.cache`) or rebuild the VM.
- `/mnt/ci/nuget` and `/mnt/ci-build` are writable for every slot, by design (shared caches). A job can change a package or a build output that a job of another slot uses.
- The runner and its jobs share one user, as on any persistent runner. While it runs, a job can read its slot's registration credentials and interfere with its own listener. Hostile code could so keep that listener alive and take the slot's next jobs without the hooks. It ends when the service restarts (`systemctl restart`, a reboot, a redeploy), not by itself. Rebuild the VM and re-register after suspicious code ran.
- Deleting and recreating a VM loses the registration: register again (step 4).
- Docker group membership is root on the host. No slot has it unless `DOCKER_SLOTS` in `/etc/spaarke-ci/slots.env` names it.
- Before you enable Docker (`DOCKER_SLOTS`): a container action can leave root-owned files in the slot's workspace. `cleanup-slot.sh` cannot remove them, so it refuses the slot's start until an administrator removes them. It fails closed: the slot shows as offline.

## Benchmark

`benchmark.sh` times the real CI commands on a VM without a registered runner, alone and 4, 6 and 8 at a time, and `analyze_benchmark.py` compares the results with hosted runners and simulates the queue. It needs no credential and registers nothing. Its header describes the options, the passes and the output files; `hosted-medians.json` holds the hosted times and the list of commands. A trial is `--one arch-tests`; `--dry-run` shows the plan, also on another machine (on Windows with `PYTHON=python`).

The VM needs as many heavy slots as the highest parallelism, so 8 for the default list. A run-command ends after 90 minutes and shows only the last 4 KB, so start the benchmark as a systemd unit. Give each block below to `az vm run-command invoke --command-id RunShellScript --scripts '<block>'`. `<ref>` is a branch or tag with these scripts, `<sha>` the commit to measure.

```bash
# 1. Prepare and start
/opt/spaarke-ci/bootstrap.sh --heavy 8
git clone -q --depth 1 --sparse --branch <ref> https://github.com/spaarke-dev/spaarke /root/benchmark
git -C /root/benchmark sparse-checkout set scripts/ci-runners .github/workflows
systemd-run --unit=spaarke-ci-benchmark --property=TimeoutStopSec=10min bash /root/benchmark/scripts/ci-runners/benchmark.sh <sha> --output /var/lib/spaarke-ci/benchmark/run1

# 2. Progress (the unit is `active` while it runs)
systemctl is-active spaarke-ci-benchmark; tail -n 20 /var/lib/spaarke-ci/benchmark/run1/progress.log

# 3. Stop early: ends the runs, cleans the slots and keeps the results so far
systemctl stop spaarke-ci-benchmark

# 4. Summary; then pack the results as text and print the number of characters
cd /var/lib/spaarke-ci/benchmark/run1 && cat summary.txt
tar -cz results.jsonl failed-tests.jsonl environment.json summary.txt | base64 -w0 > results.b64; wc -c < results.b64

# 5. Fetch it in parts of 3,000 characters (+1, +3001, +6001, ...), join them, then: base64 -d | tar -xz
tail -c +1 /var/lib/spaarke-ci/benchmark/run1/results.b64 | head -c 3000

# 6. Back to the normal number of slots, if the VM is kept
/opt/spaarke-ci/bootstrap.sh --heavy 6
```

The results are on the OS disk and survive a deallocation. `logs/` and `machine.jsonl` stay on the VM: they are large.

`memory_peak_bytes` is the cgroup's `memory.peak` and includes file cache that the kernel can drop; `anon_peak_bytes` (sampled every 5 seconds) does not. Size the VM on the second.

## Test

CI runs these in `ci-standalone-checks.yml` (job `verdict-script-tests`). None registers a runner or signs in to Azure.

| Test | When |
|---|---|
| `Build-CloudInit.py --check` | Always: the tool pins also come from the workflow files |
| shellcheck; `tests/test_*.py`; `bash scripts/ci-runners/tests/test_hooks.sh` (needs Docker); `tests/scripts/Deploy-CiRunners.Tests.ps1`; `tests/Redeploy-CiRunner.Tests.ps1` | When these scripts, the Pester file, `global.json` or `.nvmrc` change |

The container test replaces the large downloads (PowerShell, .NET, Node, Python, Pester, runner application) with stand-ins. `test_hooks.sh --full` uses the real ones; CI does not run it, so run it by hand after changing how `bootstrap.sh` installs a tool. It covers `benchmark.sh` only up to its refusals and `--dry-run`. Neither runs systemd, a real runner, a real disk or NuGet: check on the first VM that a slot takes a second job after the first, that `findmnt /mnt` shows `nosuid,nodev`, that a reboot brings the runners back, and that parallel cold restores work.
