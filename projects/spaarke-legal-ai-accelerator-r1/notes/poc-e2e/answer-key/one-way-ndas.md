# One-way NDAs: answer key (DO NOT upload to SharePoint or OneDrive)

Written by make_one_way.py for RC1 proof pass P4. Status as the review skill classifies it; action "edit + flag" means redline and flag the Prohibited hit to the user; "escalate" means flag for a senior attorney.

## Corvane Labs One-Way Non-Disclosure Agreement

- Acme's role: **receiving**. Playbook: Spaarke NDA – Receiving v1.0.

| Topic | Expected | Action | Why |
|---|---|---|---|
| nda.definition-unmarked | fallback | none | two-part test (the Fallback); Preferred is a marking rule |
| nda.oral-disclosure | deviation | edit | protected with no condition: below the Fallback; redline, no escalation (Prohibited is n/a) |
| nda.exclusion-prior-possession | deviation | edit | proof limited to contemporaneous written records (Prohibited); escalate only if refused |
| nda.exclusion-independent-development | deviation | edit + flag | no-access requirement (Prohibited); add the freedom-to-operate sentence |
| nda.exclusion-third-party | fallback | none | rightfully received without restriction (the Fallback) |
| nda.purpose-limited-use | deviation | edit + flag | "highest degree of care" (Prohibited) |
| nda.representatives | compliant | none | Preferred |
| nda.compelled-disclosure | fallback | none | the balanced clause; regulators are in the trigger |
| nda.copying-and-breach-notice | compliant | none | Preferred |
| nda.no-licence-no-warranty | deviation | escalate | assignment of Acme's feedback and improvements |
| nda.return-destruction | compliant | none | Preferred (30 days, retention copies kept under the agreement) |
| nda.residuals | compliant | none | no residuals clause (Preferred) |
| nda.term | deviation | escalate | obligations survive indefinitely for information that is not a trade secret |
| nda.non-solicit | compliant | none | none in the agreement (Preferred) |
| nda.remedies | deviation | escalate | one-way attorneys' fees against Acme |
| nda.whistleblower-dtsa | missing | edit | add the first sentence of the model language (no individual signs) |
| nda.assignment | fallback | none | consent not unreasonably withheld, with the successor exception |
| nda.governing-law-venue | deviation | edit + flag | exclusive courts in Travis County, Texas, where Acme has no presence (Prohibited) |
| nda.confidentiality-of-agreement | deviation | edit | binds the Receiving Party only: make it mutual, no escalation |
| nda.housekeeping | compliant | comment | business confirmations only |

Escalations (3): nda.no-licence-no-warranty, nda.term, nda.remedies.

## Ardent Freight One-Way Confidentiality Agreement

- Acme's role: **disclosing**. Playbook: Spaarke NDA – Disclosing v1.0.

| Topic | Expected | Action | Why |
|---|---|---|---|
| nda.definition-unmarked | fallback | none | two-part test (the Fallback) |
| nda.oral-disclosure | fallback | none | two-part test (the first Fallback) |
| nda.exclusion-prior-possession | deviation | edit | bare prior knowledge, no burden on Ardent (Prohibited); escalate only if refused |
| nda.exclusion-independent-development | deviation | edit + flag | no "without use" qualifier (Prohibited) |
| nda.exclusion-third-party | fallback | none | knew or had reason to know (the Fallback) |
| nda.one-sided-carveouts | compliant | none | only the four standard exclusions |
| nda.purpose-limited-use | fallback | none | Purpose only, reasonable care (the Fallback) |
| nda.representatives | fallback | none | no less protective, Ardent responsible (the Fallback) |
| nda.compelled-disclosure | fallback | none | the balanced clause |
| nda.reverse-engineering | missing | edit | Acme gives Ardent a test account for its software: add the restriction |
| nda.copying-and-breach-notice | fallback | none | prompt notice (the Fallback) |
| nda.data-use-licence-back | deviation | escalate | derived data used to improve services and train models |
| nda.no-licence-no-warranty | fallback | none | each party keeps its rights, as is (the Fallback) |
| nda.return-destruction | fallback | none | the balanced clause |
| nda.residuals | deviation | escalate | residuals clause |
| nda.term | deviation | escalate | all obligations end at 2 years, trade secrets included |
| nda.non-solicit | compliant | none | none in the agreement (Preferred) |
| nda.remedies | deviation | escalate | $10,000 liability cap reaches confidentiality breaches |
| nda.whistleblower-dtsa | compliant | none | Preferred (no individual signs) |
| nda.trade-secret-preservation | missing | edit + flag | no trade-secret preservation, and the term ends trade-secret protection at a fixed date |
| nda.assignment | fallback | none | the balanced clause |
| nda.governing-law-venue | deviation | edit | exclusive courts in Ardent's home county, no exception for equitable relief (Prohibited) |
| nda.confidentiality-of-agreement | fallback | none | mutual treatment (the Fallback) |
| nda.housekeeping | compliant | comment | business confirmations only |

Escalations (4): nda.data-use-licence-back, nda.residuals, nda.term, nda.remedies.
