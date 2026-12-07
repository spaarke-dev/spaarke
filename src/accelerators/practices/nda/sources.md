# NDA content sources (design §8.5)

Checked 2026-10-31; the playbooks of 2026-12-06 added 2026-12-06. `Spaarke NDA – Mutual v1.2.md` is in
our own words. `Spaarke NDA – Mutual v1.3.md`, `Spaarke NDA – Receiving v1.0.md` and
`Spaarke NDA – Disclosing v1.0.md` adapt CC BY 4.0 model-form text, pinned below with its attribution;
positions and rationales are ours. Pin and hash a source here before adapting any of its text
(provenance record fields from OpenAgreements: `source_url`, `license`, `allow_derivatives`,
`attribution_text`, `source_sha256`).

| Used for | Source | Licence | How used | Pinned |
|---|---|---|---|---|
| Baseline structure (mutual) | Common Paper Mutual NDA **v1.0** (cover page + standard terms), https://commonpaper.com/standards/mutual-nda/1.0/mutual-nda-cover-page-and-standard-terms-docx | CC BY 4.0 | Structure and coverage of `positions/Spaarke NDA – Mutual v1.2.md` (shipped in the skills as `references/baseline-mutual.md`); wording ours. Also a tenant test document (not stored in the repo) | Fetched 2026-11-01; .docx 28,664 bytes; SHA-256 `18E07001C3EBFC749833E10836EDA4FE0D302AB0A7519A0388696BE3DF86B566` |
| Model language: definition, oral disclosure, the three exclusions, purpose, representatives, compelled disclosure, no license, return, term, remedies, assignment, governing law, confidentiality of agreement | Common Paper Mutual NDA, Standard Terms and Cover Page, **Version 1.0**, https://commonpaper.com/standards/mutual-nda/1.0/ (text: https://raw.githubusercontent.com/CommonPaper/Mutual-NDA/main/Mutual-NDA.md) | CC BY 4.0; derivatives allowed | Wording of §§ 1 to 11 and the cover-page trade-secret phrase adapted (roles renamed, clauses split by topic, one-sided variants written) in `positions/Spaarke NDA – Mutual v1.3.md`, `positions/Spaarke NDA – Receiving v1.0.md` and `positions/Spaarke NDA – Disclosing v1.0.md` | Read 2026-12-06; `Mutual-NDA.md` SHA-256 `51accb97035821280371ff3088871e3866927ef0ce60e64ed5244883f11b6cfe` |
| Model language: same topics, plus reverse engineering (§ 3(d)), the receiving freedom-to-operate sentence (§ 8) and the equitable-relief venue exception (§ 10) | Bonterms Mutual NDA (**Version 1.0**), © 2021, https://bonterms.com/forms/bonterms-mutual-nda-v1/ (text: https://raw.githubusercontent.com/Bonterms/Mutual-NDA/main/Mutual-NDA.md) | CC BY 4.0; derivatives allowed | Wording of §§ 2 to 12 adapted as above, in the same three files | Read 2026-12-06; `Mutual-NDA.md` SHA-256 `f8657f44186a3c19e2999c060df375758c73ed0b0d318fe1ef924a4a9db0e1d7` |
| Model language: `nda.data-use-licence-back` | Common Paper AI Addendum, https://raw.githubusercontent.com/CommonPaper/AI-Addendum/main/AI-Addendum.md | CC BY 4.0; derivatives allowed | Training bar (§ 4.7) and the meaning of "train" (§ 1.3: use of data "to create or improve a Model") adapted into an NDA clause in `positions/Spaarke NDA – Mutual v1.3.md` and `positions/Spaarke NDA – Disclosing v1.0.md` | Read 2026-12-06; SHA-256 `49d44a8ef0d5b0cadfc75abda509683d30e6a45af4ab29c6304a1e1a4d544be7` |
| Model language: `nda.whistleblower-dtsa` notice | 18 U.S.C. § 1833(b)(1), (2), https://www.govinfo.gov/content/pkg/USCODE-2023-title18/html/USCODE-2023-title18-partI-chap90-sec1833.htm | Public domain (U.S. statute) | Statutory text tracked, in the same three files | Read 2026-12-06 |
| Rationales (citation only) | 18 U.S.C. §§ 1836, 1839; 6 Del. C. §§ 2001, 2007, 2708; 17 C.F.R. § 240.21F-17(a) | Public domain | Cited by section; no text copied | Read 2026-12-06 |
| Own wording | Spaarke Legal Engineering | Spaarke | Reporting savings sentence, trade-secret preservation, copying and breach notice, receiving designation and oral-summary rules, regulated-entity sentence, recall right on assignment, all positions and rationales | n/a |
| Sample customer playbook | Spaarke POC session 2026-10-30 (`notes/poc-2026-10-30-cowork-nda-review.md` App. B) | Spaarke | `samples/acme-nda-disclosing.md` | n/a |
| Eval topic seeds | ContractNLI hypotheses (Koreeda & Manning, 2021) | CC BY 4.0 | `contractnli` field in `topics.yaml` (names only) | Pending: check names against the dataset release |
| Synthetic corpus | Authored by Spaarke | Spaarke | `evals/corpus/` via `build_corpus.py` | n/a |

**Not used (licence):** oneNDA (CC BY-ND: benchmark only, no derivatives); see design §8.5 "do not use".
**Not adapted:** Bonterms Playbook of Additional Terms (licence of the file not confirmed; research source only); NIH
templates, market reports and law-firm commentary (basis for positions only, no wording).

**Attribution text** (each playbook that adapts the text also names its sources in its "Sources" paragraph):
- "Based on the Common Paper Mutual Non-Disclosure Agreement (Version 1.0), available at commonpaper.com, licensed
  under CC BY 4.0. Modified by Spaarke."
- "Based on the Bonterms Mutual NDA (Version 1.0), © 2021, free to use under CC BY 4.0. Modified by Spaarke."
- "Based on the Common Paper AI Addendum, available at commonpaper.com, licensed under CC BY 4.0. Modified by Spaarke."
