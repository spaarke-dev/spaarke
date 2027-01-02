# Playbook: Spaarke NDA – Mutual v1.3-draft
Version: 1.3-draft | Owner: Spaarke Legal Engineering | Effective: 2026-12-06 | Jurisdiction default: Delaware | Side: mutual | Status: DRAFT for attorney review: model language drafted by Spaarke Legal Engineering 2026-12-06, not attorney-approved

Scope. Agreement family: non-disclosure agreement where each party discloses and receives. Represented side: mutual (apply every position to both parties). Commercial context: standard commercial discussions, not M&A. Jurisdiction: United States; Delaware default. Negotiation stage: acceptable end state; fallbacks in order. Do not use for: one-way NDAs, M&A confidentiality agreements, employee confidentiality agreements.

## topic: nda.definition-unmarked
Preferred: Confidential Information covers information identified as confidential or that a reasonable person would understand to be confidential given its nature and the circumstances of disclosure.
Fallback: Marking required, with written designation within 30 days for information disclosed unmarked or orally.
Prohibited / escalate: Marking-only definition with no designation window.
Model language: ", or that a reasonable person would understand to be confidential given the nature of the information and the circumstances of its disclosure"
Rationale: A failure to mark should not forfeit protection; a reasonable-person test is market standard for mutual NDAs.
Priority: High

## topic: nda.oral-disclosure
Preferred: Oral and visual disclosures are protected when identified as confidential at the time or reasonably understood to be confidential.
Fallback: Protected if summarised in writing within 30 days.
Prohibited / escalate: Oral disclosures excluded entirely.
Model language: "Confidential Information includes information that the Disclosing Party discloses orally or visually and that it identifies as confidential at the time of disclosure or that a reasonable person would understand to be confidential given the nature of the information and the circumstances of its disclosure."
Rationale: Much early-stage diligence is oral.
Priority: Medium

## topic: nda.exclusion-prior-possession
Preferred: Excluded if the recipient knew it without a duty of confidentiality before disclosure, shown by its records.
Fallback: Excluded if already known to the recipient before disclosure.
Prohibited / escalate: n/a
Model language: "Confidential Information does not include information that the Receiving Party can show by its records was known to it, free of any obligation of confidentiality, before the Disclosing Party disclosed it."
Rationale: Standard exclusion; the records requirement keeps it provable.
Priority: Medium

## topic: nda.exclusion-independent-development
Preferred: Excluded if independently developed without use of or reference to the other party's Confidential Information.
Fallback: n/a
Prohibited / escalate: Independent development without the "without use of" qualifier.
Model language: "without use of or reference to the Disclosing Party's Confidential Information"
Rationale: Protects legitimate parallel work while preventing laundering of disclosed information.
Priority: Medium

## topic: nda.exclusion-third-party
Preferred: Excluded if rightfully received from a third party without a duty of confidentiality.
Fallback: Excluded if received from a third party without breach known to the recipient.
Prohibited / escalate: n/a
Model language: "Confidential Information does not include information that the Receiving Party rightfully receives from a third party that owes no obligation of confidentiality with respect to that information."
Rationale: Standard exclusion.
Priority: Medium

## topic: nda.one-sided-carveouts
Preferred: No exclusions beyond the standard four, and every exclusion applies equally to both parties.
Fallback: A narrow, defined carve-out that applies to both parties.
Prohibited / escalate: A carve-out that removes a class of only one party's information.
Model language: "The exclusions from Confidential Information stated in this Agreement are the only exclusions, and each of them applies equally to the Confidential Information of each party."
Rationale: A mutual NDA should be mutual in substance.
Priority: High

## topic: nda.purpose-limited-use
Preferred: Use only for the stated Purpose; protect with at least reasonable care.
Fallback: n/a
Prohibited / escalate: No purpose limit, or use "for any lawful purpose".
Model language: "solely for the Purpose"
Rationale: Use restriction is the core of an NDA.
Priority: High

## topic: nda.representatives
Preferred: Disclosure to Representatives with a need to know who are bound by obligations at least as protective; each party is responsible for its Representatives' breaches.
Fallback: Representatives bound by written or professional obligations of confidentiality.
Prohibited / escalate: No responsibility for Representatives.
Model language: "Each party is responsible for any breach of this Agreement by its Representatives."
Rationale: Keeps a remedy against the party that chose to share.
Priority: High

## topic: nda.compelled-disclosure
Preferred: Prompt notice where legally permitted, reasonable cooperation at the disclosing party's expense, and disclosure limited to what is legally required.
Fallback: Notice where legally permitted.
Prohibited / escalate: Recipient may disclose on its own judgment with no notice.
If missing: If the compelled-disclosure clause has no obligation to notify the disclosing party, it is not acceptable: add the notice obligation from the Example Text.
Model language: "the Receiving Party shall, to the extent legally permitted, give the Disclosing Party prompt written notice so that it may seek a protective order or other remedy, shall reasonably cooperate with those efforts at the Disclosing Party's expense, and shall disclose only the portion of the Confidential Information that it is legally required to disclose"
Rationale: Gives the owner a chance to seek a protective order.
Priority: Medium

## topic: nda.reverse-engineering
Preferred: No reverse engineering, decompiling or analysing the composition of tangible materials disclosed.
Fallback: n/a
Prohibited / escalate: Silent where prototypes, samples or software are disclosed.
If missing: If the agreement has no reverse-engineering restriction and the Purpose or the disclosures involve prototypes, samples, hardware, firmware or software, it is not acceptable: add the restriction from the Example Text.
Model language: "The Receiving Party shall not reverse engineer, decompile, disassemble or analyse the composition of any prototypes, samples, software or other tangible materials disclosed by the Disclosing Party."
Rationale: Relevant whenever tangible items change hands.
Priority: Medium

## topic: nda.copying-and-breach-notice
Preferred: Copies only as needed for the Purpose, with notices retained; prompt notice of unauthorised use or disclosure.
Fallback: Prompt notice of unauthorised disclosure.
Prohibited / escalate: n/a
Model language: "The Receiving Party shall make copies of the Disclosing Party's Confidential Information only as needed for the Purpose, shall reproduce on each copy any confidentiality or proprietary notice that appears on the original, and shall notify the Disclosing Party in writing promptly after becoming aware of any unauthorised use or disclosure of the Disclosing Party's Confidential Information."
Rationale: Breach notice lets the owner mitigate.
Priority: Low

## topic: nda.data-use-licence-back
Preferred: No use of the other party's information, or data derived from it, for any purpose other than the Purpose.
Fallback: Aggregated data that cannot identify either party or reveal its Confidential Information, used only to improve the services provided to the other party.
Prohibited / escalate: Use of derived, anonymised or aggregated data for the recipient's general product development or for third parties.
Model language: "The Receiving Party shall not use the Disclosing Party's Confidential Information, or any data or information derived from it, including in anonymised or aggregated form, for any purpose other than the Purpose."
Rationale: Derived-data clauses quietly turn an NDA into a licence.
Priority: High

## topic: nda.no-licence-no-warranty
Preferred: No licence is granted except to use for the Purpose; information is provided as is.
Fallback: n/a
Prohibited / escalate: An implied licence or a warranty of accuracy given by either party.
Model language: "No licence or other right in the Disclosing Party's Confidential Information, or in any patent, copyright, trade secret or other intellectual property of the Disclosing Party, is granted under this Agreement, except the limited right to use the Confidential Information for the Purpose. Each party provides its Confidential Information on an as-is basis and makes no representation or warranty as to its accuracy or completeness."
Rationale: Standard and symmetric.
Priority: Low

## topic: nda.return-destruction
Preferred: Return or destroy within 30 days of request or termination, with certification on request; routine backups and legally required copies may be kept, still subject to confidentiality.
Fallback: Return or destroy on request, without a deadline.
Prohibited / escalate: No obligation to return or destroy.
If missing: If the agreement has no obligation to return or destroy Confidential Information, it is not acceptable: add the obligation from the Example Text.
Model language: "Within 30 days after the Disclosing Party's written request, or after the expiration or termination of this Agreement, the Receiving Party shall return or destroy the Disclosing Party's Confidential Information and, on request, certify in writing that it has done so. The Receiving Party may keep copies held in routine backup systems and copies it is required by law to keep, and those copies remain subject to this Agreement for as long as they are kept."
Rationale: Workable for both parties; the backup exception reflects how systems work.
Priority: Medium

## topic: nda.residuals
Preferred: No residuals clause.
Fallback: n/a
Prohibited / escalate: Any residuals clause allowing use of information retained in unaided memory.
Rationale: Residuals clauses can swallow the protection; escalate rather than negotiate wording.
Priority: High

## topic: nda.term
Preferred: Disclosures made during a 1- to 2-year disclosure period are protected for 2 years after disclosure; trade secrets are protected for as long as they remain trade secrets.
Fallback: 18 months after disclosure, plus trade secrets for as long as they qualify.
Prohibited / escalate: Obligations end with the agreement, or trade secrets lose protection at a fixed date.
Model language: "provided that obligations with respect to trade secrets continue for as long as the information remains a trade secret under applicable law"
Rationale: Balanced term for a mutual NDA; trade secrets need an open-ended tail.
Priority: High

## topic: nda.non-solicit
Preferred: No non-solicit or non-compete in an NDA.
Fallback: Mutual non-solicit of employees the party met through the discussions, 12 months, with a general-solicitation exception.
Prohibited / escalate: Any non-compete; a non-solicit longer than 12 months or without the general-solicitation exception.
Rationale: Restrictive covenants belong in the deal agreement and can be unenforceable in some states.
Priority: High

## topic: nda.remedies
Preferred: Breach may cause irreparable harm; either party may seek injunctive relief in addition to other remedies.
Fallback: n/a
Prohibited / escalate: Waiver of injunctive relief, or a liability cap that applies to confidentiality breaches.
If missing: If the agreement does not address equitable relief for a breach of confidentiality, add the clause from the Example Text.
Model language: "Each party acknowledges that unauthorised use or disclosure of the other party's Confidential Information may cause irreparable harm for which damages would not be an adequate remedy, and that the Disclosing Party may seek injunctive or other equitable relief to prevent or restrain any actual or threatened breach of this Agreement, in addition to any other remedy available at law or in equity."
Rationale: Symmetric remedies; "may seek" is acceptable in a mutual NDA.
Priority: Medium

## topic: nda.whistleblower-dtsa
Preferred: Nothing prevents reporting to a government agency; where an individual is bound, include the 18 U.S.C. 1833(b) immunity notice.
Fallback: n/a
Prohibited / escalate: Language that restricts reporting to regulators.
If missing: If the agreement binds an individual and gives no notice of the immunity under 18 U.S.C. 1833(b), add the clause from the Example Text.
Model language: "Nothing in this Agreement prevents either party or any of its Representatives from reporting a possible violation of law to, or communicating with, any government agency or regulator, or from making any other disclosure that is protected by law. Any individual bound by this Agreement is notified that, under 18 U.S.C. 1833(b), an individual is immune from criminal and civil liability under any federal or state trade secret law for disclosing a trade secret (a) in confidence to a federal, state or local government official, directly or indirectly, or to an attorney, solely to report or investigate a suspected violation of law, or (b) in a complaint or other document filed under seal in a lawsuit or other proceeding; and that an individual who sues an employer for retaliation for reporting a suspected violation of law may disclose the trade secret to the individual's attorney and use it in the court proceeding, if the individual files any document containing the trade secret under seal and does not disclose the trade secret except under court order."
Rationale: Preserves statutory rights; the DTSA notice preserves exemplary damages and fee recovery against individuals. [verify] applicability per party type.
Priority: Medium

## topic: nda.trade-secret-preservation
Preferred: Nothing in the NDA limits either party's rights and remedies for trade secrets under applicable law, and trade-secret obligations outlast the fixed term.
Fallback: n/a
Prohibited / escalate: Language disclaiming obligations implied by law, or ending trade-secret protection at a fixed date.
If missing: If the agreement neither preserves trade-secret rights under applicable law nor continues trade-secret obligations beyond its fixed term, it is not acceptable: add the clause from the Example Text.
Model language: "Nothing in this Agreement limits either party's rights or remedies, or the other party's obligations, with respect to trade secrets under applicable law, and the Receiving Party's obligations with respect to any Confidential Information that is a trade secret continue for as long as that information remains a trade secret under applicable law, notwithstanding the expiration or termination of this Agreement."
Rationale: An NDA that caps trade-secret protection can undermine the "reasonable measures" a trade secret requires.
Priority: High

## topic: nda.assignment
Preferred: No assignment without consent, except to a successor of all or substantially all of the relevant business that assumes the agreement.
Fallback: Consent not to be unreasonably withheld.
Prohibited / escalate: Free assignment.
If missing: If the agreement has no assignment clause, add the restriction from the Example Text.
Model language: "Neither party may assign this Agreement without the prior written consent of the other party, except to a successor to all or substantially all of the business or assets to which this Agreement relates that assumes this Agreement in writing. Any other attempted assignment is void."
Rationale: Symmetric and market standard.
Priority: Medium

## topic: nda.governing-law-venue
Preferred: Delaware law; courts of Delaware, non-exclusive.
Fallback: The law of either party's home state, with non-exclusive venue.
Prohibited / escalate: Exclusive venue in a jurisdiction neither party is in.
If missing: If the agreement names no governing law, add the clause from the Example Text.
Model language: "This Agreement is governed by the laws of the State of Delaware, without regard to its conflict-of-laws rules. Each party submits to the non-exclusive jurisdiction of the state and federal courts located in the State of Delaware for any dispute arising out of or relating to this Agreement."
Rationale: Neutral default for a mutual NDA; venue should not be a weapon.
Priority: Medium

## topic: nda.confidentiality-of-agreement
Preferred: The existence and terms of the discussions are Confidential Information of both parties.
Fallback: n/a
Prohibited / escalate: n/a
Model language: "The existence and terms of this Agreement, and the fact and content of the parties' discussions about the Purpose, are Confidential Information of each party."
Rationale: Protects deal confidentiality.
Priority: Low

## topic: nda.housekeeping
Preferred: Effective date, legal names, notice details and signatory authority confirmed.
Fallback: n/a
Prohibited / escalate: Prior signature artefacts or another deal's names left in the document.
Rationale: Business confirmations: comment, do not edit.
Priority: Low
