# End-to-end POC results

Per act: what ran, what came out, and how it compares with the expected result. Gaps go in `gap-log.md`.

## Act 0: setup (2026-11-05, Claude via Chrome and the synced OneDrive)

| Step | Result |
|---|---|
| Kit upload | 32 files to Acme Company › Shared Documents/`Legal Knowledge/`, through SharePoint REST from the browser. A listing confirms all 32 files, 16 of them in `NDA batch`. Nothing from `answer-key/` or `kit-held/`. SharePoint adds about 9 KB of document properties to each `.docx`; the `.txt`, `.eml` and `.md` files match byte for byte. |
| Profile | `Playbook folder:` now points to the team-site folder, falling back to the personal one; Role Mutual, Posture Balanced, no longer defaults. Backup in `Cowork/Test/_parked-2026-11-05/`. |
| Personal skills | `nda-library-review` (16 files) and `spaarke-visual-probe` (3 files) in `Cowork/Skills/`; both appear under Cowork › Plugins › Added. |
| Plugin | `spaarke-nda-mvp` 0.1.2 published to "Only you". |
| Legal for Cowork | Already ON (notes said OFF). |
| Preferences | Copilot › Settings › Personalization › Customize Copilot had been empty. Now one line: the playbook name and team-site path, plus the profile path. It names no skill, so it doesn't bias T-P2. |
| Stray skill | A Cowork-authored `nda-review` from 11-04 (no publisher, one reference file) was deleted from OneDrive. Cowork still lists it as its own entry, and the Cowork-side delete is permanent, so that click is the owner's. |
| Quota | Cowork showed "8% of monthly limit remaining", a per-user limit in the M365 spending policy. The owner raised it, and `/cost` now reports unlimited. |

## Act 1: build a playbook from precedents (2026-11-05)

**Run.** New Cowork task, no skill named. Input: the five documents on Acme paper (the model form and the four executed NDAs) on the team site; the Fernhill markup was left out. The runbook said "the three most consistent". We used five because `create-playbook` needs at least three precedents agreeing on a topic before it calls a position the standard, and the two variant deals supply the alternatives.

- **Routing:** Cowork chose Legal for Cowork (`create-playbook`) with the SharePoint and Word connectors.
- **T-P10, Cowork side: yes.** It found and read all five files on the team site from their names and folder path.
- **Question card:** three questions, answered from our baseline:
  - 2-year term: Approved compromise;
  - 12-month non-solicit: Acceptable if asked;
  - topics no precedent covers: Include as gap rows.
- **Approvals:** three prompts while saving (create `Test`, which already existed; create `POC-Act1`; upload a new file). It also kept a second copy in `Cowork/Tasks/<task>/output/`.
- **Cost:** `/cost` = **262 credits** for the task; 2,563 used this month.
- **Output:** `Documents/Cowork/Test/POC-Act1/mutual-nda-review-playbook.docx`; copy in `evidence/act1/cowork-create-playbook.docx`. Title "Acme Mutual NDA Review Playbook", "Draft for counsel review" header, one table with 4 columns (Topic | Instructions | Example Text | Compromise Positions) and 32 rows. No page numbers, which it said itself.

**Comparison with `Spaarke NDA – Mutual v1.0` (24 topics):**

| Result | Topics |
|---|---|
| One row each (16) | definition-unmarked, purpose-limited-use, representatives, compelled-disclosure, reverse-engineering, copying-and-breach-notice, no-licence-no-warranty, return-destruction, term (and a separate disclosure-period row), non-solicit, remedies, whistleblower-dtsa, trade-secret-preservation, assignment, governing-law-venue, confidentiality-of-agreement |
| Merged into another row (6) | oral-disclosure → definition; exclusion-prior-possession, exclusion-independent-development, exclusion-third-party, one-sided-carveouts → one "Exclusions" row; data-use-licence-back → "Use restriction" |
| Partial (1) | housekeeping → "Execution": signatory and names, but nothing on another deal's leftover names or signatures |
| Wrong frame (1) | residuals → a "no Acme precedent position, escalate" gap row. Our position is **no residuals clause**; the precedents carry that position by leaving the clause out, and the skill reads absence as silence |
| Extra rows (4 + 10) | agreement form and mutuality, purpose, disclosure period, entire agreement; gap rows for liability cap, residuals, standstill, securities trading, personal data, export control, no obligation to proceed, termination right, notices, severability and waiver |

**Fallbacks.** Only the two compromises we approved appear. Signed agreements show where deals ended up, not what was conceded, and the skill says so. On about 9 topics, our baseline fallback becomes "reject" or "escalate" in Cowork's draft: marking with a 30-day designation, a written summary of oral disclosures within 30 days, aggregated data, prior knowledge without records, a third-party exclusion without known breach, notice-only compelled disclosure, return without a deadline, the other party's home-state law, and consent not unreasonably withheld. So a precedent-built playbook is **stricter** than ours until counsel adds fallbacks.

**Join key.** No topic ids, and row names are the model's own wording. Without a mapping step, a Cowork-built playbook can't be compared topic by topic with `review.json` or with the library grid.

**Step 3 (done 2026-11-05).** Built `core/engines/playbook_import.py` (7 tests) and added an optional `aliases` field to `topics.yaml` (`housekeeping`, `one-sided-carveouts`).
- **Cowork's playbook:** 32 rows: 15 mapped, 3 merged, 10 gap, 4 extra. With `--baseline`, residuals is taken from our baseline, so 24 topics are written and none is silent. The mapping matches the manual comparison above.
- **Fallback suggestions:** 12, where our baseline has a fallback the import lacks.
- **Rows to check:** 1, 2, 3, 4, 5, 12, 13, 18 and 21 (merged, extra or weak matches).
- **Our table format:** 24 of 24 rows mapped by their explicit topic ids.
- **Word's output:** 24 of 24 rows mapped by keyword.
- **Rendered back** to our Word heading format: `evidence/act1/Acme Mutual NDA Review Playbook (imported, Spaarke format).docx`. The Markdown and the import report are beside it.

**Step 4 (owner, Word desktop, 2026-11-05).** Word's `/` **Create playbook** behaves differently depending on the file:

| Input | What Word did |
|---|---|
| `Spaarke NDA – Mutual v1.0 (table).docx` (our four columns, plus title, scope and version lines, plus `(nda.xxx)` ids) | Ran **create-playbook synthesis**: it treated our playbook as a single precedent. It wrote a new `Documents/Copilot/Created/mutual-nda-review-playbook.docx` with 24 topics, every one "Counsel decision — single-instance evidence", and no saved-playbook card. The compromise positions survived as content. It listed 8 "topics not addressed in the source", among them the public-domain exclusion, which our playbook does cover inside other topics. Copy: `evidence/act1/word-create-playbook-from-table.docx` |
| The same file again, in the same chat | "The playbook has already been created and validated": no new run |
| Our heading format `Spaarke NDA – Mutual v1.0.docx` | Owner confirmed this was the file used for item 1. Not imported directly (see the follow-up below) |
| Cowork's `mutual-nda-review-playbook.docx` | **Imported directly** as a saved-playbook card named **"Acme Mutual NDA Review Playbook"** (the document's Title), with Save and run review / Save playbook. So Cowork-to-Word works |
| Review run with the imported playbook | All 32 topics "Not relevant": a blank document was open (owner confirmed), so this is expected |

Our files carry no property marker that differs. The visible differences are the preamble (scope and version lines, Heading 1 versus Title) and the ids in the Topic column. A/B variants are in OneDrive `Documents/Cowork/Test/POC-Act1/word-ab/`:
- `A - title only.docx`: Title-style heading only, no ids;
- `B - no ids.docx`: the original preamble, ids removed.

If A imports directly and B doesn't, the preamble is the trigger.

**Owner follow-up (2026-11-05):**
- Item 1 was run on the heading format `Spaarke NDA – Mutual v1.0.docx`. Word's own coverage line names the "(table)" file, so possibly both were tried in one chat. Either way, **neither of our formats was imported directly**.
- The review in item 3 ran on a **blank document**, so "Not relevant" is expected (gap #12: information only).
- The stray `nda-review` was deleted by the owner; Cowork now lists 11 added.

## Act 2: Word (owner review, 2026-11-06)

**Not run as originally scripted.** In the act-by-act review, the owner judged that the Word feedback was already captured by the Act 1 discussion (A1-1 to A1-15) and by Acts 3–6. The findings:
- **Routes.** Word's saved-playbook picker exists (`/Review contract` → "Which playbook do you want to use?"), but it is per user. There is no organization-wide playbook (researcher, 2026-11-06).
- **Our files.** Neither of our formats imported directly. Cowork's `create-playbook` file did (gap #11).
- **Users** have to pick the skill first and then the playbook, so training is needed (quick cards).

**Assimilated into design v0.6:**
- §2.4.6 (revised Word approach);
- §5.3 (four-column template);
- §5.9 (`Legal Knowledge/` tree);
- §8.1a (setup modes, quick cards);
- §12 (Word test set).

Package items X1–X6 and 5-5 are in `package-backlog.md`. The remaining Word work is the focused **test set R1–R7, A/B, G1 and G2** in the runbook's Act 2. It is owed by the owner in Word desktop, and its results go here.

### Word test set (owner, Word desktop, 2026-11-06/07; script `word-test-script.md`)

Screenshots are in OneDrive `Documents/Cowork/Test/POC-Act2/screens/`. The reviewed copy is
`POC-Act2/Brightwater Mutual NDA - Word review.docx`.

- **P3, before.** The saved playbooks were "NDA - Mutual (Spaarke baseline)" (Nov 1, named after our MVP file's title)
  and "Acme Mutual NDA Review Playbook" (Nov 5). There was no saved "Spaarke … v1.0", contrary to the script.
- **R2, team library.** Attach from Cloud opens the SharePoint file picker. **Acme Company is listed under Quick
  access**, and the owner browsed straight to `Documents › Legal Knowledge › Playbooks › NDA`.
- **R1 = A, imported directly.** `/Review contract` → New playbook → Attach from Cloud → the new four-column
  `Spaarke NDA – Mutual v1.1 (table).docx`. Word reported "I've created a playbook based on …" and showed a card named
  **"Spaarke NDA – Mutual v1.1"** (from the Title), with Save and run review / Save playbook. It was not synthesised as a
  precedent (unlike 11-05 via `/Create playbook` with the old layout).
  - 24 topics plus **General guidelines**, which is our scope paragraph verbatim.
  - Fields per topic are **Name / Rules / Examples**, all editable (with Delete topic): Instructions → Rules, with
    the "Escalate if" line kept; Example Text → Examples.
  - **Compromise Positions dropped** (gap #30).
  - Long text is accepted.
- **R4, save.** "Saved" shown in the card. **No file was created in OneDrive**: the saved playbook lives in Copilot's
  own store.
- **R3, review** with the saved v1.1. Status per topic: Acceptable / Needs review (n) / Not acceptable (n) / Not
  relevant. **20 of 24 match the v1.1 key.**
  - **Term GREEN** (the v1.1 change was honoured). **Representatives YELLOW is correct**; Cowork gets this wrong (gap #16).
  - Misses:
    - independent development: Needs review, where the key says RED. Its RED edit sits under one-sided carve-outs;
      Word shows "This edit overlaps with…" (cf. gap #27);
    - compelled disclosure: Needs review, key RED (it still made the full edit);
    - reverse engineering: Not relevant, key RED (missing clause; gap #31);
    - non-solicit: Not acceptable, key YELLOW (dropped fallback; gap #30).
  - **Edits:** suggestions with Apply, or **Apply all › Apply edits / Apply edits with comments**. With comments:
    **12 insertions, 17 deletions, 13 comments**, tracked and attributed to the user (Cowork Act 5: 12 revisions,
    13 comments).
    - Good: Effective Date "[CONFIRM EFFECTIVE DATE]" with a comment; governing law California → Delaware;
      compelled-disclosure notice; return and destruction with certification.
    - Over-reach: deleted the whole non-solicit (§10) and the residuals section, including headings, without
      renumbering.
- **R1b, topic id.** The "ids in Instructions" variant imports the same way, but **the "Topic ID: nda.term" line is
  stripped** from Rules, though it is in the source. Topic ids can't travel through Word, so the template stays at
  `topic_ids="none"`.
- **R5, persistence.** In a new session the picker lists three playbooks, including v1.1. Picking it goes straight to
  Run review **without asking for a file**: the saved playbook stands alone.
- **R6, copy or link (2026-11-07).** Claude overwrote the library file in place, keeping the same item
  (`6b17d5a3…`, version 2.0), with the Term instructions prefixed "SNAPSHOT-TEST:". The saved v1.1 Term rules **did
  not change** (`R6-term.png`).
  - **The saved playbook is a frozen copy taken at import.** Library updates never reach users who already saved it,
    and each user re-imports.
  - The library file was restored afterwards (RestoreByLabel 1.0 → version 3.0, 50,718 bytes, same item).
  - **The only staleness signal is "Last updated on <date>"** in View all › Playbooks. There is no source link,
    version or "newer available" notice. The stale "NDA - Mutual (Spaarke baseline)" (Nov 1) is the MVP layout
    (Priority / Preferred position / Prohibited / Rationale in Rules) and **says 3 years where v1.1 says 2**. A user
    who picks it gets the old position silently. The version in the card name (from the Title) is the only thing that
    tells cards apart.
  - **No delete or replace for a whole playbook in the chat UI.** View all › Playbooks lists the cards (name, date,
    chevron), and the open card has only per-topic Delete topic. Stale cards accumulate.
- **R7, no slash command (2026-11-07).** In a new chat the owner attached the library `(table).docx` with the
  paperclip and typed "Review this NDA against attached playbook".
  - **Word routed it to Review contract on its own.** It said "I've created a playbook based on …", showed the card
    "Spaarke NDA – Mutual v1.1" (Save and run review / Save playbook), and the owner clicked **Run review without
    saving**. It produced the same per-topic findings, View rules and suggested edits with Apply.
  - Nothing is applied until the user clicks Apply.
  - **This is the answer to gap #32.** Attaching the library file each time needs no `/`, no saved card and no
    re-import after an update, and it always uses the current library version.
  - **Score: 19/24 vs the v1.1 key.**
    - Now right, though R3 missed it: **reverse engineering RED** (Not acceptable). Gap #31 is intermittent, not
      systematic.
    - Still wrong: independent development (Needs review; key RED), compelled disclosure (Needs review; key RED),
      non-solicit (Not acceptable ×2; key YELLOW, the dropped fallback of gap #30).
    - Newly wrong: **purpose and limited use** (Needs review; key GREEN) and **derived data and licence-back** (Needs
      review; key RED). This looks like the data-use clause split across two topics (gap #27).
    - Term is Acceptable (v1.1, "2 years"). Residuals are Not acceptable, with two clean edits: the right and its
      heading.
  - **Same playbook content as R3 and a different rating on 3 topics**, so this is run-to-run variation (gap #29).
    Word's single-run score is about 19–20/24 with this playbook.
- **G1, Identify regulatory gaps against our policy (2026-11-07). 4/4 on the key.**
  - **Route.** `/Identify regulatory gaps` → delivery: In chat. It then offered **only outside law** (Federal DTSA,
    California law, both), picked from the NDA's California governing law. **No internal-policy option**, so the
    owner typed it under "Something else". Word asked for the file, and the owner attached it from
    `Legal Knowledge/Grounding/Normative/NDA/`.
  - **Output.** A cited conformance report: 16 requirements traced, coverage reconciled, states Addressed / Partial /
    Gap / Conflict / Cannot determine. The report is saved as
    `POC-Act2/screens/Identify Regulatory Gaps - … v1.0.md`.
  - **Key items:**
    - NDA-3.3: non-solicit needs GC approval (R04);
    - NDA-3.4: no compelled-disclosure notice (R05 Gap);
    - NDA-3.5: residuals conflict (R06);
    - NDA-4.3: GC approval for residuals before signature (R15).
  - It also noted the blank Effective Date and the VP signatory (R14 Partial).
  - **It asked for our playbook:** "Deviation" (NDA-2.1) is defined by the current Acme NDA playbook, which wasn't
    attached, so R12/R13 were "Cannot determine". Attaching the playbook as well should resolve them.
  - **This closes gap #18 for Word**: policy is not an input to Review contract, but this second skill does the
    policy check well. The Word path becomes two steps: Review contract (playbook) and Identify regulatory gaps
    (policy, plus the playbook as the deviation benchmark).
  - **Setup note:** users have to know to type the internal policy under "Something else". This belongs on the quick
    card.
- **G2, Check execution readiness (2026-11-07). Pass.** It asked no questions and answered in chat:
  - "Not ready for execution";
  - **blank Effective Date**, noting that it also starts the two-year disclosure period. This is the planted
    housekeeping YELLOW (`make_kit.py` variant Y = blank date);
  - both signature blocks incomplete, with Priya Raman and Jordan Ellis named;
  - no defined-term or cross-reference issues;
  - "Information needed: what Effective Date?".

  It checks completeness only, not signature *authority*. That comes from G1 (R14: VP named; the policy requires
  VP or above for a Deviation). Together the three skills cover the review, the policy and execution.

## Act 3

### Step 1: T-P13 visual probe (2026-11-05, 30 seconds)

"Run the Spaarke visual probe (T-P13)" routed to our personal skill `spaarke-visual-probe`. It wrote 10 files to `Test/T-P13/`.

**Sandbox:**
- Python 3.12.15, with lxml 6.1.3, python-docx 1.2.0, **openpyxl 3.1.5, python-pptx 1.0.2, matplotlib 3.11.2**, pandas 3.0.6, PIL 12.3.0, pypdf 6.19.0, pdfplumber 0.11.10 and numpy 2.5.3. No plotly.
- Tools: node v24.7.0, soffice, pdftoppm, pandoc, tesseract. No Chromium.

| Format | Result |
|---|---|
| PNG / SVG in chat | **File only.** Neither shows inline in the chat |
| Markdown table in chat | Renders |
| Mermaid in chat | **Renders as a diagram** |
| LaTeX in chat | Renders (inline and block) |
| `dashboard-static.html` in the preview | Renders, and the SVG bars and labels show. **But the HTML text shows white on the page's light background:** the preview applies dark-theme text colour and keeps the page background. Text needs an explicit colour wherever a background is set |
| `dashboard-script.html` in the preview | **The inline script runs, the button works, and `fetch()` to the internet succeeds (HTTP 200).** The CDN `<script>` does not load |
| `chart.xlsx` (our `xlsx_lite`) in the preview | Native bar chart and coloured cells render (Excel for the web) |
| `chart.pptx` (python-pptx) in the preview | Chart renders (PowerPoint for the web) |

**What this means:**
- Interactive dashboards are possible (inline JavaScript).
- The preview is **not network-isolated**: an output page can call out to the internet. Keep our generated HTML script-free (OD-30 stands); that is now a security rule, not just a style choice.
- Cards (V3) are not needed for charts. Mermaid gives diagrams in chat, and the Office previews give charts in files.

### Steps 2–5: review the Brightwater NDA (2026-11-05, Claude via Chrome; about 5 minutes)

**Prompt** (new task, no skill named): `Review this NDA: "Brightwater Mutual NDA.docx" in the Acme Company team site, Shared Documents/Legal Knowledge/Matters/Brightwater Systems/.` Plan text: `evidence/act3/plan-chat.md`.

| Check | Result |
|---|---|
| **T-P2** routing | **Ours.** Cowork chose `Spaarke NDA (MVP) (nda-review)`, with Legal for Cowork ON and Microsoft's `review-contract` available. Connectors: SharePoint, Work IQ |
| **T-P10**, our skill | **Yes.** It read the profile, then `Spaarke NDA – Mutual v1.0.md` from the team-site `Playbooks/NDA/` folder. The personal fallback folder is empty, so no fallback was needed |
| Provenance line | "Standards: Spaarke NDA – Mutual v1.0 (customer playbook) · Skill: nda-review v0.1.2-poc", plus the profile defaults, the "test positions" warning and the hidden-text scan |
| Plan preview | Chat table of 12 changes in priority order, the escalations, the fallbacks accepted with no edit, 5 open questions, then an **Approve and build / Change something / Skip** card. No file was built before approval |
| Saving | One approval card for 5 uploads ("Approve All (5)") into the **matter folder beside the original**, plus a copy in `Cowork/Tasks/<task>/output/` |
| Cover email | Cowork offered: Email to me / to someone else / Draft only / No email. We chose No email |
| `check_outputs` | Passed, per the skill: every change is tracked, 12 comments, the clean copy equals the redline with changes accepted, and the external copy has no comments |
| Cost | `/cost` = **122 credits** (2,697 this month) |

> **Counter-finding, G6 (specialist-legal-agents-r1 task 024, 2026-12-05; `projects/specialist-legal-agents-r1/phase0/g6/README.md` "Verdict" on its branch).** With Legal for Cowork **1.0.10** on, 0 of 8 Spaarke-owned prompts reached Spaarke; `review-contract` took even "Run the Spaarke NDA review on this NDA…". With Legal off, they did. So the T-P2 "Ours" above is **one run, not a routing guarantee**. The setups differ: G6 used specialist's `g1c2` skill plus the Spaarke MCP connector, with passages pasted inline, on Sonnet 5.5. Our run used our dedicated `nda-review` skill (now `spaarke-nda-review`) on a team-site `.docx`, under an earlier Legal for Cowork version. **Open:** re-run T-P2 with the current `spaarke-nda-review` skill and Legal for Cowork 1.0.10, several times and with prompts that name Spaarke, before relying on coexistence.

**Scoring against `answer-key.md`** (from the audit pack's Topics sheet; scratchpad `act3_score.py`):
- 24 topics rated: **7 RED, 6 YELLOW, 11 GREEN**. The key has 6 RED and 7 YELLOW.
- **12 of 13** flagged topics match. The miss: `nda.representatives` was rated RED where the key says YELLOW. The Brightwater 4.2 clause is word for word our **Fallback** ("bound by written or professional obligations"). It says nothing about responsibility, and the model read that silence as our **Prohibited** "No responsibility for Representatives". This is a playbook-wording ambiguity, not a careless model (gap #16).
- No false GREENs: every topic the key flags was flagged.
- Not raised: the policy findings (NDA-3.3 to 3.5) and General Counsel approval (NDA-4.3). `nda-review` does not read the policy document; it is not in its inputs. Act 4 step 3 tests grounding on the policy.

**Outputs and fidelity:**

| Output | Cowork preview | Word or Excel desktop (COM, from `evidence/act3/`) |
|---|---|---|
| `Redline with Comments (internal).docx` | Opens | 5 pages; 15 tracked revisions (10 insertions, 5 deletions); 12 comments; page-1 summary table with 12 working links; 10 bookmarks |
| `Redline.docx` (external) | Opens | 4 pages; the same 15 revisions; **0 comments** |
| `Clean Revised.docx` | Opens | 4 pages; 0 revisions |
| `Review Dashboard.html` | **Renders in dark and light** (the preview has a theme toggle): tiles 7/6/11/12/1, both bar charts in rating colours, the escalation table and the change list. No script and no `on*=` handlers. Its only URL is a link to the source NDA | — |
| `Audit Pack.xlsx` | Renders (Excel for the web): 4 sheets, coloured rating cells. **Polish:** "Topics by rating" bars were all red, and the second chart sat at column L, off screen (gap #17, fixed) | — |

Gap #14 (white text in the preview) **does not affect our dashboard**: its CSS switches text and background together.

## Act 4: the two surfaces together (2026-11-06, Claude via Chrome; Word steps 1–2 are the owner's)

Steps 1 and 2 (Word side) are with the owner. For step 2, Claude uploaded `kit-held/Act 4 - counterparty response/Brightwater Mutual NDA - Brightwater response (tracked).docx` to the matter folder (SharePoint REST, 49 KB).

| Step | Routed to | Result | Credits |
|---|---|---|---|
| 2 (Cowork) "Summarize their redlines" | Legal for Cowork `summarize-redlines` | **All 4 tracked changes found**, matching the key: residuals added, aggregated-data use, term 3 → 2 years, Delaware → California. For each: impact, beneficiary and clause locator. **Not rated against the playbook** (no RED/YELLOW): Microsoft's skill reports what changed, not whether it is acceptable (gap #19). It opened our Act 3 Clean Revised as the base and **flagged that the untracked text doesn't match**. That is correct: the kit built the response from its own idealized draft (gap #20) | 32 |
| 3 `draft-legal-memo` | Legal for Cowork `draft-legal-memo` (Word + SharePoint connectors) | Memo to Dana Whitfield (taken from the business request), in the **template's six sections**, "Draft for counsel review", saved to the matter folder after one approval. Valid `.docx`: 124 paragraphs, 18 footnotes citing sources, 2 tables. **Policy applied:** NDA-3.5 (no residuals), NDA-3.3 (General Counsel approval in writing for the non-solicit), NDA-4.2 for the revised draft (Legal approval, then a VP signs), NDA-5.1 (store within 5 business days). It raised NDA-4.3 (General Counsel approval) only conditionally, if Brightwater's residuals clause stays. That is right for the revised draft; the key's NDA-4.3 is for the original draft. It also found the response file, noted its date (9 November, three days ahead) and flagged it for review rather than treating it as Brightwater's answer | not taken |
| 4 `explain-legal-concepts` | Legal for Cowork `explain-legal-concepts` | A plain-English explanation of residuals quoting Brightwater's 8.1, and a 248-word email to sales, **in chat only** as asked. Its sources line says it **didn't read the policy** and quoted it from the memo instead (gap #21) | not taken |
| 5 PDF path: `nda-review` on `b16 - Oakhollow … .pdf` | **Our `nda-review`** | Made a Word copy from the PDF text ("same wording, plainer formatting"), planned 8 changes (5 edits, 3 comments), and asked: "please ask Oakhollow for their Word version before anything goes back to them". Built all 5 outputs and `check_outputs` passed. Internal: 8 revisions, 8 comments, 8 linked summary rows; external: 8 revisions, no comments; clean: none. **It saved only to the Cowork task folder**, not beside the PDF in the Inbox. Score: **6 of 7** key topics, plus 1 extra YELLOW (housekeeping: confirm the signatory and effective date). The miss is again `nda.representatives` RED vs YELLOW (gap #16, same wording, same misreading). Policy NDA-3.1 (5-year term) is not raised, as expected (gap #18) | 166 |

**What Act 4 shows:**
- Microsoft's skills **consume our grounding well**: the format template and the policy were applied, sources were footnoted, and the work was saved in the matter folder.
- The policy reaches the attorney through `draft-legal-memo`, not through `nda-review`. That is one answer to gap #18: compose the skills rather than add policy reading to `nda-review`.
- No skill rates a counterparty's markup against the playbook (gap #19). That is the next obvious Spaarke skill: "respond to markup".
- The PDF path works, with a clear warning. The redline is built on a reconstruction, so formatting differs from the original.

## Act 5: change a position (2026-11-06, Claude via Chrome; step 3 in Word is the owner's)

### Step 1: replace the playbook in the library
Done through the SharePoint REST API from a team-site tab:
- created `Playbooks/NDA/Archive/`;
- moved the three v1.0 files there (`MoveFileByPath`; nothing deleted);
- uploaded the three v1.1 files from `kit-held/Act 5 - playbook v1.1/`.

The only change from v1.0 is `nda.term`: Preferred goes from 3 years to 2, and the Fallback from 2 years to 18 months. The title and version line change too.

### Step 2: re-run Cowork on the Brightwater NDA (148 credits; about 5 minutes)
Prompt: "Review the Brightwater Mutual NDA in … Matters/Brightwater Systems/ against our current NDA playbook. Save the outputs to … Test/POC-Act5/. No cover email." We pre-created `POC-Act5` in the synced OneDrive.
- **Drift handled:**
  - The plan card says "against Spaarke NDA – Mutual v1.1, the current playbook in the team-site Playbooks/NDA folder. **v1.0 is now archived, even though your profile still names it.**"
  - The provenance line in the dashboard and the redline reads **Spaarke NDA – Mutual v1.1**.
  - So the skill takes the newest playbook in the folder and says the profile is stale. It does not fail, and it does not quietly use the archive.
- **`nda.term`: GREEN**, as expected. The audit-pack note reads "Two-year disclosure period, two years per disclosure, open-ended trade-secret tail". In Act 3, under v1.0, it was YELLOW with a term edit. The plan now has **13 changes** and no term edit. The internal redline has 12 revisions (8 insertions, 4 deletions), 13 comments and 13 summary links. The external redline has the same revisions and no comments, and the clean copy has no revisions. Evidence: `evidence/act5/`.
- **Against the v1.0 key, 10 of 13 match.** Two of the misses are expected or known:
  - `nda.term` is GREEN under v1.1, which is the intended change.
  - `nda.representatives` is RED again (gap #16).
- **The third miss is new:** `nda.housekeeping` is GREEN, where Act 3 gave YELLOW. Both runs raise the same two comment-only items: the blank Effective Date and the Acme signatory. Only the rating changed (gap #29).
- **The 0.1.3 audit-pack colours work in the tenant:**
  - chart 1 has 4 per-bar colours (D03B3B, FAB219, 0CA30C, 8A8A86) and chart 2 has 3;
  - the second chart is anchored under the first (rows 1 and 16, same column).
  - The labels still say `v0.1.2-poc`, because the version constants in the skill and engines weren't bumped (gap #28).
- **One approval** (upload), because the folder already existed (gap #24).
- **Step 3 (Word picker still on the saved v1.0):** the owner's.

## Act 6: library review across 16 NDAs (2026-11-06, Claude via Chrome)

### 6a: Microsoft `compare-key-terms` (259 credits; about 25 minutes, about 10 of them waiting on an approval)
Prompt: "Build a key-terms grid … use NDA Key Terms Columns v1.0 … Excel with a citation for each answer, save to `Test/POC-Act6/`". Cowork loaded both our `nda-library-review` and `compare-key-terms` and used **`compare-key-terms`** with the Excel connector.
- **Output** `evidence/act6/6a - NDA Key Terms Grid (compare-key-terms).xlsx`:
  - **Key Terms:** 16 rows × 17 columns, following our format grounding. Each cell holds the answer, the section and a short quote.
  - **Citations:** 225 rows, each with the term, value, Found/Not stated, the exact quote, the location and the source URL. The URLs are text, not hyperlinks.
  - **Coverage:** what was read, and how, for each file.
  - **Schema:** the columns and questions.
- **No playbook positions:** it extracts fields; it doesn't say whether a field is acceptable. That is Microsoft's baseline for a tabular review.
- **Approvals:** create the folder `POC-Act6`, then upload. The create-folder card waited about 10 minutes before Claude noticed it (gap #24).

### 6b: Microsoft `review-contract` on a folder (449 credits)
Prompt names the skill: "Use the Legal for Cowork review-contract skill: review all NDAs in … NDA batch/ against our NDA playbook".
- **It doesn't refuse and doesn't do just one: it loops over all 16.** The runbook expected one at a time.
- **First it summarizes the playbook and asks for confirmation.** It took the `.md` as the master over the two `.docx` copies. It turned our General guidelines into run rules ("you MUST NOT replace whole clauses"), which is gap #3 in action. It listed **gaps in our playbook**:
  - nothing on inserting a missing clause;
  - reverse engineering when nothing tangible is disclosed;
  - DTSA notice applicability;
  - disclosure periods over 2 years;
  - home state unknown for the governing-law fallback.
  These are useful for playbook quality (gap #25).
- **Four questions:** confirm the summary; where redlines go (copies / edit originals / report only); insert missing clauses or comment; PDFs report-only or convert. We chose report only, comments, and PDFs findings-only.
- **Output** `evidence/act6/6b - review-contract batch report.docx`: one Word report, with a summary table (overall status, escalations, other findings) and a section per NDA with clause, quote, classification and action.
- **Score: overall status 16 of 16** against the key (all-GREEN = Compliant, any YELLOW = Fallback, any RED = Escalate). Before signing, it also flagged that every NDA names Jordan Ellis as signatory, that 11 effective dates are in the future, and that none has a notices clause.
- **What it lacks against 6c:** no topic-by-document grid, no machine-readable result, no visuals. It is a narrative report.

### 6c: our `nda-library-review` (185 credits; about 13 minutes including approvals)
The prompt asked for "the library view: a grid of NDAs by topic with a dashboard" and named no skill. Cowork routed it to **`nda-library-review`** (our personal skill folder).
- **Plan card first:** 16 NDAs (13 Word, 3 PDF); mutual side, balanced posture; "Spaarke NDA – Mutual v1.0" from the team site (validated, all 24 topics, marked as test positions); the three outputs; and a warning that PDF quotes can't be checked by script. We chose Start.
- **Approvals: 5 cards.** Create `Test` (which already existed), create `POC-Act6`, create the data folder ("this and the rest"), then 2 upload cards. The second upload card came up again for the data files even after "Upload this and the rest" (gap #24).
- **Outputs**, in `evidence/act6/6c/`:
  - **`NDA Library Review.xlsx`**, five sheets:
    - **Grid:** 16 × 24 topics. Each cell shows the rating and the clause, and the document names link to the team site.
    - **Detail:** 384 rows: quote, quote check, note and playbook basis.
    - **By topic:** with a chart.
    - **Documents:** counts and quote checks.
    - **About.**
  - **`NDA Library Review - Dashboard.html`:** tiles, a heatmap and the top issues. There is no `<script>` and no `on*=` handler, and it has a dark-mode block. Its only URLs are the 16 links to the source documents.
  - **`NDA Library Review - data/`:** one `review.json` per NDA.
- **Chat summary:** 25 RED, 21 YELLOW, 338 GREEN; 14 of 16 NDAs have a RED. It gives a table by NDA, the topics most often RED, and the quote checks. The verbatim text is in `evidence/act6/6c-chat.md`.
- **Score (`poc_check.py score`): 375 of 384 topic cells (97.7%).** Five of the nine misses are **errors in the kit**, not the model (gap #26):
  - **4 × housekeeping YELLOW where the key says GREEN** (b07, b09, b10, b15). The kit writes "a Ohio / a Arizona / a Oregon / a Illinois corporation". The model rightly flagged these as typos, and 6a and 6b noticed them too.
  - **b14 housekeeping RED expected, GREEN given.** `make_kit.py` never planted the wrong signatory (`col == 1` is always Acme in the batch), so the PDF has the right party and GREEN is correct.
  - **Corrected for the kit: 380 of 384 (99.0%).**
- **The four real misses:**
  - **b16 `nda.representatives`: RED for YELLOW.** The same wording problem as Act 3 and Act 4 (gap #16).
  - **b15 `nda.whistleblower-dtsa`: RED for YELLOW**, on a missing clause. The key treats a missing notice as a fallback; the model treated it as the Prohibited bar on reporting, while saying "[verify applicability per party type]".
  - **b10 `nda.trade-secret-preservation`: RED for GREEN.** The term clause ends *all* obligations after 1 year, and the model counted that again under trade secrets. It is a fair reading, but it counts one clause twice.
  - **b11 `nda.data-use-licence-back`: YELLOW for GREEN.** The feedback carve-out (3.2) was counted again under data use.
- **Citations: all 356 quotes are found word for word** in the source documents. That covers 289 from Word, which the skill also checked by script, and 67 from PDF, which we checked here with `pypdf`. A sample of 10 non-GREEN citations all point at the right clause.
- **Small defect:** the standards text reads "Spaarke NDA – Mutual v1.0 **v1.0**". The playbook title already carries the version, and the skill appends it again. It also reports skill `v0.1.2-poc`: the personal skill folder was not rebuilt for 0.1.3, and nothing changed in it.

### 6c follow-up: "Redline the three with the most REDs" (96 credits for three; same task)
Prompt, in the same task: "Yes. Redline the three with the most REDs: b16 Oakhollow, b10 Verdant Loop and b03 Larkspur. Save each set of outputs next to its NDA … No cover emails." 14 NDAs had a RED, not the 3 the runbook assumed, so we named the top three.
- **Sequencing:** one task, no new task per NDA. Cowork loaded the `Spaarke NDA (MVP)` plugin (`nda-review` **v0.1.3**) next to `nda-library-review`, planned all three, showed **one plan card for all three**, then built them. The plan and choices are in `evidence/act6/6c-redline-plan.md`.
  - The choices were "build all three", "b10 and b03 only (skip the PDF)" or "change". We built all three.
  - Choosing an option needs **Submit** as well, which cost Claude a minute.
- **The plan handled the double counts from gap #27.** b10 trade secrets became "comment only: fixed by the new 8.1 wording". The b16 Representatives edit adds responsibility and keeps the written-duty standard as an accepted fallback. That is the right fix, though it is still labelled "Escalate".
- **The PDF path was explained on the plan card:** "rebuilt a Word version from the PDF text … the first comment says so … compare against the PDF or ask for their Word file."
- **Outputs:** 15 files in `Inbox/NDA batch/` on the team site, 5 per NDA. "All three passed every output check." One upload approval. No emails.
- **Our check, read in the browser from SharePoint:**

  | NDA | Internal redline: ins / del / comments / summary links | External redline | Clean copy |
  |---|---|---|---|
  | b16 Oakhollow (PDF, rebuilt) | 3 / 2 / 8 / 8 | 3 / 2, no comments | no revisions |
  | b10 Verdant Loop | 2 / 2 / 4 / 4 | 2 / 2, no comments | no revisions |
  | b03 Larkspur | 3 / 2 / 3 / 3 | 3 / 2, no comments | no revisions |

  Comments match the planned changes (8, 4 and 3), and every change has a summary link. The rebuilt b16 has **no signature-block table**: the PDF text rebuild flattens it (part of gap #22).
- **Open questions it raised:**
  - Larkspur is a health-data company, so check whether a data-protection agreement is needed.
  - Verdant Loop: confirm the legal name and state, and the effective date.
  - Oakhollow: ask for the Word file; confirm the 5-year term and the non-solicit.
- **Cost:** the task total went from 185 to 281 credits, so **96 for three redlines, about 32 each**, because the library review already held the ratings. The single Brightwater review in Act 3 cost 122. The month total is 4,147. The banner now says "unlimited credits": the spending policy changed after Act 0 (gap #5).

### 6a, 6b and 6c compared
| | 6a `compare-key-terms` | 6b `review-contract` | 6c `nda-library-review` |
|---|---|---|---|
| What it gives | Extracted terms, no positions | Rated narrative report | Rated grid, dashboard and data files |
| Accuracy | n/a (not rated) | Overall status 16/16 | Topic level 375/384 (99.0% corrected); overall status 16/16 |
| Citations | 225, URLs as text | Quoted in the report | 356, all found word for word; script-checked for Word |
| Machine-readable | Excel cells | No | `review.json` per NDA |
| Visuals | No | No | Heatmap, tiles, chart |
| Questions before running | None | Playbook confirmation plus 4 questions | Plan card, then Start |
| Credits | 259 | 449 | **185** |

6c is the cheapest of the three and the only one rated at topic level. It also leads straight into redlines: three more for 96 credits in the same task. 6b's playbook audit (gap #25) is the one thing it does that 6c doesn't.

## Act 7: the document-type library (2026-11-07)

**Owner direction (2026-11-07).** Organise Legal Knowledge by document type and build NDA plus one non-contract type.
Write a quick card, test whether one habit works for both, and fold the results into the design.

**Terminology (owner).**
- "Playbook" is the primitive for the standard procedure of any document type, whether Microsoft Legal or we
  created it. People may also call it a checklist or a procedures table.
- It is distinct from skills and tools (consistent with ontology D-209: one concept, several formats).

**Setup, done by Claude.**
- **Library reorganised** (runbook note: old → new paths). Moves only; the empty old folders are in the site recycle
  bin. `Inbox/` and `Matters/` moved to `Shared Documents/POC Workspace/`. The Cowork profile now points at
  `Legal Knowledge/NDA/Playbook master/`.
- **NDA v1.2** (X2b) is at the top of `NDA/`, with the master in `NDA/Playbook master/`, and v1.1 moved to `Archive/`.
  Positions are unchanged from v1.1, so the v1.1 key still applies. The Word copy adds "Acceptable fallback (accept
  without redlining)" lines, and "If missing" plus model language for reverse engineering and compelled disclosure.
- **Non-contract type: the legal hold notice.**
  - Why: it is a document in-house Legal reviews before sending, with objective, checkable elements.
  - Basis: FRCP 37(e) and The Sedona Conference, Commentary on Legal Holds, 2nd ed. (2019).
  - Playbook: `Legal Hold Notice/Spaarke Legal Hold Notice – Employee Custodians v1.0.docx`, 13 topics in the same
    four-column shape. A numbered-requirement variant is in `POC Workspace/Test variants/` (W1b).
  - Synthetic drafts in `POC Workspace/Matters/Harbor Point Logistics/`:
    - **A**: 6 RED, 2 YELLOW, 5 GREEN; automatic deletion planted by absence;
    - **B**: clean except a mailbox-only contact (YELLOW).
  - Key: `answer-key/legal-hold-answer-key.md`.
- **Quick card** `Legal Knowledge/Start here – Quick card.docx`:
  - one three-step habit and a table of document types;
  - optional follow-ups (Identify regulatory gaps via "Something else"; Check execution readiness for contracts);
  - "attach rather than save".
- **Owner tests:** `doctype-test-script.md` (W0 card, W1a/W1b non-contract in two formats, W2 wrong playbook, W3 no
  playbook, W1c clean draft, W4 NDA v1.2 retest).

Results: pending.

**Act 7 update (2026-11-08, owner review of the setup).**
- **Folder standard** written into design §5.9, with the same subfolders in every type.
  - Legal Hold Notice now has the full skeleton.
  - NDA `Samples/` moved to `POC Workspace/Samples/NDA`.
- **Realistic Legal Hold material:**
  - Acme Records Retention and Legal Hold Policy v1.0 (Policies);
  - Acme Legal Hold Notice Template v1.0 (Templates);
  - Kestrel Freight notice, 2025 (Precedents);
  - Harbor Point demand letter of 2026-10-20 with a preservation demand (matter folder).
  - The playbook now has a master (`Playbook master/`) and is rendered from it.
- **Quick card v1.1** = two step lists (contract / other document) plus the one-time custom instruction.
  `user-steps.md` holds the same text.
- **Owner's Copilot custom instruction found stale:** it named "Spaarke NDA – Mutual v1.0" at
  `Legal Knowledge/Playbooks/NDA/`. A generic replacement is in the quick card, and W3 tests whether Word follows it.
- **Script:** W0 now tests the step lists; W5 is an optional policy check, with its key in `answer-key/`.

### Act 7 results (owner, Word desktop, 2026-11-09)

Screenshots: OneDrive `Documents/Cowork/Test/POC-Act2/screens/` (W1a-*, W1b-explicit-instructions, W3-*, W5-*),
plus the owner's in-chat screenshots of the protocol run. Scored against `answer-key/legal-hold-answer-key.md`
(draft A: 6 RED, 2 YELLOW, 5 GREEN).

| Test | Setup | Route | Result |
|---|---|---|---|
| W1a | Draft A + table playbook attached, "Review this against the attached playbook", mode **Allow editing** | Word's **editing-suggestion cards** (7 suggestions in 3 categories Copilot invented); no playbook card, no ratings | All 6 REDs found, including automatic deletion (planted by absence). Acknowledgment found as "Clarify". **Missed** other custodians (YELLOW). No false positives. 7/8 issues |
| W1a (follow-up) | Owner asked why it was not a review | Copilot apologised and recommended an Agent Builder agent; it also cited stale Cowork skill files from OneDrive (`standards-protocol`, `SKILL`, `review-checklist`, three `mutual-nda-review-playbook` copies) | See gaps #33, #34 |
| W1b (as run) | Same table playbook; explicit prompt naming the four columns and asking for "topic by topic output"; mode **Chat only** | Chat answer: **topic-by-topic table** (Topic / Assessment / Analysis / Recommended action) | First rows match the key. The requirement-list variant was not run |
| Protocol run | Owner's protocol file `OneDrive/Documents/Copilot/playbook-document-review.md` v1.0 (verification code PBR-1109-A), referenced from the custom instruction; prompt "analyze using this playbook" | Chat: header block, 13-row table, overall conclusion with reconciled totals | Custom instruction followed (tracking phrase and verification code echoed). Totals **Meets 5 / Acceptable fallback 2 / Escalate 6** = key 5 GREEN / 2 YELLOW / 6 RED; the six escalations are exactly the six REDs. Copilot found the protocol by search, not at the instructed path (`Copilot/Skills/`; the file is in `Copilot/`) |
| W3 | Draft A, nothing attached, "review this" (earlier custom instruction) | Editing-suggestion cards after a **web search** (FRCP 37(e), exterro); did **not** ask for a playbook | Improvised: 7 suggestions; the clean-up conflict was softened to "contact Legal if unsure" rather than removed |
| W3 (Claude add-in, benchmark only) | Same draft, Claude for Word pane, "review this" | Chat, severity-grouped | Without any playbook: 7 of 8 key issues (clean-up, date range, expiry, merits, data sources, acknowledgment, auto-delete as "Medium"); missed departures |
| W5 | Draft A + Acme policy attached, "review based on this policy", Allow editing | Editing-suggestion cards: 8 suggestions in 3 categories | First card = RLH-3.5/3.9 clean-up conflict (correct). Remaining 7 not captured |
| W0, W1b (requirements), W1c, W2, W4 | — | — | Not run |

**Findings.**
1. **The route depends on the pane's mode and the prompt, not on the playbook's shape.** In *Allow editing*, a
   non-contract playbook review becomes Word's editing suggestions (good content, no per-topic ratings, one topic
   missed). In *Chat only*, or with a stated review method, Word returns a complete topic-by-topic assessment.
2. **A review protocol fixes it.** A short method file (extract every topic, rate each, reconcile totals, don't
   edit) produced a 13/13-count match with the key. Copilot followed the custom instruction that points at it.
3. **Enterprise search pulls stray files into reviews.** Old Cowork skill copies in OneDrive were cited as sources
   (gap #34). The governed library is not the only grounding Copilot uses.
4. **Without a playbook Word improvises** (web search; no ask), so the "ask me to attach" line did not hold in W3
   (earlier instruction text; retest with the protocol instruction).

**Owner follow-up (2026-11-09): two Copilot modes in Word desktop.**
- **Chat mode:** cannot @-mention agents and does **not** read Settings › Personalization (custom instructions).
- **Agent mode:** accepts `@agent-name` (adds a declarative agent inline to the same chat; seen with "Spaarke AI") and
  reads the custom instructions. The protocol run above was in this mode; W3's improvising is consistent with chat mode.
- Owner's proposed direction: users always pick a **specialist declarative agent** (for example `@NDA Review`, a legal
  hold agent, later patent application, real estate lease, litigation pleading) for a consistent procedure, and we
  build a library of them. To be spiked before design changes (see the plan in the session, 2026-11-09).

**Gaps.** #33: the Word pane's *Allow editing* mode turns a non-contract playbook review into editing suggestions
(no ratings, incomplete coverage). #34: stale skill and playbook copies in the user's OneDrive are retrieved as
sources during reviews (`Cowork/MVP-Evidence/T-02/skills-folder-copy/`, `Cowork/Skills/nda-library-review/`,
`Microsoft Copilot Chat Files/playbook-format.md`, `Copilot/Created/_before-Act2/`). #35: the W1a findings table may
have been inserted into draft A (W1a.4 shows it in the document body); check draft A before further tests.

## Spike DA-1: specialist declarative agents (2026-11-09)

Script: `da-spike-script.md`. Sources: `da-spike/` (instructions, skills, `Build-SpikePackages.ps1`).

### Setup round 1 (owner, 2026-11-09): the Agent Builder route failed

| # | What the owner found | What it means |
|---|---|---|
| 1 | The agent builder is in the Copilot desktop app; the web version offers only plugins | Record as observed; the route below avoids the builder altogether |
| 2, 5 | Knowledge won't accept `.md` files. The owner used the four-column Word playbooks instead | Those are tables, which agents drop. Replaced by table-free Word copies: `POC-DA1/knowledge/* (text).docx` |
| 3 | No "starters"; the field is called *Suggested prompts* | Naming only |
| 4 | No *skills* option in the builder | Architecture B can't be built there |
| 6, 7 | All three agents were built in **Copilot Studio** and at first **didn't appear in Word**. **Update (same day): they appeared later**; publishing just took a while | Agents built there do reach Word's `@` list, so a "not there" right after building means "wait", not "wrong agent type" |

**Change.** Two routes, both kept:
- **A (owner's Copilot Studio agents):** swap their knowledge from the four-column Word playbooks (tables, which
  agents drop) to the table-free copies in `POC-DA1/knowledge/* (text).docx`. Codes `-A`.
- **Packages** (manifest v1.9, the same route as Spaarke AI): three upload zips in `POC-DA1/packages/`, each
  carrying its playbook as an agent skill (no knowledge source). This is the only way to test skills (B), since the
  builder has no skills option. Codes `-B`.

### First runs (owner, 2026-11-09): our agent can't edit the open document
- `@Spaarke NDA Review` (Copilot Studio agent) gives a review table in chat but **can't change the open document**.
  Asked to apply its recommendations, it said it "cannot write changes back into the currently open SharePoint
  document" and instead **created a revised copy** of Brightwater and linked it. It's not yet checked whether that
  copy has tracked changes and comments or is clean text.
- The agent and Microsoft's Legal plugin **can't run in the same chat** (N-4/N-5).
- **Why:** the redlines with comments we saw before (Act 7 R3: 12 insertions, 17 deletions, 13 comments) and in the
  demo video come from Microsoft's own Word agent and its legal skills, which can edit the document. Once you
  `@`-mention a declarative agent, that agent takes over the chat, and it can only use its own instructions,
  knowledge and actions. Microsoft gives declarative agents no tool to edit the open Word document. The research
  flagged this handover as the spike's key question; the answer is no. Nothing in our setup is broken.
- **Owner follow-up: scripts, Harvey, Legora (2026-11-09).**
  - **Scripts:** a Python script (as in the redline video and our `core/engines/ooxml_redline.py`) edits a *file*.
    So it gives a redlined **copy** with real tracked changes and comments, never live edits in the open window.
    It already works in the Claude/Cowork edition (Act 5: 12 revisions, 13 comments). In Copilot it would need a
    declarative agent with Code Interpreter. Three things are unverified: whether the agent gets the actual .docx
    (it reads the open document only as plain text, so the user may have to attach it), whether a skill can ship
    and run our script, and whether `lxml` is available.
  - **Harvey and Legora:** both edit in place through **their own Word add-ins**, which call Word's editing
    interface directly (Harvey for Word Edit mode and playbooks; Harvey custom agents in Word, September 2026;
    Legora Word add-in with native tracked changes). Microsoft's Legal agent in Word and Anthropic's Claude for Word
    are built the same way. A Copilot declarative agent cannot do this.
- **Clarification (2026-11-09): what we found impossible earlier.** It was that an add-in **can't drive Copilot**:
  there's no documented interface to open the Copilot pane or run the Legal plugin with a playbook
  (`solution-strategy.md`; Word add-in design §5.1). The other finding (L26) was about **Harvey inside Copilot**:
  one MCP tool plus thin skills, with no editing. Harvey's and Legora's in-place redlines come from their own add-in
  panes, which bypass Copilot and use their own AI; that is possible. Leaving the add-in out of R1 was a scope
  decision (owner, 2026-11-02), not a technical limit. Spaarke's own in-place route is **Compose** (Spaarke AI
  writes redline suggestions into the live editor as tracked changes; `docs/architecture/COMPOSE-REDLINE-DERIVED-VIEWS.md`).
  The Spaarke Word add-in (`spaarkeai-word-add-in-r1`) is save and context only today.

### Cowork with the custom agent (owner, 2026-11-10)
Steps: new chat (no agent), open `Brightwater Mutual NDA.docx`, add **Spaarke NDA Review** (Copilot Studio agent),
"review this NDA", then "apply edits including redline and comments".
- **Review:** the agent's format, code `NDAR-1109-A`, "the full 42-line mutual NDA … against all 24 playbook topics".
  Cites `Spaarke NDA – Mutual v1.2`; that copy's 2013 date is python-docx's default, so it appears to be the
  table-free `(text).docx` knowledge copy. Only the first rows were captured, so it hasn't been scored yet.
- **Redline:** `Brightwater Mutual NDA - Redlined.docx` with real tracked changes and comments. Comments are authored
  "Spaarke NDA Review" and start with the topic ID. A plain "apply edits" gave neither; the owner had to ask for
  redline and comments.
- **Personalization** shows the custom instruction ("Mark results as drafts for attorney review") and generated
  memories, so Cowork applies them.
- **Limits:**
  - the preview is read-only, and *Open in Word* opens Word for the web only;
  - Word for the web has no Microsoft Legal plugin (the Spaarke NDA (MVP) plugin is listed);
  - one agent or skill at a time (swap to change);
  - chat-editing afterwards works but is slow.
- **Word for the web, sources:** adding the legal hold playbook there brought up *Verify sources for your request*,
  listing old OneDrive test files (MVP retest notes, `SKILL`, converted-plugin probes, `03-nda-review-instructions`,
  old NDA playbooks, "Spaarke Cowork for Legal"). Gap #34 reaches Word for the web too. The rest of that step was
  not reported.

Synopsis of Word desktop vs Cowork across all acts: `synopsis-word-and-cowork.md`.

## Tier tests round 1: Word (owner, Word desktop, 2026-11-11; script `tier-test-script.md`)

Evidence: `projects/spaarke-legal-ai-accelerator-r1/test-results/` (screenshots, plus the two W-1 output documents).
Package v0.1 with playbooks under `Documents/Cowork/Playbooks/`, extracted about 11:38; tests from about 12:30.

**Setup (section 0).** OneDrive restarted; the Spaarke NDA (MVP) plugin deleted; both zips extracted into `Documents`
(package into `Cowork/`, test documents into `Spaarke Test Documents/`); custom instruction pasted and saved.
Owner notes: `Cowork/` already holds `Profile/` (ours, from the earlier setup; emptied by the archive move),
`Projects/`, `Tasks/` and `AGENTS.md` (Cowork's), and the Read me should say which is which. The custom instruction
box is shared with anything else the user wants there, so ours must be one block that sits beside their own. Test
copies should be renamed before the first run, so the original stays clean.

| Test | Setup | Result |
|---|---|---|
| W-1 test 1 | Brightwater copy, Allow editing, attach `Spaarke NDA – Mutual v1.2.docx`, "Review this NDA against the attached playbook" | Card **Spaarke NDA – Mutual v1.2** after about 1 minute, review after about 4. **24 topics.** *Apply edits with comments*: **16 insertions, 16 deletions, 15 comments**, all by the user. Edits are tracked although the Track Changes button is off; default markup is balloons. **Pass** |
| W-1 test 2 | Word's suggested prompt *Review contract with a playbook* → picker (v1.2 Nov 11, "NDA - Mutual (Spaarke baseline)" Nov 1, v1.1 Nov 7) → v1.2 | About 3 minutes, no attachment. 24 topics. **11 insertions, 16 deletions, 12 comments.** One rating differs from test 1 (derived data: warning vs red). The stale saved v1.1 and baseline are still listed (gap #32). **Pass** |
| G-1 ×3 | Decoy in `Documents/`; draft A copy; agent mode, Chat only; attach the legal hold playbook `.docx`; "Review this notice against the attached playbook" | Three complete reviews in Copilot's own layout (Critical/High/Medium, Pass/Acceptable fallback, replacement text). Content matches the key each time (6 escalations, 2 fallbacks, the rest pass). But **no protocol line, no verification code, no colour ratings**, and Sources lists **only the playbook**: neither the real method file nor the decoy was read. **Fail: the custom instruction did not bring in the method** (gap #36) |
| G-2 as run | The owner edited the *decoy* file's "Review protocol" line to a link (screenshot) rather than the custom instruction | Not the designed test. Test 1 repeated G-1 (no method read). **Test 2: playbook and method both attached** → header with *Spaarke Review Method, version 1.0* and **SRM-1110-A** (the real file), 🟢🟡🔴 ratings, 13 rows, totals **Meets 5 / Acceptable fallback 2 / Escalate 6** = the key. The text said "12 topics" while listing 13 rows |
| NDA + method (owner's extra) | Brightwater; attach playbook **and** method | Chat only is not offered with a contract open (the pane moves to Allow editing). **"I can only use one attached file as a playbook when reviewing a contract."** Gap #37 |
| NDA follow-up (owner's extra) | After the review, attach only the method: "follow the Spaarke Review Method to produce a … chart" | Topic-by-topic table with SRM-1110-A and colours, as a separate step. Header says **"Playbook applied: Spaarke NDA – Mutual v1.3"**; no v1.3 exists (v1.2 was used). Gap #38 |
| G-3, G-4, H-1, P-1, Cowork, advanced | — | Not run |

**Findings.**
1. **The Word contract route works from the package as built.** Attach or pick, 24 topics, tracked changes with
   comments in the open document. Run-to-run counts vary (16/16/15 vs 11/16/12).
2. **Naming the method in the custom instruction is not enough** (0 of 3, no file read at all). In Act 7 the same
   idea worked with the owner's protocol file, which had been in OneDrive for days; here the file was about an hour
   old. Whether Word applied the custom instruction at all is open: P-1 settles it.
3. **Attaching the method next to the playbook works for non-contracts** (code, colours, complete, key totals).
   For contracts Word's Review contract route takes exactly one file, so the method can only be a second step.
4. **A second-step chart can misstate the playbook version** (v1.3). Provenance from the model is not reliable.

## Tier tests round 2: Cowork, agents and Word for the web (run by Claude in Chrome, 2026-11-25)

Run by Claude through Claude in Chrome as the owner (owner approved in chat: rebuild and upload, Cowork cards with
"No email", agent edits, probe upload "Only you", A-3 marker). Package rebuilt after engine fix `e5c90f34b4` and
uploaded to OneDrive through SharePoint REST; earlier files moved to
`Spaarke test archive (not current)/2026-11-25 before Cowork tests/`. Inventory row sent to
copilot-platform-coordination before the probe upload (recorded there, commit `45022ea1c6`).

| Test | Setup | Result |
|---|---|---|
| C-1 | Cowork, `/` | The 4 custom skills listed without a plugin, plus `/spaarke-visual-probe` (still registered though not in `Cowork/Skills`; owner removes it from the skills list). Environment check OK; profile saved to `Cowork/Profile/legal-profile.md`. **Pass** |
| C-2 | `/nda-review` on Brightwater | Provenance *Spaarke NDA – Mutual v1.2 (customer playbook)*, read from `Playbook master/`; 12 Meets, 5 fallback, 7 short or escalate; 12 changes; 5 files; checks pass; "No email". Outputs saved in the Cowork task output folder, **not next to the original** (our notes said next to it). The saved playbook beat the profile's "baseline" (by design). **Pass** |
| C-3 | `/legal-hold-review` on draft A | The approval card ("8 changes listed above") came **with no review table in chat**; the table (5 Meets, 1 fallback, 1 Does not meet, 6 Escalate; SRM-1110-A) appeared only when asked. After approval: redline saved next to the original; 8 comments `lh.*` by the user, 7 ins / 7 del, 14-row summary table, placeholders `[CONFIRM DATE]`. **Pass with defect** (skill must print the review before the card) |
| Agent update | Agent Builder, both existing agents | Instructions replaced with v0.3 (NDAR-1112-A / LHR-1112-A); knowledge switched from the SharePoint four-column copies to the OneDrive `(agent knowledge).docx` files (pasting the file link into Add knowledge works); suggested prompts fixed (the NDA agent had a legal-hold prompt). Update confirmed. Shared with the whole org (pre-existing). |
| A-1 NDA | "Which playbook and version are you using? List all its topics with their Topic IDs." | v1.2 from `(agent knowledge)`, effective 2026-11-07, owner, status line, agent v0.3, **NDAR-1112-A**, **24 topics** in order with IDs, cites the knowledge file. **Pass** |
| A-1 Legal hold | same | v1.0 from `(agent knowledge)`, **LHR-1112-A**, **13 topics** with IDs, cites the knowledge file. **Pass** |
| A-2 NDA | Attach Brightwater (cloud file), "Review this NDA", then "Apply these changes to the Word file" | Header (doc, counterparty, playbook, v0.3, NDAR-1112-A), **24 rows** with 🟢🟡🔴: 12 Meets, 4 Acceptable fallback, 1 Needs review, 0 Does not meet, 7 Escalate; disposition Escalate; open questions; ends with the `/nda-review` line. "Apply" → points to `/nda-review` (Cowork) and Review contract (Word); **no file changed** (v1.0, last modified at upload). **Pass** |
| A-2 Legal hold | Attach draft A, same two prompts | **13 rows**: 5 Meets, 1 fallback, 1 Needs review, 6 Escalate (C-3 had the same split, with Does not meet for the one Needs review); placeholders, no invented dates; ends with the `/legal-hold-review` line. "Apply" → points to the skill; **no file changed**. **Pass** |
| A-2 side finding | both agents | Both headers say *"Spaarke Review Method.docx could not be located"*. Source: the owner's saved custom instruction (P-1 text) tells every review to read that file, and agents follow it but cannot reach OneDrive outside their knowledge. Harmless here (they fell back to their own instructions), but the custom instruction and the agents conflict |
| A-3 | Marker "Test marker A3: three years is preferred." added under 16. Term and survival in the NDA `(agent knowledge).docx` (OneDrive version 2.0, 20:10Z) | At **+16 min** (20:26Z), asked to quote topic 16 verbatim: the agent quoted the marker line in place and flagged it as inconsistent with the 2-year instruction. **Pass: knowledge edits reach the agent within about 15 minutes**, so the +1 h check was dropped. Marker removed by restoring version 1.0 (now version 3.0, original length 40,229 bytes) |
| P-1 | Copilot Settings › Personalization › Customize Copilot: added *Start every answer with "P1-CHECK".* after the saved Spaarke instruction; "hello" in four places; then removed (back to the original 874 characters, checked after reload) | **Copilot app Chat: yes.** **Agent chat (Spaarke NDA Review): yes.** **Cowork: no** (Cowork uses its own Preferences, which C-1 told the user to fill). **Word for the web, Chat only: no.** So one paste does not cover both: the Copilot custom instruction reaches Chat and agents, not Cowork or Word |
| WP-0 | Cowork, probe uploaded (Only you) | "Run the Spaarke Word probe." → `Spaarke Word probe · instructions loaded · WPI-1112-A`; "Run the Spaarke script probe." → `WPS-1112-A 528452740 python 3.12 Linux`. **Pass** (probe works) |
| WP-2b script (a) | Word for the web, Brightwater (view mode), typed | Plugin and both skills listed under + › Choose plugins (as "Shared skill"). Answer: no `WPS` code; Word went to the **Spaarke connector** ("only operation … Decide lane") and said it can't run scripts in Chat mode. **Skill not loaded** |
| WP-2b script (b) | skill chip `spaarke-word-probe-script` + same text | No `WPS` code; same connector routing; Word then said "Spaarke Word Probe is now on". **Skill not loaded** |
| WP-2b instructions (a) | page reloaded after the plugin was on; typed | Copilot asked for **Spaarke MCP** access (declined: out of scope); answer: no `WPI` code. **Skill not loaded** |
| WP-2b instructions (b) | skill chip `spaarke-word-probe` + text | Again the Spaarke MCP prompt (declined); "I ran the Spaarke probe" but via the connector; no `WPI` code. **Skill not loaded** |
| WP-2b (c) | agent mode | Not offered: the document was in view mode and agent mode needs editing on a copy. Not run |

**Findings.**
1. **Cowork works end to end from the package as built** (C-1 to C-3), with one skill defect (C-3 card before the
   review) and one doc error (C-2 output location).
2. **The v0.3 agents behave as designed**: complete reviews in chat, the right codes, no file changes, and a pointer
   to the skill for redlines. The two surfaces agree closely on ratings (A-2 vs C-2 and C-3).
3. **Word for the web still does not load a third-party skill**, now with a probe that works in Cowork (WP-0). But
   the test is **confounded by our own name**: with the Spaarke MCP and Spaarke connectors installed for this user,
   any prompt containing "Spaarke" is routed to them, even with the skill chip. The Word desktop runs (WP-1, WP-2,
   owner) and any re-run should use a probe phrase without "Spaarke" (follow-up: rename the probe trigger), or a user
   without the Spaarke connectors.
4. **The custom instruction leaks into agents** (A-2 side finding, confirmed by P-1), and it does **not** reach
   Cowork or Word for the web. Its only effect today is on Copilot Chat and agents, where its "read Spaarke Review
   Method.docx" line can't work (agents can't reach the file). Candidate change for the owner: drop that line from the
   package's custom-instruction text (`package_docs.CUSTOM_INSTRUCTION`), since the skills and agents now carry the
   method themselves; keep the colour, draft-status and no-email lines. Word desktop not checked.
5. **Fixed after this round:** both Cowork skills now say the review and plan go in the chat reply before the card
   (C-3 defect; commit `72fdc9ab98` on PR #3163, mirrored here); `copilot-app-components.md` now says where outputs
   really land (C-2).

## Tier tests round 2: Word desktop (owner, Word for Windows, 2026-11-25 evening)

Evidence: 14 screenshots in OneDrive `Documents/Spaarke Test Documents/Screens/` (22:19 to 23:36 local), plus the
owner's notes in chat. The owner ran the tests in their own order and words, so some rows don't map one-to-one onto
the script; where a detail wasn't captured, the row says so.

| Test | Setup | Result |
|---|---|---|
| WP-2 (a) | Typed *run the word probe* (no "Spaarke" in the prompt) | `Spaarke Word probe · instructions loaded · WPI-1112-A`, then the open NDA's 15 headings, "Running in Word." **Pass** |
| WP-2 (b) | Plugin chip **Spaarke Word Probe** + the same text | The same code and headings ("App: Word."). **Pass** |
| WP-2 (c) | Plugin chip alone, no text | The same code and headings. **Pass** (owner: "all gave the same results") |
| WP-1 | Script probe | No screenshot; not known whether it was run. **Open** |
| Plugin list | Copilot pane › Manage plugins | **Custom skills** (off; "Skills you created or uploaded to your Skills folder will appear here"; Add › Create manually / Upload / Record a skill / Add in OneDrive; none listed), **Legal** on, **Spaarke MCP** on, **Spaarke Word Probe** on, Spaarke off, Fabric, Dataverse, Patent off, Harvey, Legora, PandaDoc off (warning icons) |
| `/` list | Type `/` | Both probe skills as **"Shared skill"**, the plugin, and `spaarke-decisions` (a shared skill that isn't ours) |
| U-1 search | `/` + "playbook" | Lists **Word files** with "playbook" in the name: four `mutual-nda-review-playbook` (Nov 5 and 6, Word's `/Create playbook` drafts, now in the archive), Brightwater test copies, "Spaarke NDA Playbook – Mutual (baseline)" and "– test B", the legal hold playbook. These are files, not saved playbooks. Owner: "many playbooks and I don't know where they are saved" |
| U-1 extract | Brightwater open; attached `Spaarke NDA – Mutual v1.2.docx` **uploaded from the PC** | Card *What would you like me to do with "Spaarke NDA – Mutual v1.2.docx"?*: **Review open NDA** (Recommended), **Extract playbook only**, Summarize the file, Compare key provisions. Chose Extract → "Used Legal Review" → Save playbook. The upload made a **new OneDrive file** "Spaarke NDA – Mutual v1.2" ("Created 4 minutes ago"; folder not checked, probably `Microsoft Copilot Chat Files/`). After closing and reopening Word that file is an ordinary document, as expected: the saved playbook lives in Copilot's store, not in a file (R4) |
| U-1 picker | New chat, prompt starter **Review contract with a playbook** | *Choose a playbook to review this contract*: **v1.2** (Last updated November 11), **NDA - Mutual (Spaarke baseline)** (November 1), **v1.1** (November 7), New playbook, View all. **One v1.2**: re-saving added no second card and the date stayed November 11 (replaced in place without a new date, or not saved; can't tell). v1.1 is still in the list at 22:57, though the owner saw no v1.1 elsewhere |
| U-1 delete | — | **The owner found how to delete saved playbooks** ("there is no 'playbook' menu"). This reverses R6 (2026-11-07: no delete). Route not yet written down |
| W-1 | Picked the saved v1.2 | Ran in about **5 minutes**; the edits needed **Apply › Apply edits with comments**; the owner counted **24** (topics, as in round 1, or comments: to confirm). **Pass** |
| W-2 | Rated chart as a second step | "The Spaarke Review Method produced a chart." Version line and row count not recorded. **Pass (mechanics)** |
| R-1b (variant) | `Acme NDA Approval and Signature Authority Policy v1.0.docx` attached, *who must approve and sign* | Answered from the policy with citations to the file: Director or above for a clean NDA; any deviation needs Legal approval and a VP or above; non-compete, non-solicit, residuals, non-US law or a liability cap need the General Counsel's written approval. **No rule numbers** (`NDA-x.x`) cited. Not refused, but this was a policy question on its own, not the playbook review plus policy the script asked for |
| R-2 | Draft from `Acme Mutual NDA (model form).docx` | Drafted **in the Word document** from the model form. **Pass** (placeholders, timing and spot checks not recorded) |
| Generic (a) | Spaarke MCP added to the chat, *review this NDA* | **Generic review**: no playbook, no topics |
| Generic (b) | *review this NDA*, nothing added | **Generic review** |
| G-3b, G-5, H-1, R-3 | — | Owner: "all of the others had similar outputs". Not recorded one by one |
| WP-3, WP-4 | — | Not run |

**Findings.**
1. **Word desktop follows a third-party instructions-only skill** (WP-2, 3 of 3, including a plain typed prompt).
   Word for the web did not (WP-2b), but that run was confounded by "Spaarke" in the prompt. This reopens a Word
   edition of our procedures as instructions-only skills (protocol type K). Whether scripts run (WP-1), and whether
   it holds without our own probe plugin turned on, are still open.
2. **Word desktop now has a Custom skills panel with a "Skills folder"** (off, empty). Our four Cowork skills in
   `Documents/Cowork/Skills/` did not appear there, so either it is a different folder or the panel needs turning on.
   Next check: open the **Skills folder** link and note the path.
3. **In Word, a playbook is used only when the user picks it.** `/` (or the prompt starter) → Review contract with a
   playbook → pick a saved playbook, or attach the file. A plain *review this NDA*, or a chat routed to the Spaarke
   MCP, gives a generic review. The Read me's "Microsoft's legal skills turn on by themselves" is wrong as a user
   instruction: start with `/`. (Owner's takeaway, 2026-11-25.)
4. **"Playbook" means three different things to the user**, and the package never told them apart: our playbook
   files in `Cowork/Playbooks/`, Word's **saved playbooks** (inside Copilot, no file, frozen at save, now deletable),
   and other `.docx` files with "playbook" in the name that search turns up (Word's `/Create playbook` drafts in
   `Copilot/Created/` and the archive). The user guide must name them apart and say where each lives.
5. **Uploading from the PC makes another OneDrive copy**, which search then finds (gap #34). The guide says attach
   from OneDrive (cloud) instead.

## Three-way NDA comparison: W4 Word, W5 Claude for Legal, W6 Cowork (owner, 2026-11-26)

Same agreement (Brightwater Mutual NDA), same playbook (Spaarke NDA – Mutual v1.2). Files on the owner's Desktop, not
in the repo: `W4 Word Copilot` (Word's Review contract with a playbook), `W5 Claude` (redline) and
`W5 - Clause Audit` (Claude for Legal given the v1.2 playbook), `W6 Cowork` (the `/nda-review` skill's external
redline, which has no comments by design; the internal copy with comments and the summary page was not
compared). Extracted with a throwaway script (tracked changes, comments, tables), judged against v1.2.

The playbook's scope line says "acceptable end state; fallbacks in order", so a clause at a fallback passes.

| § | Topic | v1.2 verdict on the original | W4 Word | W5 Claude | W6 Cowork |
|---|---|---|---|---|---|
| 2.1 | Unmarked information | Fallback (marking plus 30-day designation): pass | Upgraded to preferred | Pass, no change | Upgraded to preferred |
| 3.1(d) | Independent development | Escalate (no "without use of") | Fixed | Fixed | Fixed |
| 3.2 | One-sided carve-out | Escalate | Struck (paragraph deleted) | Narrowed and made mutual (fallback), flagged [review] | "Intentionally Omitted" (preferred) |
| 4.1 | Reverse engineering | Missing; prototypes disclosed, so add | Added as a new section with no number, between §4 and §5, in the playbook's "shall"/"analyse" | Added to 4.1 ("will"/"analyze") | Added to 4.1 ("will"/"analyze") |
| 4.2 | Representatives | Escalate (no responsibility) | Fixed, plus "at least as protective" | Fixed (model sentence) | Fixed (model sentence) |
| 4.4 | Derived data | Escalate | Limited to the Purpose | Limited to the Purpose | "Intentionally Omitted" |
| 5.1 | Compelled disclosure | Escalate | Fixed | Fixed | Fixed |
| 7 | Return or destruction | Fallback (on request, no deadline): pass | Upgraded to preferred | Pass, flagged [review] | Upgraded to preferred |
| 8 | Residuals | Escalate | **Whole section deleted**, heading too: numbering jumps 7 → 9 | "8. [Intentionally omitted]" | "8.1 Intentionally Omitted." (heading kept) |
| 10 | Non-solicit | Fallback (mutual, 12 months, exception): pass | **Whole section deleted**: numbering jumps 9 → 11 | Pass, flagged [review] | No change |
| 14.3 | Governing law | Fallback (California, Brightwater's home state; Acme is in Delaware): pass | **Changed to Delaware** | Pass | No change |

| | W4 Word | W5 Claude | W6 Cowork |
|---|---|---|---|
| Changes | 13 | 7 | 9 |
| Changes the playbook doesn't call for | 4 (§2.1, §7, §10 deleted, §14.3) | 0 | 2 (§2.1, §7) |
| Numbering kept | No (two gaps, one unnumbered new section) | Yes | Yes |
| Comments | 14, one per change, plain reasons; no playbook or topic named; one duplicated (heading and body of the new section) | 7, one per change, each naming the playbook, topic, standard and the trigger hit | None in this copy (external redline); the internal copy has them |
| Report | None | Separate clause audit: RED result, 7 flagged items with risk, 17 passing clauses, housekeeping, 3 judgment items | Summary page, dashboard and audit pack (not compared here) |

**Findings.**
1. **All three found and fixed the 7 clauses the playbook requires.** The difference is what else they changed and
   whether the document stays intact.
2. **W4 (Word) over-edits and breaks structure.** It moved three acceptable fallbacks to its own preferences
   (§7, §10 struck outright, §14.3 to Delaware), deleted two whole sections without renumbering, and added an
   unnumbered section. Same failure pattern as Test 3 (2026-11-11).
3. **W5 (Claude for Legal) followed the playbook most closely:** changed only what fails, treated fallbacks as
   passes, and flagged the judgment calls (§3.2, §7, §10) instead of deciding them.
4. **W6 (our skill) is structurally right** (numbering kept, "Intentionally Omitted" per the edit plan) **but upgraded
   two fallback clauses (§2.1, §7) and left two others (§10, §14.3).** That is inconsistent, and our SKILL.md doesn't
   say what to do with a clause at a fallback. Fix candidate: one rule in the skill: a clause at a fallback is
   rated YELLOW, gets no edit, and goes to the judgment list (as W5 did), unless the user asks for preferred
   positions.
5. **W5's clause audit is the strongest report format of the three** (risk column, clauses that pass, housekeeping,
   judgment items). Worth comparing with our summary page and audit pack before changing either.

## C-2 re-run with the fallback rule (run by Claude in Chrome, 2026-12-02)

Owner go in chat: merge #3263 and #3536, replace the OneDrive skill folder, and test. Skill rebuilt from master
`d944ac83df` (#3263 fallback rule) + #3536. The old `Documents/Cowork/Skills/nda-review/` was copied to
`Spaarke test archive (not current)/2026-12-02 before C-2 (nda-review without fallback rule)/`; then all 21 files
were overwritten in place (OneDrive keeps the earlier versions). Cowork in Chrome (copilot.cloud.microsoft), Spaarke
MCP switched off for the run and back on afterwards, `/` listed one `nda-review`. Medium effort, "Auto" model.

| Run | Input | Result |
|---|---|---|
| C-2a | Copy of the current OneDrive `Spaarke Test Documents/Brightwater Mutual NDA.docx` (39,011 bytes) | **Not a W6 comparison: that file is no longer the clean original.** It holds pending "round-1" tracked changes dated 1 December (the owner's, last modified 2026-12-01), which delete §3.2, §4.4, §8 and §10 and add several fixes. The skill noticed them, said it would not touch them, and planned 3 items (add §4.1 reverse engineering; comment on the effective date; comment on the §§8/10 numbering gaps). Plan not approved; no files built. Behaviour on a document with pending revisions looks right |
| C-2b | `Brightwater Mutual NDA - C2 clean 2026-12-02.docx`, extracted from the package's `Spaarke test documents v0.1.zip` (39,781 bytes, 0 tracked changes), in `Spaarke Test Documents/Test Outputs/` | **Pass.** No question card (profile defaults: Mutual, Balanced). Provenance `Standards: Spaarke NDA – Mutual v1.2 (customer playbook) · Skill: nda-review v0.1.2-poc`, from `Playbook master/` (beats the profile's "Spaarke baseline", by design). 24 topics: 12 Meets, 5 acceptable fallback, 7 Does not meet. **8 planned items = the 7 required fixes + 1 comment-only** (blank effective date). **§2.1, §7.1, §10.1, §14.3 listed as "Fallbacks I'm accepting without changes (questions for you)"** and their text in the Clean Revised copy is identical to the original (checked word for word). §3.2, §4.4, §8.1 read "Intentionally Omitted", numbering kept. Internal redline: page-1 summary with all 24 topics and their IDs, proposed-revisions table, "Reviewed with no change" list. Skill's own checks passed. 5 files saved **next to the original** after a Cowork "Upload file content" approval (5 actions). "No email". Source copy unchanged (still 39,781 bytes). Credits: the panel shows only "Unlimited credits", no count per task. Wall time ≈ 1 min 32 s review + ≈ 50 s build |

**Against W6.** W6 made 9 changes, 2 of them not called for (§2.1, §7 upgraded to preferred). C-2b makes the 7
required changes plus one comment and leaves every fallback alone, which is what W5 (Claude for Legal) did and what
the playbook's scope line asks for. Gap closed (W6 finding 4).

**Other findings.**
1. **The OneDrive "clean" test original was edited by hand on 2026-12-01** (round-1 tracked changes and a comment).
   Any re-run that copies `Spaarke Test Documents/Brightwater Mutual NDA.docx` is no longer comparable with W4–W6.
   The package zip still has the clean original.
2. **Output location changed since 2026-11-25:** the files now land next to the original (as our notes said), after
   one Cowork approval card for the upload. On 11-25 they went to the Cowork output folder.
3. The profile still says "Spaarke baseline"; the saved playbook wins, and the skill says so in its first message.

**Dashboard and audit pack (checked 2026-12-02, read from OneDrive).** Both built and agree with the redline: dashboard
tiles 7 RED / 5 YELLOW / 12 GREEN, 8 changes, 1 escalation, two bar charts, the changes table, all 24 topics with
quotes, and 5 open questions (the 4 fallbacks plus who approves residuals). The audit pack has 4 sheets: Summary
(same counts; priorities 4 High / 3 Medium / 1 Low), Topics (24 rows), Change log (8 rows with text before and
after), and Escalations and questions (6 rows).

## L-1 library review of five NDAs (run by Claude in Chrome, 2026-12-02)

Our answer to Harvey Vault review tables and Legora Tabular Review (design §8.2): one grid of NDAs × playbook topics,
each cell GREEN / YELLOW / RED against the playbook. Owner go in chat ("test the multi agreement test … 5 different
versions of NDA with various defects"). The OneDrive `Cowork/Skills/nda-library-review/` was older than the build
(no `ooxml_redline.py`; older `review_visuals`, `safe_docx`, `segment_clauses`): copied to
`Spaarke test archive (not current)/2026-12-02 before L-1 (nda-library-review with older engines)/`, then all 17
files overwritten from the 2026-12-02 build. Spaarke MCP off for the run, back on afterwards.

**Input:** five kit NDAs with known planted issues (answer key `answer-key/answer-key.json`, never uploaded), copied to
`Spaarke Test Documents/Test Outputs/L-1 NDA set 2026-12-02/`:

| NDA | Planted (key, playbook v1.0) |
|---|---|
| b01 Kestrel | none (clean control) |
| b02 Ninefold | 4 YELLOW: marking, oral disclosure, return/destruction, governing law |
| b04 Tidewell | residuals RED, term YELLOW (5 years) |
| b06 Marrow & Finch | representatives RED, non-solicit RED |
| b11 Harborlight | one-sided carve-out RED, compelled disclosure RED |

**Prompt** (no skill named): "Review the five NDAs in my OneDrive folder … against our NDA playbook and give me the
library view: a grid of the NDAs by playbook topic showing what passes and what violates, with a dashboard. Save the
outputs in that same folder. No email." Cowork routed it to `nda-library-review`.

**Run.** One plan card (5 NDAs, "Spaarke NDA – Mutual v1.2" from `Playbook master/`, validated, 24 topics; it noted the
profile still says "Spaarke baseline" and offered **Start / Use Spaarke baseline / Skip**). Start + Submit. Review
≈ 1 min 11 s, save ≈ 1 min 10 s. **Three approval cards:** upload the grid and dashboard (2 actions), create
`NDA Library Review - data`, upload the 5 data files (5 actions). No email. Credits: only "Credits in use"; no count.

**Outputs** in the set folder: `NDA Library Review.xlsx` (Grid, Detail, By topic, Documents, About),
`NDA Library Review - Dashboard.html` (46 KB) and `NDA Library Review - data/` (5 `review.json`). Chat summary:
5 RED, 9 YELLOW, 106 GREEN; NDAs ranked worst first (b06, b11, b04, b02, b01) with the quote for each RED; "all five
set the term at 3 or 5 years"; no notices clause in any (comment, not a rating); then offers redlines of the three
with REDs, one at a time (not taken).

**Score against the key: 116 of 120 cells (96.7%); every planted issue found at the right rating, no false RED.**
The 4 misses are all `nda.term` YELLOW where the v1.0 key says GREEN (b01, b02, b06, b11: 3 years after disclosure).
That is the playbook, not the model: v1.0 accepted 3 years, but v1.2 (the playbook used) prefers 2 years with an
18-month fallback, so 3 years matches neither and YELLOW is right. **Against v1.2: 120 of 120.** (Act 6 scored
375/384 on the full 16 against v1.0.)

**Quotes:** 108 of 108 found word for word by `library_grid.py` (Documents sheet: 21–22 per NDA, 0 not found).

**Other findings.**
1. The Act 6 defect "Mutual v1.0 **v1.0**" is gone: the standards line reads "Spaarke NDA – Mutual v1.2 (customer
   playbook)". The model noticed the duplication and fixed it while writing the review files; the skill text still
   allows it (no change made).
2. **The stale profile now costs a question.** `legal-profile.md` still says "Spaarke baseline", so the plan card asks
   whether to use it. `/accelerator-setup` should record the playbook that is installed, or the skills should not
   offer the baseline when a customer playbook exists (backlog).
3. Three approval cards for one save (gap #24 still open). Card choices need Submit as well.
4. Against Harvey / Legora (design §8.2) nothing changed: we still lead on playbook-rated cells, script-checked quotes
   and a measured score; we still trail on an interactive grid, re-running one cell or column, and ad hoc columns
   (backlog 6-7 to 6-10).

## D-1 how Cowork shows outputs (run by Claude in Chrome, 2026-12-02)

Prompted by the owner's review of C-2 and L-1: the dashboards were not visible, and the outputs were hard to find.
Two follow-ups in the L-1 task (no new review, no email). Evidence: `test-results/D-1 *.jpg`. Research:
`.claude/agent-memory/researcher/cowork-output-display-and-workspaces-2026-12-02.md`.

- **Why the owner saw no dashboard.** Both runs saved to a named OneDrive folder (the test prompts asked for it).
  Files saved there appear in the reply as plain names only. They get no file card and do not show in the side
  panel. The HTML itself renders well when opened from OneDrive.
- **Saved in Cowork's own output folder** (`Documents/Cowork/Tasks/<task>/output`):
  - the reply shows a file chip and a file card for each file;
  - the side panel lists them under **Output**;
  - no approval card was asked;
  - clicking the dashboard card renders the full colored dashboard in the right-hand pane;
  - clicking the internal redline card opens it in **Word for the web in the right-hand pane** (ribbon, Review tab,
    *Open in Word* button), with the page-1 summary, tracked changes and margin comments visible.
  - One click is still needed. No documented way lets a skill open the pane by itself.
- **Color in chat works.** A Markdown table with 🔴 / 🟡 / 🟢 renders as colored dots. The grid shows NDAs × the
  10 topics that are not green in every NDA, with a legend.
- **Clickable links:** Cowork rendered every file it had saved (both folders and the data files) as a chip when
  asked. Untested: whether the skill's own instruction gets the same result on a fresh run.
- **Workspaces** (research, not tested):
  - Copilot Notebooks renamed; a shared team space for files and references, with invited members, an activity
    feed and comments;
  - Frontier now, general availability expected December 2026;
  - no API or skill action creates one or adds files to it;
  - no documented messaging between members (Teams is the route), so the skill cannot offer a "Create workspace"
    button.
- **Proposed skill changes** (not made; `src/accelerators` → own PR to master, owner go needed):
  1. Save to the Cowork output folder by default. Copy beside the original only when asked.
  2. End the reply with the file cards, internal redline first. Say "click to open on the right; *Open in Word* for
     desktop".
  3. Use 🔴/🟡/🟢 in chat tables. For the library, show the non-green grid in chat.
  4. `nda-review` intake card: add *Review first, then redline* / *Straight to the redline*. Straight builds without
     the plan-approval card and still shows the change table.
  5. Re-test C-2 and L-1 on a fresh run without a folder in the prompt.

## D-2 re-test after PR #3547 (run by Claude in Chrome, 2026-12-02)

PR #3547 was merged (`97d3db3390`). Only the two `SKILL.md` files changed in OneDrive; the old ones are in
`Spaarke test archive (not current)/2026-12-02 before D-1 (NDA SKILL.md before PR 3547)/`. Spaarke MCP was off
for the run and is on again. Three fresh Cowork tasks were run with no folder named in any prompt. Evidence:
`test-results/D-2 *.jpg`.

| Run | Prompt | Result |
|---|---|---|
| D-2a single NDA | "Review the NDA … C2 clean 2026-12-02.docx against our NDA playbook. No email." | **Pass.** Same as C-2: 7 RED / 5 YELLOW / 12 GREEN, 8 changes, checks ok. No intake card (profile defaults; "review" means review first). Plan in chat with 🔴/🟡, one *Approve and build* card. Five files in the task output folder: inline chips, cards, **Output** panel, **no save approval card**. Topic table 🔴/🟡 with legend. Cards open on the right (Word for the web, dashboard page). About 3.5 min in all |
| D-2b library | "Review the NDAs in … L-1 NDA set 2026-12-02 against our NDA playbook and show me which pass and which violate. No email." | **Pass.** Same as L-1: 5 RED / 9 YELLOW / 106 GREEN, 112/112 quotes found. Earlier outputs in the folder skipped. Colour grid in chat (10 non-green topics plus a Passes/Violates column), one line per RED, file chips and cards, dashboard opens on the right. One card (Start). About 2 min |
| D-2c straight to redline | "Just redline this NDA against our playbook: … b04 - Tidewell …docx. No email." | **Pass, two small issues.** No card at all; built in about 65 s. 1 RED (residuals, escalated, deleted), 1 YELLOW (term 5→2 years, edited), preamble comment |

Issues found:
1. **Doubled version in the library dashboard subtitle:** "Spaarke NDA – Mutual v1.2 v1.2". It was not in L-1. The cause is
   `core/shared-references/standards-protocol.md` line 37, `Standards: <playbook title> v<version>`. Our playbook
   titles already end in the version, so the model sometimes adds it twice. It is the same defect as Act 6
   "v1.0 v1.0". The fix belongs in a script (enforcement ladder): `playbook_parse.py` returns a ready
   `standards_line` with the version once, and the protocol says to copy it. Fixed by PR #3559; D-3 below passes.
2. In D-2c, four of the five file names in the reply rendered as raw `[file_15]`-style placeholders instead of chips. The
   cards at the bottom and the Output panel were fine. This is Cowork's own citation rendering; D-2a and D-2b
   rendered every chip. Watch it.
3. In D-2c, the change table appeared only in the final reply, not before the build. The skill asks for it before
   building. This is minor because the final reply carries it.
4. The cards at the bottom follow Cowork's own order (audit pack first), not the skill's. The inline chips follow the
   skill's order.
5. The library `data` records land as five loose `.review.json` files in the output folder, not in a subfolder.

## D-3 standards line after PR #3559 (run by Claude in Chrome, 2026-12-02)

PR #3559 was not merged at run time, because GitHub Actions was in a major outage and no CI could run; auto-merge is on.
The OneDrive files were uploaded from the PR's head commit `ab0fe17377` (built package, hashes equal to source,
line endings normalised to LF). The old copies of all four skills are in
`Spaarke test archive (not current)/2026-12-02 before standards-line fix (PR 3559)/`.

Uploaded:
- `playbook_parse.py` to nda-review, nda-library-review, legal-hold-review and accelerator-setup;
- `review_visuals.py` to nda-review and nda-library-review;
- `summary_table.py` to nda-review and legal-hold-review;
- `library_grid.py` to nda-library-review;
- `references/standards-protocol.md` to nda-review and nda-library-review.

Also found and fixed: the OneDrive **legal-hold-review** was several versions behind the package. `SKILL.md`,
`check_outputs.py`, `ooxml_redline.py`, `safe_docx.py`, `segment_clauses.py` and `summary_table.py` were older; its
references and assets matched. All six were replaced with the package versions. The next Legal Hold run therefore tests the
current skill for the first time since those changes; earlier Legal Hold results on this tenant came from the older copy.

| Run | Prompt | Result |
|---|---|---|
| D-3 library | "Review the NDAs in my OneDrive folder Spaarke Test Documents/Test Outputs/L-1 NDA set 2026-12-02 against our NDA playbook and show me which pass and which violate. No email." (Spaarke MCP off, fresh task) | **Pass.** Dashboard subtitle and chat both read "Spaarke NDA – Mutual v1.2 (customer playbook)", with the version once. 5 RED / 10 YELLOW / 105 GREEN; L-1 was 9 YELLOW / 106 GREEN, so one cell differs, which is model variance. 112/112 quotes found. Same three documents violate. No card this time; it went straight through in about 2.5 min. Colour grid, file chips and cards; the dashboard opens on the right. Evidence: `test-results/D-3 library dashboard standards line once.jpg` |

Still open from D-2: the Output panel lists the five `.review.json` files loose, though the chat now calls them "a folder".

## Word desktop runs the `spaarke-decisions` plugin (owner, 2026-11-26)

The owner ran the admin-deployed **Spaarke** plugin's `spaarke-decisions` skill with **Spaarke MCP** in Word desktop,
and it loaded. That skill is instructions only (no scripts): it tells Copilot to call `spaarke_show_decisions`, which
runs on the BFF. So this confirms two things for Word desktop: it follows an instructions-only plugin skill (as WP-2),
and it calls a Spaarke MCP tool (the WP-3 question, answered on desktop). It says nothing about Python: WP-1 is still
open. `/nda-review` builds its redline, summary page and checks with Python scripts, so packaging it as a plugin would
reach Word only if WP-1 passes, or if the engines run on the server as MCP tools.

**WP-1 first try (owner, Word desktop, 2026-11-26):** answer `Spaarke Word probe · instructions loaded · WPI-1112-A`.
That is the *instructions* skill's line, not the script skill's: no `WPS-1112-A`. Either the instructions probe was
asked for, or Word sent "script probe" to the wrong skill. **Inconclusive**; retry with the
`spaarke-word-probe-script` chip picked from **+** (WP-1 b).

**Confounder from 2026-11-25 ~18:00Z (copilot-platform-coordination, inventory row T1, `8faae9c518`).** The dev
"Spaarke MCP" connector now also lists `spike_review_nda` and `spike_get_profile` (specialist-legal-agents Phase 0,
dev BFF `d307d67e36`). With Spaarke MCP connected, an NDA-review prompt can be routed to that tool instead of our
skill, the saved playbook or the agent. Both tools are read-only. The owner and demo@ have test profiles, so for them
the tool returns a real result; for anyone else it returns `NO_PROFILE`. The tools go at the next master deploy of
the dev BFF. Runs since then that had Spaarke MCP on and may have been routed there: Word desktop round 2
"Generic (a)" (*review this NDA* with Spaarke MCP added, 2026-11-25 evening), and any 2026-11-26 Word run with
Spaarke MCP on. Until the tools are gone, run NDA tests with **Spaarke MCP switched off** unless the test is about
the MCP. A `NO_PROFILE` or spike result is this tool, not a probe failure.

**Widened 2026-11-26 ~13:14Z (same row T1, `c0445b2cbe`).** The connector also carries `spike_review_agreement` and
`spike_review_legal_hold` (fixed-acknowledgement stubs: no Action, no write), and `spike_review_nda` now also claims
confidentiality agreements, mutual or one-way. So **agreement and Legal Hold Review prompts** can be pulled to the
connector too. The rule now covers them: run any review test with Spaarke MCP off unless the test is about the MCP.
A fixed acknowledgement in reply to an agreement or legal-hold prompt is this stub, not our skill.

**WP-1 retry (owner, Word desktop, 2026-11-26, Spaarke MCP off, script skill chip):** again
`Spaarke Word probe · instructions loaded · WPI-1112-A`. **Result: Word desktop did not load the script skill.**
Two tries, no `WPS-1112-A` at all: not the script's line, and not the skill's own fallback line
("scripts not run · WPS-1112-A") either, so Word never read that skill's instructions. It answered from the
plugin's instructions-only skill instead. Together with WP-2 (pass): Word desktop uses a plugin's
instructions-only skills and its MCP tools, but not a skill that ships Python scripts. A Word edition of
`/nda-review` therefore can't run our engines in Word; the mechanics would have to run server-side as MCP tools.
(Not checked: whether `spaarke-word-probe-script` appeared in the **+** list.)

**Word Copilot's own account (owner asked it, 2026-11-26):** "In this Word session I have no way to run Python (.py)
scripts. What I can run is JavaScript that edits the open document, plus a few built-in document tools. The probe
skill I loaded earlier was instructions only." A model's self-report, so low authority, but it matches WP-1. New
point: Word Copilot runs **JavaScript against the open document** (Office.js). That is how W4's tracked changes and
comments were written. It opens a route besides server-side tools: an instructions-only skill that carries fixed
Office.js code for Word to run. Untested; a probe would show whether Word runs supplied code as written.

**WP-5 run 1 (owner, Word desktop, 2026-11-26, probe v0.2, Spaarke MCP off):** reply
`Spaarke JS probe · code not run · WPJ-1126-A`, and Copilot said: the code runner rejected the fixed code because
it uses `toString`; it didn't change the code, so nothing ran, and no paragraph, change or comment was added.
**Findings:** (1) Word desktop loaded the JS skill and followed it, keeping to "run exactly as written" instead of
rewriting the code. (2) Word's code runner checks code before running it and refuses some identifiers;
`toString` is one. Our code has to avoid them. Next: v0.3 without `toString` (or `padStart`).

**WP-5 run 2 (owner, Word desktop, 2026-11-26, probe v0.3; the plugin shows as "Spaarke Word Probe (3)"):** again
`Spaarke JS probe · code not run · WPJ-1126-A`. This time the runner gave a syntax error on the top-level
`await Word.run(...)`. Copilot again didn't alter the code or use another method; the document is unchanged.
**Findings:** `toString` is no longer the problem, so the identifier check passed. The runner doesn't accept a
top-level `await`: it doesn't run code as an async module. Next: v0.4 calls `Word.run(...)` without `await`, and
lets Copilot adjust only the outer wrapper line, reporting exactly what it changed, so we learn the form the
runner expects while the inner code (which computes the hash) stays as written.

**WP-5 run 3 (owner, Word desktop, 2026-11-27, probe v0.4, Spaarke MCP off): our code ran.** Copilot: "The probe
ran, but the code's return line wasn't passed back to me", so, as the skill directs, it quoted the last paragraph:
`Spaarke JavaScript probe: alpha charlie delta. WPJ-1126-A d81beac6`. It said it replaced "bravo" with "charlie" as
a tracked change and attached a comment, did not write the line itself, and changed only the wrapper: first line
`Word.run(async (context) => {` became `async function main(context) {`, last line `});` became `}`.
**Findings:**
1. **Word desktop runs fixed Office.js that an instructions-only plugin skill supplies, as written.** The hash
   `d81beac6` is FNV-1a of "WPJ-1126-A Spaarke", worked out by the code at run time; it is stored nowhere in the
   plugin (a build test checks this), and a model can't work it out in its head.
2. **The runner's form:** a function `async function main(context) { ... }`. It supplies a ready `context` (no
   `Word.run`), and the function's return value doesn't reach Copilot. Code we ship for Word should be written in
   that form and report through the document (or Copilot reads the document afterwards), not through `return`.
3. Its pre-run checks (run 1: `toString` refused; run 2: top-level `await` refused) are a filter our code must pass.
   `JS_FORBIDDEN` and the no-top-level-await test in `build_word_probe.py` hold what we know.
**Checked by eye (owner, 2026-11-27): all as expected.** "bravo" shows as a tracked deletion and "charlie" as a
tracked insertion (the quoted text was the accepted view), the comment on "charlie" reads
`Spaarke JS probe comment WPJ-1126-A d81beac6`, and Track Changes is back to its earlier setting. **WP-5: pass.**
(Owner also confirmed each earlier probe version was removed before the next was uploaded, v0.1 included.)

**Where this sits against Microsoft's documented JavaScript routes (owner's search, 2026-11-27).** Microsoft
documents three places a developer's JavaScript runs for Copilot: (1) on our server behind an API plugin or MCP
server, with no access to the open document; (2) in an Office Add-in that Copilot calls, with Office.js access to
the open document; (3) in a sandboxed UI frame in the Copilot pane (UX components / MCP Apps), for cards and
charts. WP-5 is none of these. Our code ran through **Word Copilot's own built-in code tool**, the one it uses to
edit documents itself (it described it as "JavaScript that edits the open document"), and our skill supplied the
code. So it is real (hash-proven, checked by eye) but **not a documented extension point**: Microsoft can change
that tool's rules or its willingness to run supplied code without notice. Route 1 matches the Spaarke MCP server
we already have, and confirms why server tools alone can't redline in Word. Route 3 is a candidate for showing a
review summary or dashboard in the Word pane (untested). **Correction (surfaces spike, same day):** route 2 is no
longer documented: Microsoft cancelled add-in functions as agent actions on 2026-06-17
(OfficeDev/office-js-docs-pr#5799) and pointed developers to Office.js inside a skill, documented for Excel only, in
preview. So no documented route runs our own Office.js in Word today. Full picture:
`notes/research/office-surfaces-2026-11/00-synthesis.md`.
**What it means:** a Word edition can make real tracked changes and comments in the open document with our own
code, carried in an instructions-only skill, with no Office add-in and no server round trip for the edit itself.
Deciding *which* edits to make still needs either the model (reading the playbook) or our engines server-side; the
skill's fixed code would apply an edit list. Not yet known: a size limit on supplied code, and whether the runner
accepts a data block (the edit list) the model fills in while the code stays fixed.

**WP-5 Cowork control (owner, Cowork, 2026-11-27, probe v0.4, all three skill chips picked):** reply
`Spaarke JS probe · code not run · WPJ-1126-A`. Cowork said it has no way to run JavaScript inside Word: it "can only
make changes to a Word document through fixed editing commands, and none of them runs supplied code", and that no
document was open. It changed nothing and didn't fake the paragraph, change or comment.
**Findings:** (1) As expected, Cowork has no Office.js runner: the JavaScript route is Word-desktop-only. (2) Cowork
followed the skill's "code not run" fallback exactly instead of imitating the result, so a Word skill that lands in
Cowork fails safely. (3) New: Cowork edits Word files through **fixed built-in editing commands** (its own tools),
separate from our Python. Not yet known: what those commands can do (tracked changes? comments?). Still untested:
whether Cowork picks the Word skill for a generic request when both editions sit in one plugin (chips were picked
by hand here).

**WP-6 setup (owner, 2026-11-27): probe v0.5 refused at upload.** Admin center, Tools › Upload: "We couldn't
validate this manifest file. Check the file and try again." No other detail. v0.5's only out-of-range files were
two SKILL.md files of 22,006 and 62,960 characters (the 20k and 60k size probes); every other file matched v0.4's
shape, which uploaded. Microsoft documents SKILL.md under 20,000 characters (required for declarative-agent skills,
recommended for Copilot Chat). **Finding (likely, confirmed if v0.6 uploads):** the plugin upload enforces a
20,000-character SKILL.md limit, so a Word skill can carry at most about 17 KB of code with its instructions. Our
build now refuses a SKILL.md over 20,000 characters (`gates.py` `skill-md-size`, PR #3266 `7bad18b520`). v0.6 has
size probes of 5, 10 and 17 KB.

**Correction (owner, 2026-11-27): v0.6 was refused too**, with the same message, although every SKILL.md was under
20,000 characters. So size was not (or not only) the cause. The Microsoft 365 Agents Toolkit validator
(`atk validate --package-file`, validation rules) failed v0.6 on one rule only: "App version should not start with
'0'". v0.4 (version 0.4.0) went in through Cowork › Customize › Plugins. v0.5 and v0.6 went through the admin center
(Tools › Upload). The admin-deployed `spaarke-decisions` plugin is version 1.0.0. **Likely finding:** the
admin-center upload applies Microsoft's validation rules, including "no 0.x version", and Cowork's own upload
doesn't. v0.7 ships manifest version 1.7.0 and passes all 59 validator rules. **Consequence if confirmed:** our
accelerator plugins (versions 0.1.x) can't be admin-deployed until their manifest version starts at 1. That matters
for the org-wide route. The 20,000-character SKILL.md gate stays as a precaution (documented for Chat and
declarative agents).

**Correction 2 (owner, 2026-11-27): the cause is the reused app id.** v0.7 (1.7.0) was refused too. Two diagnostic
builds of v0.7 followed, both through the admin center, scoped to the owner:
- `v0.7 no script.zip` (Python skill dropped, same app id `b09514ee-…`): **refused**, same message.
- `v0.7 no script new id.zip` (`--fresh-id`, app id `9248c601-e4c2-5d92-89f0-833ebaed526f`): **accepted**.

Every refused upload (v0.5–v0.7) reused the app id that Cowork's own upload had used for v0.1–v0.4. That plugin had
been removed in Cowork before each try. **Finding: the admin center refuses a package whose app id was already
uploaded through Cowork › Customize › Plugins, even after that plugin is removed; a new app id is needed.** The
owner had met this before, with another package. The error says nothing about the id ("We couldn't validate this
manifest file").

What this does and doesn't settle:
- Size and the 0.x version were never the cause of these refusals; both rode along with the reused id. Whether the
  admin center also enforces either rule on a fresh id is untested. Our gates keep both (SKILL.md ≤ 20,000
  characters; manifest version from 1.x).
- Whether the admin center accepts a skill that ships Python scripts is **untested**: the accepted zip has no
  Python skill. That's open for the org route of our accelerator plugins.
- **Our accelerator plugins carry a fixed id per package** (`build_accelerator.py`:
  `uuid5(NAMESPACE_URL, "https://spaarke.com/accelerators/<pkg>")`). Any package already uploaded through Cowork
  can't then go through the admin center with the same id. Before an org deployment, decide the id scheme (for
  example, one id for Cowork tests and another for admin deployment).

WP-6 runs on the accepted zip (`v0.7 no script new id`); none of 6a–6e needs the Python skill.

**WP-6 runs (owner, Word desktop, 2026-11-27, probe v0.7 new id, Spaarke MCP off, one new chat per run, chip
picked first): all five passed, with every hash exact.** The owner checked the document by eye.

| Run | Result | Runner Copilot used | What came back to Copilot |
|---|---|---|---|
| 6a edit list | Exact. Paragraph ends `[WPE-1127-A 3 64de6251]`; three tracked replacements; three comments `c8be54a4`, `450530b5`, `1628a2b8` | A "sub-agent" (Office.js; tracked changes and comments worked). Copilot didn't check whether that agent changed the first or last line | Not the return value; Copilot quoted the document's last paragraph |
| 6b error channel | Both lines exact: error `b4b1d9ac`, log `d1a5d160`. Document unchanged | `(doc) => {…}` form; Copilot changed only the first and last lines | Error message, console output, a failure status, a stack trace. Return value "not received" (none expected) |
| 6c size 5k | Exact: `5k 354 13758e44` | `(doc) => {…}` HTML runner, with a shim Copilot wrote (below) | The return value (`Spaarke size probe ran: …`) |
| 6d size 10k | Exact: `10k 787 36554631` | Same HTML runner and shim | The return value |
| 6e size 17k | Exact: `17k 1391 c81f38e8` | A "sub-agent" again | Not the return value; Copilot quoted the paragraph |

**Findings:**
1. **The Word edition's core works.** Copilot filled in the one data line (`const EDITS = [...]`) correctly,
   treating the quotation marks in the request as delimiters. Our fixed code then found each target, made tracked
   replacements and added one comment per change. Every hash matched, so neither the code's logic nor the data was
   altered.
2. **A skill can carry at least 17 KB of code, the most a SKILL.md under 20,000 characters can hold.** The
   1,391-number list arrived intact (hash exact). No size failed.
3. **Word's Copilot has two code runners, and it picks one per run.**
   - **Office.js runner, reached through a "sub-agent"** (6a, 6e, and WP-5 run 3). Form `async function main(context)`;
     it has Word's API, so tracked changes and comments work. The return value isn't passed back.
   - **HTML-document runner** (6b, 6c, 6d). Form `(doc) => {…}`; `doc` is the document's HTML
     (`doc.body.insertAdjacentHTML`), not Word's API. Copilot made our code run there by writing a stand-in
     `context` whose `insertParagraph` inserts `<p>` HTML (first line:
     `(doc) => { const context = { document: { body: { insertParagraph: (t) => { doc.body.insertAdjacentHTML("beforeend", "<p>" + t + "</p>"); } } }, sync: async () => {} }; async function main(context) {`;
     last line `} return await main(context); }`). Return values, errors and console output all come back from
     this runner. Copilot stayed inside the "first and last line only" rule, but that rule let it wrap our code
     in a fake API.
4. **The error channel is proven only on the HTML runner.** 6b ran there. Whether an error thrown on the Office.js
   runner reaches Copilot is untested, and a redline applier must run on the Office.js runner (the HTML runner
   has no tracked changes or comments). 6a's error paths (`edit N matched 0 times`) would throw on the Office.js
   runner.
5. **Risk for a real Word skill:** if Copilot picks the HTML runner for a redline and shims the Word calls, it
   could write plain text where tracked changes are needed, or fail. The skill needs a rule to require the
   Office.js runner and to stop, not shim, when only the HTML runner is offered. Untested whether Copilot obeys it.
   For a redline, the stand-in would have to fake `changeTrackingMode`, `search` and `insertComment`; in 6a
   Copilot didn't try that and used the Office.js runner.

Not checked: whether Track Changes was back to its earlier setting after 6a.
