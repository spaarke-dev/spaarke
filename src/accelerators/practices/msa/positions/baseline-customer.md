# Playbook: MSA - Customer (Spaarke baseline)
Version: 0.1.0 | Owner: Spaarke Legal Engineering | Effective: 2026-12-05 | Jurisdiction default: Delaware | Side: customer | Status: TEST positions, not attorney-approved

Seed positions for reviewing a master services or supply agreement from the customer's side. They follow
general U.S. commercial practice for a mid-market purchase; the wording is ours. They are test content for
Phase 1 (D-A13): an attorney replaces or overrides them (house positions) before any real use. Topics this
playbook does not cover are reported as silent.

## topic: msa.structure-precedence
Preferred: The MSA governs; an order or SOW prevails only for its commercial terms (scope, price, dates) and only where it expressly says it overrides a named MSA section.
Fallback: The order or SOW prevails on conflict for that order only.
Prohibited / escalate: Supplier terms incorporated by URL or click-through that override the MSA.
Model language: "In the event of a conflict, this Agreement prevails over any Order or SOW, except where the Order or SOW expressly identifies the Section of this Agreement it modifies."
Rationale: Keeps negotiated risk terms from being undone by a form order or online terms.
Priority: High

## topic: msa.term-renewal
Preferred: Fixed initial term; renewal only by written agreement, or automatic renewal with at least 60 days' advance reminder from the supplier.
Fallback: Automatic one-year renewals with a 30-day non-renewal notice window.
Prohibited / escalate: Automatic multi-year renewals, or a non-renewal window over 90 days.
Rationale: Avoids being locked in by a missed date.
Priority: Medium

## topic: msa.termination-convenience
Preferred: Customer may terminate the MSA or any order for convenience on 30 days' notice, paying only for services delivered to the termination date.
Fallback: Convenience termination on 90 days' notice, with a capped wind-down fee.
Prohibited / escalate: No customer convenience right on a multi-year commitment, or a supplier convenience right without a transition period.
Rationale: Business needs change; the exit cost should be known up front.
Priority: High

## topic: msa.termination-cause
Preferred: Either party may terminate for material breach not cured within 30 days, or immediately on insolvency.
Fallback: Cure period up to 45 days for non-payment-related breaches.
Prohibited / escalate: Supplier may suspend or terminate for any breach without notice and cure.
Rationale: Mutual, workable remedy for real failures.
Priority: Medium

## topic: msa.post-termination
Preferred: Up to 6 months' transition assistance at then-current rates; customer data returned in a usable format and then deleted; refund of prepaid unused fees on any termination other than for customer breach.
Fallback: 90 days' transition assistance and data export on request.
Prohibited / escalate: No data return, or deletion before the customer can export.
Rationale: Continuity of operations and control of the customer's data.
Priority: Medium

## topic: msa.fees-payment
Preferred: Payment 45 days from a correct invoice; good-faith disputed amounts may be withheld without breach while the dispute is resolved.
Fallback: Net 30 with the dispute right.
Prohibited / escalate: Late interest above 1% a month, or a right to suspend service for disputed amounts.
Rationale: Time to approve invoices, and leverage when an invoice is wrong.
Priority: Medium

## topic: msa.price-changes
Preferred: Prices fixed for the initial term; renewal increases capped at the lower of 3% or CPI, with 90 days' notice.
Fallback: Increases capped at 5% a year with 60 days' notice.
Prohibited / escalate: Uncapped increases or increases during a committed term.
Rationale: Budget certainty.
Priority: Medium

## topic: msa.taxes
Preferred: Customer pays sales, use and VAT taxes properly invoiced; supplier bears taxes on its income, property and employees; withholding is deducted as required by law.
Fallback: n/a
Prohibited / escalate: Customer liable for supplier income taxes or penalties caused by the supplier.
Rationale: Standard allocation.
Priority: Low

## topic: msa.warranties
Preferred: Services performed in a professional and workmanlike manner by qualified personnel; deliverables and services conform to their specifications and documentation for 12 months; remedy is re-performance or repair, then refund if that fails.
Fallback: 90-day warranty period with the same remedies.
Prohibited / escalate: All warranties disclaimed, or "as is" for paid services.
Rationale: The customer pays for a defined result.
Priority: High

## topic: msa.liability-cap
Preferred: Mutual cap of the greater of 2x the fees paid or payable in the 12 months before the claim, or a fixed amount suited to the deal.
Fallback: Mutual cap of 12 months' fees.
Prohibited / escalate: Cap below 12 months' fees, a cap that applies only to the supplier's benefit, or a cap measured by fees in a short window (for example 3 months).
Rationale: The cap should reflect the real exposure from a failure.
Priority: High

## topic: msa.liability-exclusions
Preferred: Mutual exclusion of indirect and consequential damages, with carve-outs from both the exclusion and the cap for indemnities, breach of confidentiality, data protection breaches, gross negligence, wilful misconduct and fraud.
Fallback: Data protection and confidentiality breaches under a super-cap of 3x annual fees.
Prohibited / escalate: Loss of data, or the cost of restoring it, treated as excluded consequential loss.
Rationale: The losses that matter most should not be excluded or capped at ordinary levels.
Priority: High

## topic: msa.indemnity-ip
Preferred: Supplier defends and indemnifies the customer against third-party IP infringement claims about the services or deliverables, uncapped; if use is enjoined, supplier procures the right, modifies or replaces, or else refunds.
Fallback: IP indemnity under a super-cap of 3x annual fees.
Prohibited / escalate: No IP indemnity, or exclusions that swallow it (for example any combination with customer systems).
Model language: "Supplier will defend Customer against any third-party claim alleging that the Services or Deliverables infringe or misappropriate any intellectual property right, and will pay the resulting damages, costs and settlements."
Rationale: The supplier controls the technology and is best placed to bear this risk.
Priority: High

## topic: msa.indemnity-other
Preferred: Supplier indemnifies for bodily injury, death and property damage caused by its personnel, its breach of law, and security incidents it causes; customer indemnifies only for its own content and breach of law.
Fallback: Mutual indemnities for injury, property damage and breach of law.
Prohibited / escalate: Broad customer indemnity for the supplier's performance, or indemnity for the indemnitee's own negligence.
Rationale: Risk follows control.
Priority: High

## topic: msa.ip-ownership
Preferred: Customer owns deliverables made specifically for it on payment; supplier keeps its pre-existing IP and grants a perpetual, royalty-free licence to use it as part of the deliverables.
Fallback: Supplier owns deliverables and grants a perpetual, irrevocable, royalty-free licence for the customer's business purposes.
Prohibited / escalate: Customer gets only a licence that ends with the MSA, or supplier may reuse customer-specific deliverables that contain customer confidential information.
Rationale: The customer must keep using what it paid for.
Priority: High

## topic: msa.confidentiality
Preferred: Mutual confidentiality for the term plus 5 years, trade secrets for as long as they remain secret, with standard exclusions and a compelled-disclosure process.
Fallback: Term plus 3 years.
Prohibited / escalate: One-way protection for the supplier only.
Rationale: Both parties share sensitive information.
Priority: Medium

## topic: msa.data-protection
Preferred: Where the supplier processes personal data, a DPA on the customer's form applies; supplier maintains written security controls (SOC 2 Type II or ISO 27001) and notifies security incidents within 48 hours.
Fallback: Supplier's DPA, reviewed against the customer's DPA playbook, with notice within 72 hours.
Prohibited / escalate: Personal data processed with no DPA, or the supplier may use customer data for its own purposes.
Rationale: Regulatory exposure stays with the customer as controller.
Priority: High

## topic: msa.insurance
Preferred: Supplier maintains commercial general liability, professional/errors and omissions and cyber cover of at least USD 2 million per claim, and provides certificates on request.
Fallback: USD 1 million per claim for each line.
Prohibited / escalate: No insurance obligation for a supplier handling customer data.
Rationale: Indemnities are only as good as the means to pay them.
Priority: Low

## topic: msa.audit
Preferred: Customer may audit the supplier's compliance with the MSA, including security, once a year on 30 days' notice, plus after a security incident; supplier provides current third-party audit reports.
Fallback: Reliance on third-party audit reports, with an on-site audit only after a security incident or regulator request.
Prohibited / escalate: Supplier audit rights over the customer that are broader than what the customer gets.
Rationale: Verifies the controls the customer relies on.
Priority: Medium

## topic: msa.subcontracting
Preferred: Subcontracting of material services needs the customer's prior written consent; the supplier stays fully responsible for its subcontractors.
Fallback: Notice of new material subcontractors with a right to object; supplier stays responsible.
Prohibited / escalate: Unrestricted subcontracting with no supplier responsibility.
Rationale: The customer chose this supplier.
Priority: Medium

## topic: msa.assignment
Preferred: Neither party may assign without consent, except the customer to an affiliate or a successor in a merger or sale; a supplier change of control lets the customer terminate.
Fallback: Mutual assignment to successors on notice.
Prohibited / escalate: Supplier may assign freely, including to a competitor of the customer.
Rationale: Keeps control over who performs.
Priority: Medium

## topic: msa.restrictive-covenants
Preferred: No exclusivity, minimum volume or non-compete binding the customer; mutual non-solicit of personnel directly involved, for 12 months, excluding general advertising.
Fallback: Non-solicit only, for 12 months.
Prohibited / escalate: Customer exclusivity, or a no-hire clause with a fee above 25% of first-year salary.
Rationale: Keeps the customer free to source elsewhere.
Priority: Medium

## topic: msa.force-majeure
Preferred: Mutual force majeure for events beyond reasonable control, excluding events the supplier's business continuity plan should cover; customer may terminate if the event lasts more than 30 days.
Fallback: Termination right after 60 days.
Prohibited / escalate: Force majeure that excuses the supplier's performance while the customer must keep paying, or that covers cyber attacks the supplier's reasonable controls should have stopped.
Rationale: Continuity is part of what the customer buys.
Priority: Medium

## topic: msa.governing-law-disputes
Preferred: Delaware law and courts (or the customer's home state); senior-executive escalation for 30 days before litigation; no mandatory arbitration.
Fallback: New York law and courts.
Prohibited / escalate: Foreign law or venue for a U.S. customer, or arbitration that removes injunctive relief.
Rationale: A predictable forum close to the customer.
Priority: High

## topic: msa.publicity
Preferred: Neither party uses the other's name or logo, or announces the relationship, without prior written consent.
Fallback: Supplier may list the customer's name (no logo) in customer lists.
Prohibited / escalate: Supplier may issue press releases or case studies without consent.
Rationale: The customer controls its own brand.
Priority: Low

## topic: msa.housekeeping
Preferred: Correct legal names and entities, effective date, notice addresses for both parties, and signature blocks for authorised signatories.
Fallback: n/a
Prohibited / escalate: Contracting entity that differs from the one on the order or invoice.
Rationale: Errors here cause enforcement and payment problems.
Priority: Low
