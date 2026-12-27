# Dev BFF deploy coordination

> **Last Reviewed**: 2026-12-25
> **Owner (orchestrator):** the release coordinator session (`docs/procedures/release-coordination.md`), from 2026-12-23 (owner decision). `unified-access-control-r2` ran it from 2026-11-03 and hands over its record. Before that, `spaarke-SPA-external-access-platform-r3` ran every coordinated dev deploy (its record: `projects/spaarke-SPA-external-access-platform-r3/notes/contact-identity-dev-rollout-record.md` §9–17).
> **Applies to:** `spaarke-bff-dev` (resource group `rg-spaarke-dev`), the single dev BFF that every active project shares. Production uses `production-release.md`; emergencies use `bff-deploy-emergency.md`.

## Why one orchestrator

Every active project lands code on the dev BFF, and a deploy ships all of master at once. So one session runs each deploy end to end: it collects the checks, deploys, reads back, notifies, and keeps the record. Other projects ask the orchestrator for a deploy; they do not deploy dev themselves.

## Gates (all required, in this order)

1. **The coordinator's decision, for one exact SHA.** Since 2026-12-23 the coordinator deploys dev on its own authority once gates 2–6 pass for that SHA; it does not wait for the owner. It asks the owner first when a gate fails, a peer objects, or the deploy needs a change this procedure does not name. A decision for one SHA does not cover another.
2. **Peer OKs for that SHA.** Ask each active BFF project. In 2026-11: ontology, word-add-in, field-mapping and ebilling; provisioning gave a standing OK. Use `projects/INDEX.md` (BFF = Y) for the current list. A project can attach conditions, such as a re-seed it runs after the deploy.
3. **Router green** on the commit (`gh run list --workflow ci-router.yml --commit <sha>`; without `--workflow` it also lists test runs of other commits). A cancelled Arch Tests job fails Router with every step green (#2527); re-run the failed jobs (`gh run rerun <id> --failed`) before treating it as a code defect.
   **And a full unit-test run on exactly this commit.** Since 2026-12-25 the Router on master does not run the unit tests: they run hourly on the newest commit, so most merges have no result of their own. Read the commit status (Git Bash or PowerShell 7):
   `gh api repos/spaarke-dev/spaarke/commits/<full sha>/status --jq '.statuses[] | select(.context=="master-full-unit-tests") | [.state,.description,.target_url] | @tsv'`
   - `success`: every shard ran and passed on this commit.
   - No output: never tested. Start a run for it; every shard runs, whatever changed, and no other run cancels it (about 25 minutes):
     `gh workflow run ci-master-full-tests.yml -R spaarke-dev/spaarke --ref master -f sha=<full sha>`
   - `pending`: running. `failure`: a shard failed, was cancelled or timed out; the last column links the run. After a cancelled or timed-out shard, start a new run.

   A green *workflow run* is not evidence: an hourly run that had nothing to test is green too. Only the status counts, and only on the exact commit, not on a later or earlier one. **Production and customer deployments always need `success` on the exact commit**, with no exception for "nothing changed since".
4. **Content checks** on the SHA, read-only:
   - `git merge-base --is-ancestor 929dc42d31 <sha>` exits 0 (#2450 present);
   - no non-comment `sprk_invoicestatus` under `src/server` (`git grep -n sprk_invoicestatus <sha> -- src/server`, then read each hit);
   - any check a peer attached to its OK.
5. **ebilling schema verify** exits 0, run from the deploy worktree:
   `& <worktree>\scripts\Set-ChildRecordCreatorPersonSchema.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -BffApplicationIds 5967251e-171c-46fe-a6c2-ef843c90309d,1e40baad-e065-4aea-a8d4-4b7ab273458c -OntologyWriterApplicationId 69040982-612e-469e-a85f-26d5172367c5 -Verify`
   **Document "Modified by" column (#3677), for a SHA carrying `DocumentModifierPersonAvailability`:** run `& <worktree>\scripts\Set-DocumentModifiedByPersonSchema.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Verify` before the deploy and again after it (read-only; exit 0 means the column is there). The BFF now tolerates the column being absent (a read or write that names it is retried once without it, and the column is left out for about ten minutes), so deploy order is no longer an outage. The column is still needed for the feature: until it exists nobody sees "Modified by" from a person edit. A deploy that goes first logs one Warning (event `DocumentModifiedByPersonColumnMissing`, id 36771) per latch; seeing it after a deploy means run the script (dry run, then `-Apply`, then `-Verify`, in the schema owner's session with the owner's OK).
6. **App settings**, names and booleans only, never values:
   - the count matches the last record (245 on 2026-12-23; the latest is in `projects/release-coordinator/notes/deploy-log.md`);
   - `SecureRoot__Inheritance__RootOwnerWritesEnabled` and `SecureChild__Reconciliation__OrdinaryMovesWritesEnabled` are `true`;
   - `Ebilling__Enabled` is `true` and `Ebilling__StoredFileReconcileEnabled` is `false`;
   - the three `Finance__FileStore__*` names are present.

   Example: `az webapp config appsettings list -g rg-spaarke-dev -n spaarke-bff-dev --query "length(@)"`, and the same with a `[?name=='…'].{n:name,v:value}` query for the boolean switches only.

## Steps

1. **Worktree:** `git worktree add --detach C:\wtbffe-<sha> <sha>` (a short path; a deep path can produce a partial publish).
2. **Gates 4–6** from that worktree.
3. **Snapshot:** `pwsh -File scripts/Save-BffDevRollbackSnapshot.ps1` from the orchestrator's own worktree. Record the live ProductVersion and the snapshot folder; that worktree keeps the snapshot.
4. **Deploy:** `scripts/Deploy-BffApi.ps1 -Environment dev`, run from `C:\wtbffe-<sha>`.
5. **Read-back:** `pwsh -File scripts/Test-BffDevDeployReadback.ps1`. Expect the ProductVersion to carry the approved SHA, `on origin/master: yes` (the script exits 1 otherwise), /healthz 200, /healthz/dataverse 200 and anonymous /api/me 401. Then re-check the settings (gate 6): the count must be unchanged.
6. **After-notices** to every peer: SHA, receive time, readback, rollback target. Projects with post-deploy work (a field-mapping re-seed, an ebilling import) run it in their own session with the owner's OK there; the orchestrator never runs it for them.
7. **Gate:** the coordinator watches 30 minutes from the receive time (5xx, OWNERSHIP-REFUSED, SECURE-CENSUS, the external routes split out). Report PASS or FAIL to the peers.
8. **Record** a section in the orchestrator's rollout record: content, CI, go, OKs, checks, snapshot, deploy, readback, notices, gate, rollback.
9. **Clean up:** `& scripts\worktree\Remove-WorktreeSafe.ps1 -Path C:\wtbffe-<sha>` (never `git worktree remove`; FAILURE-MODES G-20).

## Rollback (the coordinator's decision when the read-back or the watch fails; tell the owner and the peers at once)

- **Fast:** restore the snapshot: `scripts/Deploy-BffApi.ps1 -Environment dev -SkipBuild -PublishPath deploy/rollback/wwwroot-<timestamp>`, from the worktree that holds it.
- **Always available:** redeploy the previous SHA from a fresh detached worktree, following the steps above.
- Then repeat the read-back and send notices.

## Rules that do not change

- Live reads are read-only. The dev deploy and its rollback are the coordinator's to run; every other live change (an app setting, a schema change, a secret, anything in production) needs owner approval and a stated rollback.
- Mask by default: never print tokens, secret values, emails, UPNs or object ids in records, commits or chat.
- One deploy at a time. Wait until the previous deploy's gate has passed before starting the next.
