# Playbook: DPA - Controller (Spaarke baseline)
Version: 0.1.0 | Owner: Spaarke Legal Engineering | Effective: 2026-12-05 | Jurisdiction default: Delaware (main agreement); EU and UK GDPR for data protection | Side: controller | Status: TEST positions, not attorney-approved

Seed positions for reviewing a data processing agreement from the controller's side. They are built around
GDPR Article 28 and the US state-law service-provider rules; the wording is ours. They are test content for
Phase 1 (D-A13): an attorney replaces or overrides them (house positions) before any real use. Topics this
playbook does not cover are reported as silent.

## topic: dpa.processing-description
Preferred: An annex describes the subject matter, duration, nature and purpose of processing, the categories of personal data (including any special categories) and the categories of data subjects, specific to this service.
Fallback: A generic description, provided it names every data category the service actually uses.
Prohibited / escalate: No description, or "any personal data the customer provides".
Rationale: Required by Article 28(3); it also limits what the processor may do.
Priority: High

## topic: dpa.instructions
Preferred: Processor processes only on the controller's documented instructions, including the agreement and the DPA, and tells the controller at once if it believes an instruction breaks data protection law.
Fallback: n/a
Prohibited / escalate: Processor may process "as needed to provide and improve its services" beyond the controller's instructions.
Rationale: Core Article 28 obligation.
Priority: High

## topic: dpa.processor-own-use
Preferred: Processor may not use controller personal data for its own purposes, including analytics, product improvement, benchmarking or training AI models, even in aggregated or de-identified form.
Fallback: Aggregated statistics on service usage that contain no personal data and cannot be re-identified.
Prohibited / escalate: Use of controller data, including derived or de-identified data, to train models or develop other products.
Rationale: Own-purpose use makes the processor a controller and breaks purpose limitation.
Priority: High

## topic: dpa.personnel-confidentiality
Preferred: Everyone authorised to process the data is bound by confidentiality and trained, with access limited to need.
Fallback: n/a
Prohibited / escalate: No confidentiality commitment for personnel.
Rationale: Article 28(3)(b).
Priority: Medium

## topic: dpa.security
Preferred: Specific technical and organisational measures in an annex (encryption in transit and at rest, access control, logging, testing, business continuity), maintained at least at that level and certified (ISO 27001 or SOC 2 Type II).
Fallback: Measures described by reference to a current certification, with no reduction during the term.
Prohibited / escalate: Processor may change measures in a way that lowers protection, or no measures stated.
Rationale: Article 32; the controller must be able to show appropriate security.
Priority: High

## topic: dpa.sub-processors
Preferred: Current sub-processor list annexed; 30 days' notice of new sub-processors with a right to object and, if unresolved, to terminate the affected service with a refund; same obligations flow down; processor stays fully liable for sub-processors.
Fallback: 15 days' notice with the objection right.
Prohibited / escalate: General authorisation with no notice or objection right, or processor not liable for sub-processors.
Rationale: Article 28(2) and (4).
Priority: High

## topic: dpa.international-transfers
Preferred: No transfer outside the EEA, UK or Switzerland without a valid mechanism (adequacy, EU SCCs module 2 or 3, UK IDTA or Addendum); processor supports transfer impact assessments and applies supplementary measures where needed.
Fallback: SCCs incorporated by reference, with the module stated.
Prohibited / escalate: Transfers to any country at the processor's discretion with no stated mechanism.
Rationale: Chapter V GDPR; transfer failures carry high fines.
Priority: High

## topic: dpa.data-subject-rights
Preferred: Processor passes on any data subject request within 2 business days without answering it, and helps the controller respond, at no extra cost.
Fallback: Assistance at reasonable cost for requests beyond the self-service tools.
Prohibited / escalate: Processor answers data subjects directly, or charges for routine assistance.
Rationale: Article 28(3)(e); response deadlines are short.
Priority: Medium

## topic: dpa.breach-notification
Preferred: Processor notifies the controller without undue delay and within 24 hours of becoming aware of a personal data breach, with the Article 33(3) information as it becomes available, and cooperates in investigation and notification.
Fallback: Within 48 hours.
Prohibited / escalate: Notice only after the processor has "confirmed" a breach, or later than 72 hours.
Rationale: The controller has 72 hours to notify the regulator.
Priority: High

## topic: dpa.dpia-assistance
Preferred: Processor helps with data protection impact assessments and prior consultation with regulators, providing the information it holds.
Fallback: Assistance at reasonable cost beyond providing standard documentation.
Prohibited / escalate: No assistance obligation.
Rationale: Article 28(3)(f).
Priority: Medium

## topic: dpa.deletion-return
Preferred: At the end of services, at the controller's choice, processor returns all personal data in a usable format and then deletes it, including copies, within 30 days, and certifies deletion; backups deleted on their normal cycle and protected until then.
Fallback: Deletion within 90 days with certification.
Prohibited / escalate: Processor may retain data indefinitely, or deletes before the controller can export.
Rationale: Article 28(3)(g).
Priority: High

## topic: dpa.audit
Preferred: Processor makes available all information needed to show compliance, including current audit reports; controller (or its auditor) may audit on 30 days' notice once a year and after a breach or regulator request, at its own cost unless serious non-compliance is found.
Fallback: Reliance on third-party audit reports, with an on-site audit only after a breach or regulator request.
Prohibited / escalate: No audit right at all, or audits only at the processor's discretion.
Rationale: Article 28(3)(h).
Priority: High

## topic: dpa.government-access
Preferred: Processor notifies the controller of any public-authority request for controller data unless legally prohibited, challenges overbroad or unlawful requests, discloses the minimum, and publishes a transparency report.
Fallback: Notice where lawful and disclosure of the minimum necessary.
Prohibited / escalate: Processor may disclose to authorities on request without notice or review.
Rationale: Supports transfer assessments and limits exposure.
Priority: Medium

## topic: dpa.liability
Preferred: Processor's liability for breach of the DPA or data protection law is outside the main agreement's cap, or under a separate super-cap of at least 3x annual fees, and covers regulatory fines and third-party claims caused by the processor.
Fallback: Super-cap of 2x annual fees.
Prohibited / escalate: DPA liability inside a low general cap, or excluded as consequential loss.
Rationale: Data breaches are the main exposure under the relationship.
Priority: High

## topic: dpa.us-service-provider
Preferred: Where US state privacy laws apply, processor acts as a service provider or contractor: it does not sell or share personal information, does not retain, use or disclose it outside the direct business relationship, does not combine it with other data, and certifies it understands these restrictions.
Fallback: The same restrictions by reference to the applicable statutes.
Prohibited / escalate: No service-provider terms where California or similar laws apply.
Rationale: Without these terms a disclosure may count as a sale.
Priority: Medium

## topic: dpa.precedence
Preferred: On data protection matters the DPA prevails over the main agreement, and the SCCs prevail over both.
Fallback: n/a
Prohibited / escalate: Main agreement prevails over the DPA or the SCCs.
Rationale: The SCCs require that they prevail; the DPA must not be weakened by commercial terms.
Priority: Medium

## topic: dpa.records-compliance
Preferred: Processor keeps records of processing under Article 30(2) and tells the controller promptly if it can no longer meet its obligations, after which the controller may suspend transfers or terminate.
Fallback: n/a
Prohibited / escalate: No notice obligation when the processor cannot comply.
Rationale: Accountability and SCC requirements.
Priority: Low

## topic: dpa.housekeeping
Preferred: Correct parties and roles, the linked main agreement named, all annexes completed (description, security measures, sub-processors), and signature blocks for authorised signatories.
Fallback: n/a
Prohibited / escalate: Annexes left blank or marked "to be agreed".
Rationale: An incomplete DPA does not meet Article 28.
Priority: Low
