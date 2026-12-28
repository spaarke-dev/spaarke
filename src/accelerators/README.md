# Spaarke legal accelerators

Practice accelerators for Microsoft 365 Copilot Cowork and the Word legal plugin (design:
`projects/spaarke-legal-ai-accelerator-r1/design.md`). **Status: NDA release candidate (1.0.0-rc.1).**

```
core/
  engines/            Python run in the Cowork sandbox (stdlib + lxml only), except render_word_playbook.py
    probe.py            what the sandbox can run
    segment_clauses.py  section map + unique paragraph keys
    playbook_parse.py   Markdown playbook -> JSON; closed topic ids
    playbook_import.py  four-column Word playbook (create-playbook / Word format) -> our Markdown, rows mapped to topic ids
    ooxml_redline.py    edit plan -> surgical tracked changes, comments, bookmarks; external + clean copies
    summary_table.py    page-1 linked summary (internal redline)
    check_outputs.py    blocking checks incl. untracked-edit detection
    xlsx_lite.py        stdlib .xlsx writer: styled cells, links, native bar charts with cached values
    review_visuals.py   review dashboard (static HTML + SVG) and audit pack (.xlsx) from review.json + plan
    library_grid.py     documents x topics grid (.xlsx) and heatmap (HTML); quotes checked against the text
    markup_reader.py    tracked changes + comments (.docx) or [-…-]/[+…+] text markup -> change list with anchors
    render_word_playbook.py  four-column and readable (table-free) Word playbooks; needs python-docx, so the
                        build imports it and other callers use its CLI (--help); not shipped in the skills
    tests/              unittest on generated fixtures (must-fire + must-not-fire)
  schemas/            edit-plan, review-result, legal-playbook, key-term-columns, markup-changes (JSON Schema)
  shared-references/  guardrails, standards protocol, playbook format, key-term columns (copied into the skills whose accelerator.yaml lists them)
  skills/spaarke-accelerator-setup/
practices/nda/
  accelerator.yaml    what the build assembles; its top-level `standard:` declares the one mutual NDA standard
  topics.yaml         topic catalogue: the join key
  positions/          the NDA playbooks: the declared mutual standard (library playbook and the skills' baseline-mutual.md)
                      and the one-sided Receiving and Disclosing baselines (baseline-receiving.md, baseline-disclosing.md)
  samples/            sample customer playbook
  skills/spaarke-nda-review/
  agent/              Agent Builder instructions (the recipe's text)
  evals/              corpus generator, expected issues, behaviour cases, local e2e runner
  onboarding.md, sources.md
practices/msa/, services/, licence/, dpa/   contract types (D-A13 Phase 1; test content until an attorney approves it)
  topics.yaml         topic catalogue with party_sides
  positions/          baseline seed playbook for one side
  key-terms.yaml      default columns for a key-term compare (core/shared-references/key-term-columns.md)
  evals/              golden-NN.yaml + corpus/ (clean, redline, text markup) from build/build_contract_corpus.py
practices/legal-hold/   non-contract type: no sides (playbook_parse --no-side)
  accelerator.yaml, topics.yaml, positions/, agent/
  skills/spaarke-legal-hold-review/
build/
  Build-Accelerator.ps1  entry point (one practice: plugin, skills, Word playbooks)
  build_accelerator.py   assemble, gate, test, package
  Build-Package.ps1      entry point for the individual-base package (runs the nda build first)
  build_package.py       Documents/ tree + two zips; package_docs.py writes its Word documents
  gates.py               lint rules for skills, plugins and packages (tests in build/tests)
  out/                   generated (git-ignored)
```

## Build

```powershell
./build/Build-Accelerator.ps1 -Practice nda
```

Needs a real Python 3.9+ (not the Windows Store stub) with `pyyaml`, `python-docx` (1.2 or later: the contract golden-set builder adds Word comments), `lxml`.
Tests: `python -B -m unittest discover -s .` in `build/tests` and `python -B -m unittest discover -s tests` in `core/engines`
(`jsonschema` adds the schema checks; the golden-set corpus needs `git lfs pull`). CI runs both on every non-docs pull request and
master push: `ci-standalone-checks.yml`, job `accelerator-tests` (advisory, not a required check).
Outputs in `build/out/nda/`:

| Output | Use |
|---|---|
| `t0/spaarke-nda.zip` | Cowork: Customize › Upload plugin (unified manifest, `agentSkills[]`) |
| `t0/spaarke-nda-claude-format.zip` | Claude-format plugin, to test conversion (spike S1) |
| `t0/skills/<name>/` and `.zip` | Copy to OneDrive `Documents/Cowork/Skills/`, or upload a single skill |
| `t0/word-playbooks/*.docx` | Word copy (Microsoft's four columns, checked at build) for the Word legal plugin: Review contract › New playbook › Attach from Cloud. |
| `e2e/` | Local end-to-end outputs on the synthetic corpus |
| `manifest.json` | Versions, gate results, SHA-256 of every output |

### Individual-base package

```powershell
./build/Build-Package.ps1          # nda build, then the package; -SkipNdaBuild when out/nda is current
```

Outputs in `build/out/package/`: `Spaarke Legal Accelerator - Individual base v<version>.zip` (extract into
OneDrive `Documents/`: `Cowork/Skills/...` and `Cowork/Playbooks/...`) and `Spaarke test documents v<version>.zip`.
`<version>` is the `accelerator.yaml` version (for example `1.0.0-rc.1`), the same one every skill shows; the
NDA and Legal Hold accelerators must have the same version or the package build fails.
Gates: unique file names under `Cowork/Playbooks/`, paths of at most 200 characters, a custom
instruction of at most 1,500 characters, no answer-key material. The test documents come from the
POC kit (`--kit`, default `projects/spaarke-legal-ai-accelerator-r1/notes/poc-e2e`).

## Rules

Engines: stdlib + `lxml`; no network, no secrets, no LLM calls; JSON in/out; `--help`; exit codes
documented in each file; never `xml.etree` for writing. Each skill carries its own copy of the
engines it needs and stays within 20 files / 10 MB (gated). Test fixtures never ship.

Release gates (build/gates.py, tests in build/tests):
- **One version.** `practices/<p>/accelerator.yaml` `version` is the only hand-written version. The build writes it into each
  built skill (`metadata.version`, the `{{version}}` token in skill text, the `review_visuals.py` footer constant) and the
  `version-stamp` rule fails on any other value, including a skill naming itself `<skill> v<other>`. The agent recipe
  instructions take the token too, and the package's number (`build_package.py` `VERSION`, zip names, Read me) is read
  from accelerator.yaml. The Teams manifest takes numbers only: `1.0.0-rc.N` becomes `0.99.N`, `1.0.0` stays `1.0.0`.
- **Status.** `status` is one of `mvp-test`, `release-candidate`, `release`; anything else fails the build.
- **Model language.** Each shipped playbook (a `playbooks:` entry not marked `sample: true`, and the package's library
  playbooks) must give every non-retired topic model language, or say `Model language: n/a` on purpose. With
  `status: release` in accelerator.yaml a gap fails the build; with the other statuses it prints a WARNING with the topic ids.
- **Verbatim wording.** `playbook_parse.py <playbook> --topics ... --check-plan edit-plan.json` fails (exit 4) when a whole
  clause (a find `*` replacement, or an inserted full sentence) written for a topic with model language is not made
  of that wording's sentences, word for word and in order (design rule 5.7-14). Party role names adapted to the
  agreement's defined terms, part of the model language, a swapped state and a clause inserted on a topic whose
  model language is `n/a` are `warnings`; a whole
  clause with no or an unknown topic is `unchecked`; with `--profile`, house-position topics are `skipped`.
