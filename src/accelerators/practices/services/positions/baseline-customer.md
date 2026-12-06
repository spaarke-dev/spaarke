# Playbook: Services - Customer (Spaarke baseline)
Version: 0.1.0 | Owner: Spaarke Legal Engineering | Effective: 2026-12-05 | Jurisdiction default: Delaware | Side: customer | Status: TEST positions, not attorney-approved

Seed positions for reviewing a professional services agreement or statement of work from the customer's
side. They follow general U.S. commercial practice; the wording is ours. They are test content for Phase 1
(D-A13): an attorney replaces or overrides them (house positions) before any real use. Topics this playbook
does not cover are reported as silent.

## topic: svc.scope-deliverables
Preferred: Each SOW lists the services, deliverables, milestones, acceptance criteria, assumptions and exclusions specifically enough that completion can be judged objectively.
Fallback: Deliverables and milestones listed; assumptions stated, provided none shifts core work back to the customer.
Prohibited / escalate: Scope described only as "consulting services as requested", or assumptions that let the provider re-price at will.
Rationale: A vague scope makes every later dispute about scope.
Priority: High

## topic: svc.change-control
Preferred: Changes only by a signed change order stating the scope, price and schedule impact; no work on a change before signature, and no charge for unapproved work.
Fallback: Email approval by named representatives for changes under a small value threshold.
Prohibited / escalate: Provider may change scope, staffing or price on notice alone.
Rationale: Keeps cost under the customer's control.
Priority: Medium

## topic: svc.acceptance
Preferred: Customer has 15 business days to test each deliverable against its acceptance criteria; the provider fixes rejected items at no charge; after two failed attempts the customer may terminate the SOW and get a refund for that deliverable.
Fallback: 10 business days, with deemed acceptance only after a written reminder and a further 5 days.
Prohibited / escalate: Deemed acceptance on delivery, or on use in testing.
Rationale: Payment and warranty periods should start only from real acceptance.
Priority: High

## topic: svc.service-levels
Preferred: Measurable service levels with service credits that are not the sole remedy; repeated failures (for example three in six months) allow termination for cause.
Fallback: Credits as the sole remedy for minor misses, with a termination right for chronic failure.
Prohibited / escalate: Service levels the provider measures and reports alone with no customer verification, or credits capped at a trivial amount.
Rationale: Credits alone rarely compensate a serious failure.
Priority: High

## topic: svc.personnel
Preferred: Key personnel named in the SOW and not replaced without consent (except for illness or departure); customer may require removal of anyone for reasonable cause; provider runs background checks where the customer requires them.
Fallback: Key personnel replaced only with equally qualified staff, with notice and handover at the provider's cost.
Prohibited / escalate: Provider may reassign key personnel freely.
Rationale: The customer often buys the specific team.
Priority: Medium

## topic: svc.customer-dependencies
Preferred: Customer dependencies listed in the SOW; provider gets relief only for delay caused by a listed dependency it promptly reported in writing.
Fallback: Relief for any customer-caused delay, with prompt written notice.
Prohibited / escalate: General customer-cooperation duty that lets the provider blame any delay on the customer, or automatic fee increases for delay.
Rationale: Relief should be tied to a specific, reported failure.
Priority: Medium

## topic: svc.fees-expenses
Preferred: Fixed fee per milestone, or time and materials under a not-to-exceed cap that needs a change order to raise; expenses only if pre-approved and under the customer's travel policy, at cost.
Fallback: Time and materials with a monthly budget and notice at 80% of it.
Prohibited / escalate: Uncapped time and materials, or expense mark-ups.
Rationale: Cost certainty.
Priority: Medium

## topic: svc.payment-terms
Preferred: Milestone payments due 45 days after acceptance of the milestone; disputed amounts withheld in good faith; 10% holdback until final acceptance on fixed-fee work.
Fallback: Net 30 from a correct invoice, with the dispute right.
Prohibited / escalate: Payment in advance for fixed-fee work, or suspension of work over disputed amounts.
Rationale: Pay for accepted results.
Priority: Medium

## topic: svc.warranties
Preferred: Services performed in a professional and workmanlike manner consistent with industry standards; deliverables conform to the SOW for 90 days after acceptance; remedy is re-performance at no charge, then refund.
Fallback: 60-day warranty period.
Prohibited / escalate: No performance warranty, or remedies limited to re-performance with no refund.
Rationale: The customer pays for competent, conforming work.
Priority: High

## topic: svc.liability
Preferred: Mutual cap of the greater of 2x the fees under the SOW or a fixed amount; mutual exclusion of consequential damages; carve-outs from cap and exclusion for indemnities, confidentiality and data breaches, gross negligence, wilful misconduct and fraud.
Fallback: Cap of 12 months' fees under the agreement.
Prohibited / escalate: Cap limited to fees for the specific deliverable at issue, or no carve-outs.
Rationale: Exposure from a services failure can exceed the price.
Priority: High

## topic: svc.indemnities
Preferred: Provider indemnifies for IP infringement by deliverables, bodily injury and property damage by its personnel, misclassification and employment claims by its personnel, and its breach of law.
Fallback: IP and injury/property indemnities, with employment claims covered by the independent-contractor clause.
Prohibited / escalate: Customer indemnifies the provider for the provider's own negligence.
Rationale: Risk follows control of the personnel and the work.
Priority: High

## topic: svc.ip-deliverables
Preferred: Customer owns all deliverables on payment, as work made for hire or by assignment; provider keeps its pre-existing tools and grants a perpetual, royalty-free licence to them as embedded in the deliverables.
Fallback: Provider owns generic tools and templates and grants a perpetual licence; customer owns everything customer-specific.
Prohibited / escalate: Provider owns the deliverables, or the customer's licence ends with the agreement.
Rationale: The customer must be free to use and change what it paid for.
Priority: High

## topic: svc.confidentiality-data
Preferred: Mutual confidentiality for the term plus 5 years; a DPA applies where the provider processes personal data; provider follows the customer's security policies on its systems.
Fallback: Term plus 3 years; provider's DPA reviewed against the customer's DPA playbook.
Prohibited / escalate: Provider may use customer information to train models or for other clients.
Rationale: Consultants see sensitive business information.
Priority: Medium

## topic: svc.subcontractors
Preferred: No subcontracting without the customer's prior written consent; provider stays responsible for subcontractors and flows down the agreement's obligations.
Fallback: Consent not unreasonably withheld; provider stays responsible.
Prohibited / escalate: Offshore subcontracting without consent where customer data is involved.
Rationale: The customer chose this provider and its controls.
Priority: Medium

## topic: svc.independent-contractor
Preferred: Provider is an independent contractor, solely responsible for its personnel's pay, benefits, taxes and supervision, and indemnifies for claims that its personnel are customer employees.
Fallback: Independent-contractor statement without the indemnity, where the work is short and low-risk.
Prohibited / escalate: Customer direction and control language that creates co-employment risk.
Rationale: Reduces misclassification exposure.
Priority: Medium

## topic: svc.non-solicit
Preferred: Mutual non-solicit of personnel directly involved in the work, for 12 months after it ends, excluding general job postings and people who approach on their own.
Fallback: Provider-only non-solicit with a placement fee no higher than 20% of first-year salary.
Prohibited / escalate: No-hire clause longer than 12 months, or a fee above 25% of first-year salary.
Rationale: Balanced protection without trapping individuals.
Priority: Medium

## topic: svc.term-termination
Preferred: Customer may terminate the agreement or any SOW for convenience on 30 days' notice, paying for accepted work and work in progress at agreed rates; either party may terminate for uncured material breach after 30 days.
Fallback: Convenience termination on 60 days' notice.
Prohibited / escalate: No customer convenience right, or a termination fee equal to the remaining SOW value.
Rationale: Projects change or stop.
Priority: Medium

## topic: svc.transition
Preferred: On termination the provider delivers all work in progress and materials, and gives up to 60 days' transition help to the customer or a new provider at agreed rates.
Fallback: Delivery of work in progress on request; transition help by change order.
Prohibited / escalate: Provider may withhold deliverables or work in progress over a payment dispute.
Rationale: The project must be able to continue without the provider.
Priority: Medium

## topic: svc.insurance
Preferred: Provider carries professional/errors and omissions, commercial general liability, workers' compensation and, where it handles data, cyber cover of at least USD 2 million per claim.
Fallback: USD 1 million per claim.
Prohibited / escalate: No professional liability cover for advisory work.
Rationale: Backs the indemnities and the warranty.
Priority: Low

## topic: svc.compliance
Preferred: Provider complies with applicable law, anti-bribery and export rules, and the customer's site, security and conduct policies when on site or on customer systems.
Fallback: Compliance with law and with site rules provided in advance.
Prohibited / escalate: Customer warrants compliance on the provider's behalf.
Rationale: Standard conduct obligations.
Priority: Low

## topic: svc.governing-law-disputes
Preferred: Delaware law and courts (or the customer's home state); escalation to project sponsors, then executives, before litigation.
Fallback: New York law and courts.
Prohibited / escalate: Foreign law or venue for a U.S. customer, or mandatory arbitration without injunctive relief.
Rationale: A predictable forum close to the customer.
Priority: High

## topic: svc.housekeeping
Preferred: Correct legal names, effective date, SOW numbering and references to the master agreement, notice addresses, and signature blocks for authorised signatories.
Fallback: n/a
Prohibited / escalate: SOW signed by a party not bound by the master agreement.
Rationale: Errors here cause enforcement and payment problems.
Priority: Low
