# Lessons learned — spaarkeai-mcp-bff-api-r1

Written at project close (task 090, 2026-11-30). One lesson per entry, with why it mattered. Evidence is in the notes named in each entry.

## Platform behaviour (Copilot, Cowork, MCP)

1. **Copilot sends no `Origin` header, so the Host check is the DNS-rebinding guard that actually applies.** We ran the Host/Origin check in log-only mode first and watched real Chat and Cowork traffic before switching to Enforce. *Why it mattered:* enforcing an `Origin` allow-list blind would have refused nothing (no header) or, with a wrong rule, everything. Seeing real traffic first made the Enforce switch a non-event (`defer-issues.md` ISS-007).
2. **The Copilot host stops waiting before the 30 s tool bound.** A 26.9 s `spaarke_complete_decision` showed "may not have been recorded" although the write had succeeded; the retry was answered by the server-side idempotency replay with zero writes. *Why it mattered:* the replay guard (FR-08) turned a host timeout into a harmless retry, and the latency work (ISS-010) had to move follow-up work (the decision email's archive) into a queued job, not just shave milliseconds (`live-e2e-results.md` Run 3, `iss-010-*`).
3. **Stale test plugins steal routing.** With the Phase 0 spike plugin still connected, "what decisions do I have open" went to the wrong tool. *Why it mattered:* routing evals are only meaningful on a tenant that has exactly the production plugin set; remove spike plugins the same day the spike ends (`routing-eval.md`).
4. **The M365 admin center refuses a plugin app id that was ever uploaded through Cowork.** The only error is "We couldn't validate this manifest file". *Why it mattered:* it cost a test cycle; Cowork test uploads and admin deployment now use different app ids (project `CLAUDE.md` §6).
5. **Model-visible output can be kept minimal without hurting answers.** Privileged Work Items reach the model only as "N privileged items — open to review"; detail goes through app-only tools to the widget. Live answers stayed useful (`live-e2e-results.md` Run 4).

## Architecture in the BFF

6. **A stateless MCP transport is what keeps `IHttpContextAccessor` populated.** Tools run as the caller from the request `HttpContext`; option C (no `ICallerContext`) held up through every review because the stateless route is pinned by a test with two callers in flight. *Why it mattered:* it removed a whole abstraction (B-4) and a task (012) without weakening caller identity (`decisions.md` "Option C").
7. **REST and MCP as two thin adapters over one capability works only with recorded goldens.** The REST signal, plan and decision responses stayed byte-for-byte because every change ran against recorded contract baselines. *Why it mattered:* master's later decision-slice changes (task 191) merged cleanly into the capability, and the goldens proved REST unchanged (`merge-review-2026-11-15.md`).
8. **Uncached Dataverse metadata reads dominate a multi-action commit.** About 40 `EntityDefinitions` reads per commit were the biggest single cost after SDK calls; a per-request metadata memo plus moving post-send work to a queue took the four-action commit from 26.9 s to 14.0 s (`iss-010-commit-latency.md`).

## Process

9. **Merge master into a long-lived branch early and often.** At 448 commits behind, the project PR conflicted and GitHub ran none of its workflows, so CI gave no signal until the merge was done (`merge-review-2026-11-15.md`).
10. **Hand ownership over explicitly when a second project continues the work.** From 2026-11-25 mcp-r2 owned `Api/Mcp/**`; r1 filed and agreed every change there with r2 first (for example the ISS-007 guard, PR #3410). *Why it mattered:* two sessions never edited the same MCP files, and nothing fell between them.
11. **Live-change approvals typed in the deploying session, not relayed.** uac-r2 refused relayed "go"s from this session; the owner typed each go there. *Why it mattered:* slower, but every dev deploy and app-setting change has one clear, auditable approval.
12. **Automated browser checks stop at a host pop-up.** The browser pane blocks windows opened by automated clicks, so "Open in Invoice Review" could be verified up to the host opening the Dataverse window, and the last hop needs a human click (`live-e2e-results.md` Run 4).
