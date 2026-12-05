# Playbook: Software licence - Licensee (Spaarke baseline)
Version: 0.1.0 | Owner: Spaarke Legal Engineering | Effective: 2026-12-05 | Jurisdiction default: Delaware | Side: licensee | Status: TEST positions, not attorney-approved

Seed positions for reviewing an on-premises or term software licence from the licensee's side. They follow
general U.S. commercial practice; the wording is ours. They are test content for Phase 1 (D-A13): an
attorney replaces or overrides them (house positions) before any real use. SaaS terms are reviewed with the
MSA playbook. Topics this playbook does not cover are reported as silent.

## topic: lic.grant-scope
Preferred: Non-exclusive, worldwide licence to install and use the software for the licensee's and its affiliates' business purposes, including processing affiliates' and customers' data.
Fallback: Use for internal business purposes in named countries.
Prohibited / escalate: Use limited to a single site or entity when the business runs across several.
Rationale: The grant must match how the business actually uses the software.
Priority: High

## topic: lic.usage-metrics
Preferred: A clear, measurable metric (for example named users), with affiliates and contractors acting for the licensee allowed as users, and reassignment of named users permitted.
Fallback: Affiliates by notice; contractors allowed with the licensee responsible for them.
Prohibited / escalate: Metrics the licensee cannot measure (for example indirect access) or that count passive or automated access.
Rationale: Unclear metrics drive audit claims.
Priority: High

## topic: lic.restrictions
Preferred: Standard restrictions on reverse engineering (except as law allows), redistribution and hosting for third parties; benchmarking for internal use allowed.
Fallback: Benchmarking results shared only with the licensor's consent.
Prohibited / escalate: Restrictions that forbid use the licensee told the licensor it needs, such as use by outsourcers.
Rationale: Restrictions should protect the licensor without blocking ordinary use.
Priority: Medium

## topic: lic.transfer-sublicensing
Preferred: Licensee may transfer licences to affiliates and to a successor in a merger, reorganisation or sale of the relevant business, on notice.
Fallback: Transfer with consent not unreasonably withheld.
Prohibited / escalate: Licence ends automatically on a change of control.
Rationale: Corporate changes should not strand the licence.
Priority: Medium

## topic: lic.term-duration
Preferred: Perpetual, irrevocable licence once fees are paid, terminable only for uncured material breach of the licence terms.
Fallback: Term licence of at least 3 years with renewal at a capped price.
Prohibited / escalate: Licensor may terminate the licence for convenience.
Rationale: The licensee builds processes on the software.
Priority: High

## topic: lic.fees-true-up
Preferred: Fees fixed in the order; additional licences at the same discounted price for 2 years; over-deployment trued up prospectively at that price, with no back-maintenance or penalties.
Fallback: True-up at list price less the original discount, back-dated to the start of the current year.
Prohibited / escalate: True-up at full list price plus penalties, interest and back-maintenance.
Rationale: Over-deployment is usually a counting error, not misuse.
Priority: Medium

## topic: lic.audit
Preferred: At most once a year, on 45 days' notice, during business hours, by an independent auditor under confidentiality, at the licensor's cost unless under-licensing exceeds 5%; self-certification first.
Fallback: Once a year on 30 days' notice; licensee pays only if under-licensing exceeds 10%.
Prohibited / escalate: Unlimited audits, remote access to licensee systems, or audit findings that are binding without a right to dispute.
Rationale: Audits are a common revenue tool; they need limits.
Priority: High

## topic: lic.support-maintenance
Preferred: First-year support included; renewal fees capped at 3% a year; each major version supported for at least 3 years after the next one is released; 12 months' notice of end of life.
Fallback: Renewal increases capped at 5%; 2 years' support per version.
Prohibited / escalate: Reinstatement fees for lapsed support, or support tied to buying new licences.
Rationale: Support is a large share of lifetime cost.
Priority: Medium

## topic: lic.warranty
Preferred: Software materially conforms to its documentation for 12 months, contains no malicious code, and the licensor has the right to grant the licence; remedy is repair or replacement, then refund.
Fallback: 90-day conformance warranty.
Prohibited / escalate: Software provided "as is" for a paid licence.
Rationale: The licensee pays for software that works as described.
Priority: High

## topic: lic.ip-indemnity
Preferred: Licensor defends and indemnifies against third-party IP claims about the software, uncapped; if use is enjoined, it procures the right, modifies or replaces, or refunds the fees (depreciated over 5 years for a perpetual licence).
Fallback: Indemnity under a super-cap of 3x the fees.
Prohibited / escalate: No IP indemnity, or refund as the only remedy.
Rationale: The licensor controls the code and its provenance.
Priority: High

## topic: lic.liability
Preferred: Mutual cap of the greater of 2x the fees paid or a fixed amount; mutual exclusion of consequential damages; carve-outs for IP indemnity, confidentiality, data breaches caused by the licensor, gross negligence, wilful misconduct and fraud.
Fallback: Cap of 12 months' fees (or the licence fee for a perpetual licence).
Prohibited / escalate: Cap limited to support fees for the last 12 months, or licensee liability uncapped for licence breach while the licensor is capped.
Rationale: Liability should be balanced.
Priority: High

## topic: lic.ownership-feedback
Preferred: Licensor owns the software; feedback may be used by the licensor but not attributed to the licensee, and licensee confidential information in feedback stays protected; licensee owns its data and its own work products.
Fallback: Licensor may use feedback freely, without confidential information.
Prohibited / escalate: Licensor owns licensee's configurations, integrations, data or outputs.
Rationale: Protects the licensee's own investment and data.
Priority: Medium

## topic: lic.open-source
Preferred: Licensor lists open-source components and licences, and warrants that none places copyleft obligations on the licensee's own code or data.
Fallback: List provided on request; same warranty.
Prohibited / escalate: Licensee responsible for open-source compliance it cannot see.
Rationale: Copyleft can force disclosure of the licensee's code.
Priority: Medium

## topic: lic.source-code-escrow
Preferred: For business-critical software, source code is deposited with an independent escrow agent and updated with each major release; release on licensor insolvency, end of support or material uncured support failure.
Fallback: Escrow at the licensee's cost.
Prohibited / escalate: Business-critical software with no escrow and no continuity alternative.
Rationale: Continuity if the licensor fails.
Priority: Medium

## topic: lic.data-use
Preferred: Licensor may collect only the technical usage data needed for licence compliance and support, never licensee content; no use of licensee data to train models or for marketing.
Fallback: Aggregated, de-identified usage data for product improvement, with no licensee content.
Prohibited / escalate: Licensor may use licensee content or personal data for its own purposes, including AI training.
Rationale: The licensee is responsible for its data.
Priority: High

## topic: lic.confidentiality
Preferred: Mutual confidentiality for the term plus 5 years, trade secrets for as long as they remain secret, with standard exclusions.
Fallback: Term plus 3 years.
Prohibited / escalate: Protection for the licensor's information only.
Rationale: Both parties share sensitive information.
Priority: Medium

## topic: lic.termination-effects
Preferred: Licensor may terminate only for uncured material breach of the licence terms after 30 days; on termination of a term licence the licensee keeps read-only use for 90 days to extract data; perpetual licences survive termination of support.
Fallback: 30 days of wind-down use.
Prohibited / escalate: Licensor may disable the software remotely, or terminate perpetual licences for non-payment of support.
Rationale: The licensee must be able to exit in an orderly way.
Priority: High

## topic: lic.assignment
Preferred: Either party may assign to a successor in a merger or sale; otherwise consent not unreasonably withheld; licensee may terminate support if the licensor is acquired by a competitor.
Fallback: Mutual consent requirement, with the affiliate exception.
Prohibited / escalate: Licensor may assign freely while the licensee needs consent for a reorganisation.
Rationale: Symmetry.
Priority: Medium

## topic: lic.export-compliance
Preferred: Mutual compliance with export and sanctions law; licensor states the export classification of the software.
Fallback: Licensee compliance only, with the classification provided.
Prohibited / escalate: Licensee warrants export compliance for the licensor's own shipments.
Rationale: Each party controls its own exports.
Priority: Low

## topic: lic.governing-law-disputes
Preferred: Delaware law and courts (or the licensee's home state); UN Convention on Contracts for the International Sale of Goods excluded.
Fallback: New York law and courts.
Prohibited / escalate: Foreign law or venue for a U.S. licensee, or arbitration without injunctive relief.
Rationale: A predictable forum close to the licensee.
Priority: High

## topic: lic.housekeeping
Preferred: Correct legal names and entities, effective date, order references, notice addresses, and signature blocks for authorised signatories; online terms not incorporated by reference.
Fallback: n/a
Prohibited / escalate: Licensor may change incorporated online terms unilaterally.
Rationale: Errors here cause enforcement problems.
Priority: Low
