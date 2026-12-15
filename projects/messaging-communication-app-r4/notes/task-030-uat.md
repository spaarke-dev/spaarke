# Task 030 — attachments: deploy request and UAT on dev

Started 2026-12-15, after dev BFF build 89 (884d3aa147, master 098dd79cd6 incl. #3880 / PR #4320) passed uac-r2's 30-minute gate.

## Step 1 — on master (SHAs)

| Task | Evidence |
|---|---|
| 004 BFF caller | PR #4010, merge 186b3207c3 (commit 6c55671911) |
| 005 secure-source rule | in #4010 (db1c3459ae, 66afbee208, ...) |
| 011–013 three hosts | f9b4a81f42 "tasks 011-013 — open and attach in the three conversation hosts" |
| #3880 filing | PR #4320, 396ea25d18 |

## Step 3 — what dev runs

| Host | Build | Contains the attach code? |
|---|---|---|
| BFF | 89, 884d3aa147 (live 16:51:09Z, GATE PASS) | yes: 186b3207c3 and 396ea25d18 are ancestors of 098dd79cd6 |
| Conversation Panel PCF | 1.18.16 (284ee8c530), live since 2026-12-10 | yes: f9b4a81f42 is an ancestor |
| SpaarkeAi Console (workspace widget) | `sprk_spaarkeai`, modified 2026-12-15 11:00 | yes: served bundle (6,642,150 bytes) has the flag reader (`messageAttachments` x1, `onUploadLocalAttachment` x27) |
| Conversation code page | `sprk_communicationconversationpage.html`, modified 2026-12-07 02:53 | **no**: predates f9b4a81f42 (2026-12-08); served page has neither string. Needs a deploy from master |

Gate: `GET https://spaarke-bff-dev.azurewebsites.net/api/config` answers `featureFlags: {}` (2026-12-15), so Attach is hidden in every host.
Switching it on = App Service setting `PublicConfig__FeatureFlags__messageAttachments=true` (restart); needs the owner's go here.

## Step 2 — deploy request

2026-12-15: asked uac-r2 whether the Console and the code page contain f9b4a81f42; a deploy request if not. No PCF hand-over needed (1.18.16 is live and contains the code).

2026-12-15 uac-r2's reply: it deploys only the BFF; host deploys are this project's (owner go here, exact SHA). It sets the flag itself after the owner's go in ITS session. This conflicts with project CLAUDE.md §5 (no deploys from this project's sessions) — POML escalation trigger 1 fired; escalated to the owner.

Gate ON 2026-12-15 17:48:31Z: uac-r2 set PublicConfig__FeatureFlags__messageAttachments=true on spaarke-bff-dev with the owners go given in uac-r2s session (build 89 unchanged). Verified from here: GET /api/config returns featureFlags {"messageAttachments":true}. Rollback: ask uac-r2 to remove the setting.

## UAT evidence

(pending)

No deploy command has been run from this session.