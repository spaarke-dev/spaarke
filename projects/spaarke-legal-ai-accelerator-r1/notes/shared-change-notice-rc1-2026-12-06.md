# Shared-change notice: accelerator RC1 (2026-12-06)

The owner's rule (2026-12-06): "it is important that there is coordination between the AI related projects so that any shared files OR shared processes are aligned and consistent."

This note lists every change in accelerator RC1 that touches something another AI project also uses. It is grouped by the D7 single-sourced items in `projects/spaarke-ai-platform-consolidation-r1/coordination/coordination-map.md`.

Sent to:
- spaarke-ai-platform-consolidation-r1 (builds the D7 drift checks)
- intake-pipeline-r1
- specialist-legal-agents-r1
- accelerator-claude-r2

None of these changes lands on master until the affected owners have replied.

## D7-1: the NDA standard (content owner: intake-r1; the accelerator writes the playbook text)

| Change | Status | Who else must change |
|---|---|---|
| **Mutual v1.3** replaces Mutual v1.2. It has 24 topics; 20 carry model language and 4 are `Model language: n/a`. It was written from Fable-level research using CC BY sources (Common Paper, Bonterms). | Draft at `notes/nda-playbooks-rc1/`; `CHANGES.md` lists the changes by topic | BFF (`PinnedNdaStandard.cs`, embedded resource, parity test, "Mutual v1.2" stamps, seam/live tests). claude-r2's v1 kit, whose positions seed comes from this standard |
| New one-sided baselines: **Receiving v1.0** (20 topics) and **Disclosing v1.0** (24 topics) | Draft, same folder | The server reviews mutual only today. It must either add side selection or record this as a known difference between the editions |
| Order: (1) accelerator cleanup PR; (2) content PR adds v1.3 and the side baselines and keeps the v1.2 file; (3) BFF PR moves to v1.3; (4) the accelerator deletes v1.2 | **Agreed by intake, 2026-12-06.** Step 3 belongs to intake; the specialist reviews only where it touches `IAgreementAi`. **The owner decided on 2026-12-06, in intake's session: "yes ensure all resources are aligned".** The server moves to Mutual v1.3, mutual-only for R1 (recorded in intake's `notes/decisions.md`). Intake starts step 3 when we tell it step 2 has merged. Step 4 (delete v1.2) comes only after intake's step-3 PR merges. Send intake the topic-id diff with the content PR | — |

**Closing the gap between steps 2 and 3** (consolidation pointed it out on 2026-12-06: from step 2 until step 3, the accelerator would ship v1.3 while the server still reviews against v1.2, and nothing would fail):
- Steps 2 and 3 merge back to back. Intake prepares its step-3 PR in parallel, from the content PR's branch, and it merges straight after ours.
- The content PR declares the shipped NDA standard in one place, `practices/nda/accelerator.yaml`. Today the path is hard-coded in `build_package.py:82` and `:95`.
- `build_package.py`, the skills' `references/baseline-mutual.md` and the parser's provenance line all read that declaration.
- Consolidation's D7-1 check compares the BFF pin with that declaration, not with a file name.
- No UAT build is made from master between the two merges.

**Refined 2026-12-06 after consolidation's D7-1 guard** (PR #3851, a blocking ArchTest). The guard compares the BFF pin with the file named by `standard: { source: practices/nda/positions/<file>.md }` in `practices/nda/accelerator.yaml`. It counts only referenced files and skips one-sided ones.

- **Step 2:** the content PR adds v1.3, Receiving and Disclosing. It declares `standard:` pointing at **v1.2**, and every accelerator reference follows the key: skill baselines, package playbook, Word copy and build tests.
- **Step 3:** intake's re-pin PR moves the BFF pin and flips the `standard:` line to v1.3 **in one commit**.
- **Step 4:** delete v1.2.

**Progress (2026-12-08):**
- Step 1: #3839 merged (64404e02).
- Step 2: #3855 merged on 2026-12-07 (60a29206) and synced to the work branch (41dbc82eae).
- Step 3: #3857 has the owner's go and auto-merge is on. It was rebased onto master after step 2.
- Step 4: not started. Send a notice before the PR, which needs the owner's go.
- Consolidation was told on 2026-12-08, including the new shared-file fact: `evals/expected/nda-01-golden-plan.json` is read as-is by intake's tests and harness, and `LiteralGoldenPlanContractTests` guards it.
- **#3839 and #3851:** whichever merges second removes #3851's four KnownDrift lines for `baseline-mutual.md`.

**Topic ids, Mutual v1.2 → v1.3:** the same 24 ids. None renamed, added or removed (checked 2026-12-06 against the `## topic:` headings). Disclosing v1.0 uses the same 24 ids. Receiving v1.0 omits four by design: `nda.one-sided-carveouts`, `nda.reverse-engineering`, `nda.data-use-licence-back`, `nda.trade-secret-preservation`.

**Known difference between the editions (agreed with intake, 2026-12-06):** the server stays mutual-only for R1. Picking a Receiving or Disclosing standard needs a request-level "our side" input, and the server's entry points don't collect one yet. The accelerator picks the side baseline in its standards protocol. Applies unless the owner decides otherwise.

**Intake's step-3 scope:**
- `Sprk.Bff.Api.csproj:280–281` (file name and LogicalName)
- `PinnedNdaStandard` (it parses `## topic:` headings, so topic ids must stay stable)
- the `agreement-edit-plan` prompt: n/a means no clause to insert, comment only
- NDA-harness fixtures and seam tests
- doc examples in `IntakeHarnessContracts`/`NdaIntakeHarness`
- the live dev Action and Binding, if their prompt names the version

Nothing on the server depends on a fixed count of 24 topics.

## D7-2: deterministic engines (`src/accelerators` is the source)

The CLI contract is unchanged. Every change is additive:
- `playbook_parse.py` reads `Model language: n/a`, `none` or `-` as "no clause by design". The parse output gains `model_language_na: true`, an optional field in `legal-playbook.schema.json`.
- `playbook_parse.py --check-plan plan.json` is a new mode. It returns `{checked, violations, ...}` and exits 4 on violations, 2 on an unreadable plan. Review fixes in progress add `warnings`, `unchecked` and `skipped` lists.
- `ooxml_redline.py`, `check_outputs.py` and `edit-plan.schema.json` are unchanged.

Intake's engine image builds from these files, so it picks the changes up at its next build.

## D7-3: positions schema and topic ids (content owner: specialist)

- Topic ids are unchanged. All three RC1 playbooks parse against the same `topics.yaml`.
- The Receiving baseline covers 20 of the 24 topics. Topics that do not apply to a one-sided receiving NDA are omitted by design.
- The only schema change is the optional field `model_language_na`.

## D7-4: review rules (skill text owner: accelerator; Action prompt owner: intake)

These rules change in the Cowork skill text. The `agreement-edit-plan` Action prompt should match them, or the drift check should flag the gap:

1. **Model language is inserted word for word.** When a clause is missing or must be replaced, the edit inserts the playbook's model language unchanged, except that party role names are changed to the agreement's own defined terms. Wording already in the clause is not inserted again. This is checked by `playbook_parse.py --check-plan`.
2. **`Model language: n/a` means no clause by design.** The review does not insert a clause for that topic.
3. **No disclaimers on outputs.** Only the provenance line naming the playbook applied remains (owner, 2026-12-04).
4. **The shipped baseline's provenance line is produced by the parser, not by prose.** The fix is in progress.

## D7-5: package rules

- The plugin is renamed from `spaarke-nda-mvp` to `spaarke-nda`, giving the new app id `622bf89e-afd3-5a07-bc95-c3dbb235a77c`.
- The package build marks the plugin NOT UPLOADABLE until the register has a row for it. UAT uses skill folders, so no tenant upload happens now. Any plugin upload gets an R4 row first.
- `check-copilot-packages.py` runs on every build. Release-candidate and release builds run in product mode.

## Notice 2 (2026-12-08): step 4 and the edit-plan side enum

Both need the owner's go. Each is its own PR, in this order.

**A. Step 4: delete `positions/Spaarke NDA – Mutual v1.2.md`.** #3857 merged (07807aec, 2026-12-08); the key and the BFF pin both name v1.3.
- In the PR: the file deletion; `StandardKeyFormTests.PATH` in `core/engines/tests/test_playbook_model_language.py` → v1.3; drop the v1.2 entries from the expected dictionaries in `test_release_gates.py:559` and `test_playbook_model_language.py:338`; `practices/nda/sources.md` names v1.3.
- Not touched: v1.2 strings that do not read the file: the synthetic fixtures in `tests/Spaarke.ArchTests/D7SharedNdaStandardGuardTests.cs` (consolidation), the `sprk_sourcestandard` stamps in `tests/unit/domain/Dataverse/*` (intake), and parser tests using an "Acme NDA – Mutual v1.2" sample.
- Nothing outside `src/accelerators` reads the file (the BFF reads its own pinned copy). Intake OK (2026-12-08), on condition: A waits until v1.3 is live on dev (intake's E1). Intake moves its own `Mutual v1.2` stamp fixtures to v1.3 in its next PR.

**B. Widen `edit-plan.schema.json` `review_basis.side`** from the three NDA sides to the ten in `legal-playbook.schema.json` `meta.side` (adds customer, supplier, provider, licensor, licensee, controller, processor), plus a release-gate test that the two enums stay equal. Raised by specialist-legal-agents-contracts-r2 (task 010). It is additive. **Correction (intake, 2026-12-08):** the BFF embeds a copy, `src/server/api/Sprk.Bff.Api/Services/Ai/PublicContracts/Standards/edit-plan.schema.json`, and `EmbeddedEditPlanSchema_IsTheAcceleratorsSchema` (`tests/integration/contract/Catalog/AgreementEditPlanActionContractTests.cs:442`) compares it with ours as JSON, so the PR updates BOTH files in one commit (intake permits that one edit and reviews; the contract test and ArchTests must pass on the branch). `infra/dataverse/outputschemas/agreement-edit-plan.schema.json` has no side enum. Live on dev at the next BFF deploy. Specialist agreed (90bb812fd9); tell specialist when B merges. Until it lands, specialist omits `side` for MSA/DPA/licence/services plans.
**Notice 2 outcome (2026-12-09):** A merged as #3974 (93312271) and B as #3945 (7be95c68). D7-1 is complete. Specialist re-baselined its joined ratchet (8dbec9ef36).

## Notice 3 (2026-12-09): move the Word playbook renderer into core/engines (D7-2)

Agreed in outline with specialist-legal-agents-r1 and intake-pipeline-r1 (2026-12-08). The PR waits for replies to this notice and for the owner's go. It lands alone, before the specialist's export-playbook operation.

**In the PR:**
- `git mv src/accelerators/build/render_word_playbook.py src/accelerators/core/engines/render_word_playbook.py`. It is a move, not a copy, so consolidation's D7-2 copy rule stays green.
- Add a `main()` CLI. Its Python API (`render_table`, `check_table`, `render_readable`, `check_readable`, `word_name`, `table_rows`) is unchanged:
  `render_word_playbook.py PLAYBOOK.json CATALOGUE.json --out OUT.docx [--topic-ids none|instructions|topic] [--preface PREFACE.json] [--check]`
  - PLAYBOOK.json is `playbook_parse.py` output. CATALOGUE.json is the generated `topics.json`.
  - `--preface` is a JSON list of `[kind, text]` pairs, where kind is `h`, `para`, `bullet` or `bullet2`.
  - `--check` re-reads the written file with `check_table`.
  - Exit codes: 0 ok, 2 bad input, 3 check failed.
- Move `build/tests/test_render_word_playbook.py` to `core/engines/tests/`, with its path fixed, and add CLI tests (must-fire for exit 2 and 3).
- `build_accelerator.py`, `build_package.py` and `build/tests/test_package.py` keep `import render_word_playbook`; `core/engines` is already on their `sys.path`. Update the `README.md` tree line.

**What others should know:**
- **Intake (engine image):** this is the first `core/engines` module that imports **python-docx** (at load). The Dockerfile's `COPY src/accelerators/core/engines/*.py /app/engines/` puts it in the image. Your `--help` check covers four named engines and the azure-import grep is unaffected, so the build passes, but the module cannot run in the image until python-docx is installed. The specialist's export-playbook operation adds pinned python-docx to `requirements.txt`, and you review that. Nothing changes in the image's behaviour now.
- **Consolidation (D7-2 guard):** the module is picked up as an engine with no guard change. No copy is left in `build/`.
- **Specialist:** your export-playbook operation calls the CLI above, or imports the module from `/app/engines`.
- **Not changed:** the CLI contract of every existing engine; the skills' `engines:` lists (the renderer is not shipped in skills); the Word copies the build produces (same functions, same inputs).
- **CI:** the "Accelerator tests (build + engines)" job already installs python-docx, since the build tests need it.

**Asked:** reply OK or changes, from intake, consolidation and specialist. accelerator-claude-r2: FYI only (no reference to the renderer outside `src/accelerators`).
**Replies (2026-12-09):** intake OK (python-docx pin reviewed with the specialist's export operation). Consolidation OK, with one change: move the README.md:48 line to the core/engines listing, and run tests/Spaarke.ArchTests on the PR branch once it has the D7-2 guard. Specialist/contracts-r2 OK (task 014-C calls the CLI). Clarified: --topic-ids defaults to none; --check writes OUT.docx, re-reads it with check_table, and on problems deletes it and exits 3.

**Notice 3 outcome (2026-12-09):** #4002 merged (7c6dfc81) after OKs from intake, consolidation and specialist/contracts-r2 and the owner's go; every check was green. The specialist's export-playbook operation (014-C) can start.
