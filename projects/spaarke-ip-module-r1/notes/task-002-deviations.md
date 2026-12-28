# Task 002 notes: worked-example fixtures

Rigor STANDARD, sonnet @ high. No filing-type code was missing, so the escalation trigger did not fire. The task writes under `tests/**`, so code-review and adr-check ran in a separate reviewer on 2026-12-07: **both pass**, no F1/F2 findings (main session). The POML `<status>` is `completed`.

Deviations and choices:
1. US transformation (`tm-us-trans`) links to the cancelled IR (`TM-TRANSFORM-SOURCE`), not a "cancelled designation": the design example has no US designation. Add a US designation row if the owner wants the stricter reading.
2. "20 offices" and "100 designations": pct-national-phase-20 has 20 national/regional members at 20 distinct offices plus the WO PCT right; hague-100 has 100 designation rights at synthetic offices H00-H99 (real Hague membership is smaller). Office flags for single-class offices (XT, XU) are test-only; real flagged offices are Counsel reference data.
3. Link type codes are fixture-local placeholders from design 6.3; the link-type seed task fixes the real list.
4. The Unitary Patent right has no application number of its own: giving it the parent EP's number would duplicate the identity key (office + normalised application number + type). The `design-hague-eu.json` file includes a DE utility model in its own family to carry the cross-type link.
5. Negative `expectedErrorCode` values are `TBD-*`; task 021 replaces them. Extra cases beyond the minimum: FR-09 no family, FR-05 link type not applicable, two positive controls.

