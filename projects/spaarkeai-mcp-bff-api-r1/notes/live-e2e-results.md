# Task 042: live E2E results (dev, BFF `3067fb3bdc`)

> Evidence rule (ADR-015): no token, claim value or privileged text here. FR-04 is recorded as marker yes/no only.

## Run 1: owner, 2026-11-25 (~04:20Z)

| Step | Result | Notes |
|---|---|---|
| 2 Seed check | **FAIL** | The lane holds 10 Work Items, all `invoiceDecisions` (Ask outside counsel 0, Approve or rebudget 0, Chase a reply 0). The spec needs ≥ 200 items across ≥ 3 matters, privileged items and every lookup-bearing action type. |
| 3 Cowork lane | Partial pass | `/spaarke-decisions` renders the widget in Cowork; counts match the Console (owner). Nothing can be resolved: every item is a billing Work Item, so Start review shows the "decided in Invoice Review" notice (EB-D-194, by design). The five lookup-bearing decisions cannot run until non-billing items exist. |
| 4 Chat | Partial pass | The direct prompt calls the tool, and Chat renders the same widget (source "Spaarke MCP"). Copilot also offers to save the model's table as a Microsoft List; that is Copilot platform behaviour, not ours. Nothing to resolve (billing only). |
| 5 FR-04, billing row, dark mode | Pass (owner "ok") | No privileged items are in the seed, so FR-04 is not yet tested against a real privileged item. |
| Do lane | Out of scope (v1) | Asked for the Do lane, the model answered that the connection shows only the Decide lane and pointed to the Console. That is correct v1 behaviour (spec: Do/Know lanes out of scope). |
| 6 Routing eval | Not run | |
| 7 NFR-01 | Not yet usable | App Insights since 00:40Z (~33% sampled) shows 1 `spaarke_list_decision_page` call at 04:24:34Z (1,942 ms, 10 rows). No plan, lookup or complete calls are possible with a billing-only lane. |
| 8 Runbook re-run | Not run | |

**Seed root cause (read-only Dataverse check, ~04:50Z 2026-11-25).**
- All of dev holds only 10 open Decide Signals, all `BILL-SYSTEM-SUBMISSION`. The test user already sees every one, so giving them access to more matters (the owner's choice) cannot add anything.
- 183 open `POL-MATTER-NOBUDGET` Decide Signals were resolved "Policy Retired" by `mi-ontology-writer-dev` between about 02:00 and 02:31Z 2026-11-25. The policy row is still Active.
- Asked ontology-r1 (a) why, and (b) the supported way to bring back non-billing Decide items.

**ontology-r1 answer (~05:00Z):**
- The owner's account switched the "No active budget" rule (`POL-MATTER-NOBUDGET`) Off at 2026-11-24 02:58:50Z. The 02:30Z nightly then closed its open Signals as designed (D-170). The rule being "Active" does not mean it is in force.
- **Way back:** the owner switches the rule On in the Ontology admin tab. The next 02:30Z nightly re-raises a Work Item for every qualifying matter, for all users.
- **Action coverage once the rule is on:**
  - "No active budget" covers Assign Task, Assign Work and Create/Revise budget.
  - Send budget inquiry needs a "Classified fee or scope change" item, raised by a classified inbound email.
  - **Set firm is an Invoice Review action, not a Decide-lane one, so it is not testable in Copilot.** The 042 list of five is corrected to four, with Send budget inquiry depending on an email.
  - A privileged item comes only from a Secure matter that qualifies.

**On-demand run (ontology-r1):** `POST /api/admin/jobs/{jobId}/trigger` (SystemAdmin) runs `SignalReevaluationJob` now. Take the jobId from `GET /api/admin/jobs`. It returns 202 plus a run id, and `GET …/status` gives the outcome. It is the full nightly write run over every enabled policy, so it needs the owner's go. `POST /api/ontology/admin/authoring/dry-run` previews which matters qualify and writes nothing.

**Seed restored (owner go "Yes, On + run now", 2026-11-25):**
- 04:51:17Z: rule switched On via `PUT /api/v1/ontology/admin/rules/{id}/enabled`, as the owner. Response 200, `enabled: true`.
- 04:51:23–04:54:01Z: `signal-reevaluation` run `7f929ff2-…` (ManualAdmin).
  - Status **Failed**, "refused=39". Hits 316, reraised 147, closed 3.
- Read-only count afterwards: **154 open Decide items**, 144 `POL-MATTER-NOBUDGET` (144 matters, all business-unit-owned, so no secure-child items) and 10 billing.
- The 39 refusals were asked of ontology-r1. Until they are explained, there may be no privileged Decide item.

**ontology-r1 interim answer on the 39 refusals:**
- A run reports Failed whenever any write is refused; that part is by design. The refusals themselves are not expected: the 2026-11-24 nightly had 0.
- Ontology is investigating a possible defect: the 04:42Z swap to `ef0c566d2c`, or the Off→On re-raise path.
- The run's log lines are also missing from App Insights for 04:51–04:56Z.
- No secure-child item was re-raised, so **no privileged Decide item exists today**. FR-04 stays untested live until one exists.
- Ontology asked that the run not be repeated.

**Cause of refused=39 (ontology-r1, verified read-only):**
- 154 `sprk_matter` rows were deleted interactively from the owner's account between 04:52:22 and 04:56:39Z, during the run. This session's only writes were the rule switch and the job trigger.
- Refusals on deleted matters fail closed (D-38); this is not a regression.
- **Only 30 of the 144 no-budget Work Items are on matters that still exist.** The other 114 should close as Condition Cleared at the next nightly.
- The missing run logs are a separate defect, #3125 (DI-175, ontology's).

Open: (1) non-billing seed for the test user; (2) whether the run was signed in as the non-admin test user (the model's reply greets the user by first name).

## Run 2: non-admin test user, 2026-11-25 (owner report)
- Signed in as the licensed non-admin user, the owner ran `/spaarke-decision` in Cowork and the `spaarke-legal-g8p2-dd` agent in Chat; both work. Connect-once and non-admin access: pass.
- FR-04 live spot-check: not testable on dev (owner 2026-11-25, `notes/decisions.md`); covered by the automated tests.
- Still to check: resolving items (one per action type, with a because rationale), a Chat resolve, the routing eval, widget-frame console errors, the Console smoke afterwards, NFR-01 (after the deploy carrying #3146/#3152/#3161) and the runbook re-run.

## Run 3: non-admin test user, 2026-11-25 ~21:00–21:40Z (owner report + App Insights)
- **Cowork resolve (Create budget, Assign Task, Add To Do, Assign Work; "Targeted Protein Degradation Patent Application").** The first Confirm showed "The decision may not have been recorded"; Try again finished at once.
  - Server: `spaarke_complete_decision` at 21:09:27Z took **26,924 ms**, outcome ok. The decision WAS recorded on the first attempt; the Copilot host gave up waiting before the answer came back (the widget sets no timeout of its own).
  - Retry at 21:09:57Z: 697 ms, outcome ok, 13 reads and **0 writes**: the server-side replay (idempotency key) answered. One Decision Record, no duplicate writes or email. The safety path worked as designed.
  - Where the 27 s went (one call): 113 SDK (Organization.svc) calls, 13.3 s; 51 caller-access calls on `systemusers(…)`, 5.1 s; ~40 uncached `EntityDefinitions` metadata reads, ~3.5 s; four writes (budget, event, to-do, work assignment); then in the same request a notification email (Key Vault, token, `sendMail`, sent-items read, SPE archive PUT, ~3 s) and two Azure OpenAI calls (~1 s).
  - **NFR-01 complete target 15 s: missed (26.9 s), and close to the 30 s hard bound.** The 30 s bound is not safe while follow-ups run inside the request.
- **Chat.** "what decisions do i have open in Spaarke" did not call the tool (see `routing-eval.md` "Off-sheet miss"): the old spike plugin is still connected and the model read "open decisions" as Decision Records.
- **Routing eval:** 15 / 15 targets, controls 0 / 5 confirmed (16 unclear). `routing-eval.md`.
- **Console smoke after the runs:** pass (owner).
- **Owner UX feedback (widget row card and wizard; shared components, so the Console too):**
  - The wizard's first step leads with a "What was found" heading; the finding itself ("Matter has no active budget") should lead, with no title-level "What was found" heading.
  - The row card's first line should be the finding ("Matter has no budget"), the second line the record name and number.
- **Timings seen (before the NFR-01 fixes reached dev):** show 3.1–6.5 s, page 1.5–3.3 s, plan 3.3–4.6 s, lookup 0.42–0.54 s, complete 26.9 s (n=1).

## Run 4: mcp-r1 in the browser pane, 2026-11-30 ~16:52–16:58Z (dev BFF `e3f9a78279`, Origin check Enforce)
- Signed in as the owner (on the owner's say-so, 2026-11-30). Read-only: nothing was resolved or saved.
- **Cowork** ("Use Spaarke MCP to show my invoice decisions"): 11 invoice decisions out of 37 total, by category; one privileged item shown only as "1 privileged items — open to review" (FR-04 wording live); the answer says decisions are made in Invoice Review or the Console. Cowork renders "Invoice Review" as text, not a link.
- **Copilot Chat** ("Show my Spaarke invoice decisions"): the widget rendered (Decide lane, counts 37 / 11 / 0 / 26 / 0), each billing item with "Open in Invoice Review". The model's table links go to `main.aspx?pagetype=webresource&webresourceName=sprk_invoicereviewpage&data=invoiceId=<guid>` on the dev org.
- **Billing item opens Invoice Review:** clicking "Open in Invoice Review" in the widget made the host open a window on the dev Dataverse org (the widget's `openLink` was accepted). The browser pane blocks windows opened by automated clicks, so the final page load was not observed; one human click confirms it.
- Small text issue: "1 privileged items" (plural with 1). The phrase comes from the model-visible summary; noted for mcp-r2.

## Run 5: mcp-r1 in the browser pane, 2026-11-30 ~18:11–18:20Z (dev BFF `e3f9a78279`, Origin check Enforce) — 042 write checks
- **Who:** the owner's account, on the owner's go ("Run them, go given", then "Use my account", 2026-11-30). **The non-admin requirement was waived by the owner for this run**; Run 2 and Run 3 already covered the non-admin path.
- **Where:** Copilot Chat, "Show my Spaarke decisions to approve or rebudget". The widget listed 26 Approve or rebudget items, all "Matter has no active budget". Email-sending actions were not used (Assign Task was skipped every time).
- **Save 1, with a "because" reason:** "Integrated Intellectual Asset Management Patent". Create budget 10,000 USD with a reason, Assign Task skipped, a "because" typed on Confirm. The widget read back "Recorded · Judgement · 18:15:10Z · 25 other open items left". The decided view does not display the "because" text, so it was entered but not read back.
- **Save 2, two actions:** "Matter 123456.01 Word Add In 10-22-2026". Create budget 5,000 USD plus Add To Do (assignee picked through the lookup search; due 12/15/2026), a "because" on Confirm (checked in the box before recording). Recorded 18:19:55Z; the To Do appears under "Next steps created"; 24 items left.
- **Server timings (App Insights, "MCP tool … completed", all outcome ok):**

  | Tool | n | p50 | max | Target (p95) |
  |---|---|---|---|---|
  | show | 2 | 1,472 ms | 3,657 ms | 3 s: the max is over |
  | page | 4 | 1,000 ms | 1,516 ms | 3 s: met |
  | plan | 1 | 3,109 ms | 3,109 ms | 3 s: just over |
  | lookup | 2 | 475 ms | 503 ms | met |
  | complete (budget + To Do) | 1 | 7,123 ms | 7,123 ms | 15 s: met (Run 3: 26.9 s for four actions before the NFR-01 fixes; ontology-r1's four-action run on 2026-11-29: 13,990 ms) |

  The samples are too small for a real p95. They are recorded as observed, not as a pass.
- **Telemetry gap:** save 1's plan read and save ran (Kestrel's request counter on the same connection moved from `…3E` to `…52`, and the widget shows the record), but neither the requests nor the "MCP tool" traces reached App Insights. The BFF runs on one instance, nothing was sampled (itemCount = 1) and other traces in that window were ingested. Save 2's calls arrived within a minute.
- **Not done:** the 50-save run. Driving the sandboxed widget by screenshot takes about 25 browser actions per save, so 50 saves are not practical this way. That run needs a person, or a scripted MCP client.
- **UX seen:** the wizard now leads with the finding ("Matter has no active budget") as its heading, as the owner asked in Run 3. The row cards still showed the clipped rule name "Matter has n…" (F1, fixed by PR #3428, not yet deployed).

## Run 6: mcp-r1, 2026-12-01 ~02:15Z (dev BFF `a2ae130777`, contains #3448) — ISS-013 checks, read-only
- **Who:** the owner's account. Nothing saved.
- **Console (Claude in Chrome, owner's go; the in-app pane's Console never gets a BFF token):** both lanes load collapsed, although the old `spaarke.worklist.laneOpen` value ("Decide open") is still in localStorage. Selecting Invoice decisions keeps the Assistant summary shown and the list collapsed. **Pass.** The first load ran the old bundle: the cached web-resource stamp `{639315755350000135}` (the 2026-11-29 18:58Z publish) served the old file until a hard reload gave `{639316858300000135}`. People may need a hard reload after a Console deploy.
- **Copilot Chat (browser pane):** "Show my Spaarke decisions about invoices". The Decide lane shows only the cards, with no Show items toggle. Selecting Invoice decisions and pressing Start review shows "Reviewing 1 of 9" (13 items on 9 invoices) and asks the host to open the dev Invoice Review page. The pane blocks that pop-up because it was not a user click; Run 4 already verified the link. Review stopped. **Pass.**

## Close (2026-12-01, owner: "Waive and close 042")

042 is closed on Runs 3–6. Against its acceptance criteria:

| Criterion | Result |
|---|---|
| Non-admin connects once, resolves lookup-bearing actions in Cowork | Pass: Runs 2–3 (Create budget, Assign Task, Add To Do, Assign Work). Set firm is an Invoice Review action, so it is not in the Decide lane. Send budget inquiry was not run (it needs an email-raised item). |
| Resolve in Copilot Chat, record id recorded | Pass: Run 5, two saves (as the owner; the non-admin rule was waived for that run). |
| Direct prompt calls `spaarke_show_decisions`; routing eval recorded | Pass: Run 1 and Run 3 (15 / 15 targets). |
| "Because" reason reaches the Decision Record | Entered in Run 5. The decided view does not show it, so it is not read back in the widget. |
| Billing item offers only Invoice Review; FR-04 marker | Pass: Runs 4 and 6 (billing); Run 4 shows the privileged count wording live. |
| NFR-01 p95 over 50 calls per tool | **Waived by the owner.** Small samples only: Run 5's table and Run 3's timings. show (max 3.7 s) and plan (3.1 s) are just over 3 s; complete 7.1 s against 15 s. |
| Runbook exists, no secret; second admin or clean re-run reproduces it | Runbook exists (task 052 notes). **The re-run was not done** (success criterion 11). Owner 2026-12-01: it still has to be tested, later; the runbook was reviewed against the latest project findings the same day. |
| Console smoke after the runs | Pass: Run 3 (owner) and Run 6. |

Still open from these runs: save 1's missing App Insights telemetry (Run 5).
