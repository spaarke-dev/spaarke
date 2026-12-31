# Stop-first deploy: the normal way on dev since build 124 (uac-r2, 2026-12-31)

Script: `scripts/Deploy-BffApi.ps1 -StopFirst` (#5081) from master, at the head uac-r2 agreed to (`a182b8a02f` or a clean merge of it). The package stays the build's own.

Before:
1. The owner is told that dev is down for some minutes; no test of another session runs; the sessions on dev are told.
2. An earlier restart is well finished. Queues 0 active before the stop.

After the start: look at the queues at once (what came in while dev was down has to be worked off, nothing new in the dead letters). Pages only after the server is healthy.

When it fails:
- Refused before the stop: nothing changed, the build goes the usual way.
- Stopped, and the logs do not prove the end of the old process: the old files are untouched, so start the old build again (`az webapp start -g rg-spaarke-dev -n spaarke-bff-dev`), check health, send uac-r2 what the log says. No second try that night without uac-r2.
- Failed after the deploy began: never start by hand. Run the same command again; if that fails too, the previous build's package with the same switch.
- More than 15 minutes down: tell uac-r2 at once, whatever the state.

Report to uac-r2: time from stop to healthy; that the app stayed Stopped after the deploy; that the app's own log showed the end after `az webapp stop`, with the times; that the files could be read while it was stopped; how many times the script had to ask. To provisioning: "Deployed after", "Down for", the line about the proof, the file check.

**Result 2026-12-31 (dev build 122): worked at the first try, down 136 s** (`deploy-log.md`). Until provisioning's next PR, look for "4 critical files match" in the log: a file missing from the package is not reported (only `Sprk.Bff.Api.dll` is), and `Sprk.Bff.Api.exe` and `web.config` are never in a Linux package.

## Rules since 2026-12-31 (uac-r2). Dev only, no go for any other environment

Reason: the usual way replaces the files under the running process, which then misreads them for about 30 s (deploy log, build 123). If the usual way is ever needed on dev, ask uac-r2 first. The way back is stop-first too.

1. Start rule as before: queues 0 active, no user write in the last 10 minutes, no file move.
2. The stop falls at about 45 s of a minute ending in 3, 7 or 9, never 1 or 5 (access jobs start at even minutes, `assigned-access-reconciliation` at every five-minute mark and takes up to 2 min 8 s). The stop command comes about 55 s after the script starts, so start it at 50 s of a minute ending in 2, 6 or 8.
3. Before the stop, the "completed" lines of `secure-child-reconciliation`, `secure-child-share-reconciliation` and `assigned-access-reconciliation` from their last start must be there. One missing: wait for the next slot. `start124.sh <HHMM>` in the coordinator scripts does 1 to 3.
4. After the start: healthz 200, one process start, and the first completed run of both secure-child jobs before the watch is reported done (the full pass takes about 5 minutes).
5. Not healthy after 5 minutes: go back to the previous build and tell uac-r2.
