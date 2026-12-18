# Issue 4352: 14 more draft rules left out of a full cut than in 2027.Q1-full-draft2

Date: 2026-12-17. Branch `work/spaarke-rules-engine-r1-drafts4352` (from master `9b1ac1975b`).

## Result

The 14 are not a content or analyzer regression. They are an invocation difference: the run that found 20 exclusions did not pass `--updatable-field asset.dates.expiry`, which the 2027.Q1-full-draft2 cut used (RELEASE-NOTES "Rebuild"). Without the allow-list, the validator reports RV057 ("The field allow-list was not supplied") on every draft that has an `UpdateField` outcome, and `assemble` left each such draft out as `error-findings`.

| Count | 2027.Q1-full-draft2 (committed) | master, with the flag | master, without the flag (issue) |
|---|---|---|---|
| Curated + drafts included | 46 + 1,445 | 46 + 1,445 | 46 + 1,431 |
| Excluded `error-findings` | 6 | 6 | 20 |
| Excluded `superseded` / `deferred-u14` | 27 / 14 | 27 / 14 | 27 / 14 |

Reproduced on master `9b1ac1975b` and on `a966d2b59d` (the commit the issue names): both give 1,445 included / 6 error-findings with the flag and 1,431 / 20 without it. With the flag, the per-rule status and reason of all 1,492 drafts equal the committed draft2 `coverage.json`. No content or analyzer commit between the draft2 cut (`563592fb7c`) and master changed the outcome (606b added the optional `stage` field to the schema and to the rules; it excludes nothing).

## The 14 newly excluded drafts (all RV057, disposition: not a defect)

Each has one `UpdateField` outcome writing `asset.dates.expiry`.

| Rule | Finding | Cause | Disposition |
|---|---|---|---|
| HT-DES-D3097 | RV057 | flag not passed | none needed; included with the flag |
| IL-DES-D3745 | RV057 | flag not passed | same |
| KZ-DES-D3439 | RV057 | flag not passed | same |
| LB-DES-D3088 | RV057 | flag not passed | same |
| MC-DES-D3090 | RV057 | flag not passed | same |
| MU-DES-D3085 | RV057 | flag not passed | same |
| MULTI-DES-D2963 | RV057 | flag not passed | same |
| MULTI-DES-D3079 | RV057 | flag not passed | same |
| MULTI-DES-D3080 | RV057 | flag not passed | same |
| MULTI-DES-D3083 | RV057 | flag not passed | same |
| MULTI-DES-D3087 | RV057 | flag not passed | same |
| MULTI-DES-D3091 | RV057 | flag not passed | same |
| PK-DES-D3089 | RV057 | flag not passed | same |
| WO-PAT-D3317 | RV057 | flag not passed | same |

IL-DES-D3743 and IL-DES-D3744 also gain an RV057 without the flag; they were already excluded (SA231) and stay so.

## What was fixed (cause: `assemble` hid the omission)

`assemble` treated RV057 like a rule defect: it dropped the draft and recorded an "error finding" on the rule, with no sign that the run itself was incomplete. Now an RV057 error anywhere stops the run (exit 1, "Assembly stopped", "No coverage report was written"), as an error on curated content already does. `DraftAssembler.Assemble` in `src/server/tools/Spaarke.Rules.Cli/Drafts/DraftAssembler.cs`. The README's `assemble` row names the flag.

Test: `AssembleCommandTests.Assemble_WithoutTheFieldAllowList_StopsInsteadOfLeavingDraftsOut` (a draft with a `FieldDerivation` rule: without the flag exit 1 and RV057 and no coverage file; with it exit 0 and the draft included). Seeded: with the fix reverted the test fails (the run exits 0 and leaves the draft out, as in the issue); fix restored byte-equal.

## Still excluded as errors (6, unchanged since draft2; needs the owner)

| Rule | Finding | Needs |
|---|---|---|
| CN-DES-L3753, CN-PAT-L1400, CN-PAT-L1402, CN-UM-L3754 | SA123: member t4 takes its date from a member (t2 or t3) that is itself anchored on another member | A legal reading: which date the CN member t4 anchors on (task 203 generator hand-off, see task-213 note). Not edited. |
| IL-DES-D3743, IL-DES-D3744 | SA231: both write a different expiry date for the same right | A choice between two expiry readings for Israel designs. Not edited. |

## The cut command

For the next full cut, `assemble` and `build-bundle` both need `--updatable-field asset.dates.expiry` (the draft2 RELEASE-NOTES commands already have it). Note the committed `content/docketing/migration/reports/coverage.json` is a separate local report and is not part of this.
