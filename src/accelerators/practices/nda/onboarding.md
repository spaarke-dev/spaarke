# Onboarding module: NDA

Copied into `spaarke-accelerator-setup/references/onboarding-nda.md` at build time.

## Extra questions (Full path only)

1. Which NDAs do you see most? Inbound from counterparties / Our own paper / Both
2. Any positions you always hold? (free text: for example "never accept residuals", "Florida law")
   Map each one to ONE topic id from `references/topics.json` (for these examples `nda.residuals` and
   `nda.governing-law-venue`) and show the mapping before saving. Record them in the profile under
   "## House positions", one per line as `<topic id>: <the user's words>` (each on one line, never
   wrapped; the id plain, for example nda.residuals: never accept residuals). A position that fits no topic
   is written as the user's words alone (no id); the review places it by judgment. None: write `(none)`.
   Do not edit the playbook here: house positions override it on their topic in every review.
3. Who usually signs? (free text, for the housekeeping check)

## Recommended skills

| Skill | Why |
|---|---|
| spaarke-nda-review | Packaged redline set against your playbook |
| Spaarke general contract review (when available) | Non-NDA contracts; outside this accelerator until then |
| Word legal plugin | Quick in-place review of a document open in Word |

## Sample document

`assets/sample-nda.docx`: synthetic mutual NDA between Bluefin Robotics, Inc. and Harbor
Analytics LLC, with deliberate issues (marking-only definition, derived-data clause, short term,
residuals, out-of-state exclusive venue). Not a real agreement.
