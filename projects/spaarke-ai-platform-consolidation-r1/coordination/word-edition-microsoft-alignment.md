# Word edition vs Microsoft Copilot for legal: alignment review

> Written 2026-11-30 for the owner ("anything we provide is intended to be additive and not conflict with what Microsoft has built and will build"). It reviews the accelerator's proposal `C:\code_files\spaarke-wt-spaarke-legal-ai-accelerator-r1\projects\spaarke-legal-ai-accelerator-r1\notes\word-edition-design.md`.
> Microsoft sources were checked 2026-11-30. Detail and every link: `.claude/agent-memory/researcher/word-legal-review-skill-ms-alignment-2026-11-30.md`.
> Status: **decided 2026-11-30 (reported by acclerator-r1, commit 6de4209d62): the owner chose the full Word review (accelerator `word-edition-design.md` §4), not the check-and-apply repositioning below.** Protocol rule 4.2 is withdrawn for Word. The routing risk in §3 is carried into WP-10 (Legal plugin on and off, same prompts, record which skill runs and whether a document can get two redlines). This note stays as the Microsoft facts. D-A13 (specialist) is still to be reconciled with this decision.

## 1. What Microsoft ships in Word today

- **Microsoft Copilot for legal** has two plugins, Word and Cowork. The Word plugin is **on by default** in Word desktop (Windows). General availability rolls out mid-October to mid-December 2026 (MC1509799; Learn "Manage Copilot for legal", 2026-10-13). The older Legal Agent is retired.
- In Word it does three things: **Review contract** against a **.docx playbook**, which it splits into topics the user can edit; **Edit contract**, as native tracked changes "tuned to resemble those of a legal professional"; and **Draft new contract**. It invokes itself when Copilot detects a legal document.
- Playbooks come in only as an uploaded or attached .docx. There is no playbook API, MCP route or organisation library. Saved playbooks are per user, and topic IDs are dropped on import.
- Plain Copilot in Word also writes tracked changes and comments (GA mid-2026, Windows and Mac).
- Microsoft says the Word legal plugin brings "partner-built plugins directly into Word" (blog, October 2026). It has published no partner mechanism for it yet.
- Microsoft documents **no** rule for which skill runs in Word when two can do the same job. In Cowork the documented rule is that "the agent determines which skill to use". Copilot running Office.js supplied by a skill, which the proposal depends on, is **undocumented**. Our WP-5 and WP-6 tests found it works, but Microsoft could change it.

## 2. Where the proposal sits

| | Microsoft Word legal plugin | Proposed `nda-review-word` |
|---|---|---|
| Job | Review a contract against a playbook and redline it | The same |
| Where | Word desktop, on by default, invokes itself | Word desktop, through a plugin skill |
| Playbook | .docx upload; compromise positions and topic IDs lost on import | Spaarke playbook with versions, positions and topic IDs |
| Edit safety | Promises formatting; in our W4 run it deleted two sections, broke numbering and made 4 unwarranted edits | Fixed applier: all-or-nothing matching, never deletes a heading or numbered section, "Intentionally Omitted" |
| Comments | Name neither the playbook nor the topic | `[Topic ID] reason (Spaarke playbook vN)` |

So the proposal is **not additive as written**. It does the same job as Microsoft, in the same app, triggered by the same requests ("review this NDA", "redline this"). That is exactly what rule 4.2 and D-A13 were written to avoid. It is additive only in the four places Microsoft doesn't reach: governed positions, structural safety, playbook fidelity (fallbacks pass) and traceable comments.

## 3. Risks if we build it as proposed

1. **Routing is not ours to control.** With Microsoft's plugin on by default, "review this NDA" may run Microsoft's review, ours, or both. The result could be two sets of tracked changes on one document.
2. **It rests on undocumented behaviour.** Skill-supplied Office.js may be tightened or removed without notice. The proposal's fallback is required, but it doesn't remove the risk.
3. **It may be overtaken.** Microsoft is tuning its redlines from live usage. The structural faults that justify our skill are exactly what its next release is likely to fix.
4. **Store policy.** A public listing would need "differentiated value beyond native Copilot", which would be tested against Microsoft's own legal plugin.

## 4. Recommendation: proceed, repositioned to be additive

Go ahead with Word work, on these conditions:

1. **Lead with Microsoft, supply Spaarke positions.** Microsoft's review stays the default in Word (rule 4.2 stands). Spaarke's job there is to give it the right playbook: a generated .docx playbook from the Spaarke library, versioned and including fallbacks. That is the "Word playbook" tier the accelerator already tested.
2. **Make the Spaarke Word skill do a different job, not a rival review.** It should **check and apply**: verify a redline (Microsoft's or a person's) against the Spaarke playbook, and apply an **approved** edit plan with the structure-safe applier. Name it for that job (for example `spaarke-nda-redline-check`), use explicit invocation only (`/` or a chip), and write its description so it does not match "review this contract". It hands off to Microsoft's review for the first pass.
3. **Test routing before building.** Extend WP-10: run with Microsoft's Legal plugin on and off, give the same prompts to both, and record which skill runs and whether a document can end up with two redlines. If routing can't be kept clean, don't ship the Word skill.
4. **Track the partner route.** If Microsoft publishes how partner plugins plug into its Word legal experience, or a playbook API, move Spaarke's positions there, and re-check whether the Word skill is still needed.
5. **Decide it with D-A13.** Both projects assume "Microsoft-first". This review keeps that assumption and adds one allowed exception: verification and structure-safe apply. That is a "deterministic verification" differentiator, which the specialist programme already allows.

## 5. Owner decisions

1. Accept the repositioning in §4: Microsoft's review stays first, and the Spaarke Word skill is check-and-apply only, explicitly invoked?
2. Run the extended routing test (WP-10 with Legal on and off) before any build?
3. Close D-A13 the same way, Microsoft-first plus the verification exception?
