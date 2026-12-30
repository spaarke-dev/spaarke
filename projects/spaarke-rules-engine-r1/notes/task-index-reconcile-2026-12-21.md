# TASK-INDEX reconcile, 2026-12-21

Checked each row against its POML `<status>`, the log of `origin/master` (c4046206b3) for the project, and the task notes. `pwsh scripts/check-task-status-drift.ps1 -Project spaarke-rules-engine-r1` exits 0 (115 POMLs, 115 rows).

Not touched (owned by `work/spaarke-rules-engine-r1-t405`): 405, 405a-d, 406, 410. They stay open.

## Changed

| Task | Old (index / POML) | New | Evidence |
|---|---|---|---|
| 407 | 🔄 407a merged, 407b next / not-started | ✅ done / completed | 407a merged (bd67fdcd70, uac-r2 accepted 322e9da6d1); 407b PR #4282 (e0af18050e); 407c PR #4283 (dd7a6fdb5e) |
| 409 | 🔲 open (409a, 409b merged) / not-started | ✅ done / completed | 409a d60a3986dd; 409b 8419903b88; the "after 421 merges" follow-up is 97de940450 (421 K3, confirm fills blank slots) |
| 411 | 🔲 open / not-started | ✅ done / completed | 411a, b, d, e (b65d0454e8, 74984438c6, 740acf08f4); 411c-1 to 411c-4 (#4381, 5c5a18eed4); H-4 #4404 (8e9231f676). Turn-on of the sweep is a deployment step, not code |
| 411p | 🔄 review / in-progress | ✅ done / completed | PR #4295 (84cef7bb92), pass-1 fix 5bff4c24c3, SpaarkeMaster source 57cba1025e. Notes status table: all four items done |
| 413 | ✅ merged into rules branch (no token) / not-started | ✅ done / completed | 413a-1 to 413a-4 on master (8125f9ec1c, c7cd41444b) |
| 418 | ✅ merged (no token) / not-started | ✅ done / completed | uac-r2 accepted f9ed9bb1e0; 7e77716050 (418 merged); on master |
| 420 | ✅ merged (no token) / not-started | ✅ done / completed | 5d0a7277a5, f53661060a |
| 421 | ✅ merged (no token) / not-started | ✅ done / completed | 054a066b3b, a805525208; K3 97de940450 |
| 500 | ✅ core merged (no token) / not-started | ✅ done / completed | Core on master (5ccf642e6d); the adapters are 500b, which stays open |
| 005, 108, 109, 111, 200, 203, 400 | ✅ with no bracketed token / completed | ✅ [done] / completed | Token fix only; POML already completed |
| 500b | listed twice | one row | Removed the duplicate in the FR table. Status unchanged: 🔲 open (part 1 merged; create kind and store wait on the IP lineage) |
| 401 | ✅ done / completed | unchanged | One-line note added to the POML notes: the Q-IP-4043 Closed-right skip was never built; it is being built in 405a |

Verified already right (no change): 407-adjacent 408/408b (part B open), 510, 602, 604, 606 (606a and 606b have no rows of their own; they are parts of 606, merged in #4339, #4353, #4350), 411a-e (parts of 411).

## Left open on purpose

- 412 (reminder dispatch sweep): the PR #4387 / `task-412-ip-action-entry.md` work is a different task that was briefed as "412" (`IpActionEntry`). The reminder POML is untouched and not started, so 412 stays open. The note itself asks for one of the two to be renumbered. Resolved 2026-12-22: the IP work is now 412b (done).
- 006, 015-018, 211, 306, 414-417, 501-504, 508, 509, 511, 513, 600, 601, 603, 605, 607, 608, 700-711, 090: no completion commits found.

## Counts

Index rows: 115. Open: 42. Done: 73. (After 412b was added on 2026-12-22: 116 rows, 42 open, 74 done.)
