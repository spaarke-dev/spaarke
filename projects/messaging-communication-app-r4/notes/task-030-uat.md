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
| BFF | 94, 68a98ce725 (live 2026-12-21 20:16:47Z, GATE PASS; carries #4314 fdddc903f8; vs 93 only a logging argument in EmailDocumentFilingMirror (#4411); attach gate still ON; rollback 93) — earlier 93 (a985d19539), 92 (80ad7015c0), 91 (60a033bfa1), 90 (573d0f6953), 89 (884d3aa147) | yes: 186b3207c3 and 396ea25d18 are ancestors of 098dd79cd6 |
| Conversation Panel PCF | 1.18.16 (284ee8c530), live since 2026-12-10 | yes: f9b4a81f42 is an ancestor |
| SpaarkeAi Console (workspace widget) | `sprk_spaarkeai`, modified 2026-12-15 11:00 | yes: served bundle (6,642,150 bytes) has the flag reader (`messageAttachments` x1, `onUploadLocalAttachment` x27) |
| Conversation code page | `sprk_communicationconversationpage.html`, modified 2026-12-07 02:53 | was **no** (predated f9b4a81f42); **deployed 2026-12-15 20:23:39Z** from origin/master 02cf5ef66a (page + shared libs identical to 098dd79cd6): live copy byte-identical to the build (1,553,008 bytes), `messageAttachments` present |

Gate: `GET https://spaarke-bff-dev.azurewebsites.net/api/config` answers `featureFlags: {}` (2026-12-15), so Attach is hidden in every host.
Switching it on = App Service setting `PublicConfig__FeatureFlags__messageAttachments=true` (restart); needs the owner's go here.

## Step 2 — deploy request

2026-12-15: asked uac-r2 whether the Console and the code page contain f9b4a81f42; a deploy request if not. No PCF hand-over needed (1.18.16 is live and contains the code).

2026-12-15 uac-r2's reply: it deploys only the BFF; host deploys are this project's (owner go here, exact SHA). It sets the flag itself after the owner's go in ITS session. This conflicts with project CLAUDE.md §5 (no deploys from this project's sessions) — POML escalation trigger 1 fired; escalated to the owner.

Gate ON 2026-12-15 17:48:31Z: uac-r2 set PublicConfig__FeatureFlags__messageAttachments=true on spaarke-bff-dev with the owners go given in uac-r2s session (build 89 unchanged). Verified from here: GET /api/config returns featureFlags {"messageAttachments":true}. Rollback: ask uac-r2 to remove the setting.

## UAT evidence

(pending)

Code page deploy — ONE-TIME EXCEPTION to project CLAUDE.md §5 (no deploys from this project's sessions), owner go given in this session 2026-12-15 ("Deploy it from here"), after uac-r2 said host deploys are not its job. Built with the code-page-deploy procedure (shared @spaarke/auth and @spaarke/ui-components rebuilt, Vite cache cleared, `npm run build`), uploaded and published with `scripts/Deploy-WebResourceInline.ps1` to web resource 4529e3ae-3c85-f111-8076-7ced8ddc4a05. Rollback: redeploy the previous page build. No other deploy has been run from this session; the exception covers only this page.