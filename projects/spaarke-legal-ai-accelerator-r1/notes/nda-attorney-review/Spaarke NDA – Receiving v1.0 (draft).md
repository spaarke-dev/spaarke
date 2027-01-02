# Playbook: Spaarke NDA – Receiving v1.0-draft
Version: 1.0-draft | Owner: Spaarke Legal Engineering | Effective: 2026-12-06 | Jurisdiction default: Delaware | Side: receiving | Status: DRAFT for attorney review: model language drafted by Spaarke Legal Engineering 2026-12-06, not attorney-approved

Scope. Agreement family: one-way non-disclosure agreement where the represented party only receives the other party's information. Represented side: receiving (the Receiving Party). Commercial context: standard commercial discussions, not M&A. Jurisdiction: United States; Delaware default. Negotiation stage: acceptable end state; fallbacks in order. Positions favour the Receiving Party but stay within what a reasonable disclosing party will sign. Do not use for: mutual NDAs, NDAs where the represented party also discloses, M&A confidentiality agreements, employee confidentiality agreements.

## topic: nda.definition-unmarked
Preferred: Confidential Information is limited to non-public information marked or identified as confidential when disclosed, or designated as confidential in writing within 30 days after an unmarked or oral disclosure.
Fallback: Information marked or identified as confidential, or that a reasonable person would understand to be confidential given its nature and the circumstances of disclosure.
Prohibited / escalate: A definition covering all information disclosed, whether or not confidential in nature, with no marking requirement and no reasonable-person limit.
Model language: "Confidential Information means non-public information that the Disclosing Party discloses to the Receiving Party for the Purpose and that is marked or identified as confidential at the time of disclosure or, if disclosed orally, visually or without a marking, is designated as confidential in a written notice delivered to the Receiving Party within 30 days after its disclosure."
Rationale: A clear marking rule tells the Receiving Party's team what they must protect and keeps unremarkable information out of scope.
Priority: High

## topic: nda.oral-disclosure
Preferred: Oral and visual disclosures are protected only if identified as confidential at the time and summarised in a written notice within 30 days.
Fallback: Protected when identified as confidential at the time of disclosure or reasonably understood to be confidential.
Prohibited / escalate: All oral and visual disclosures protected regardless of identification or nature.
Model language: "Information that the Disclosing Party discloses orally or visually is Confidential Information only if the Disclosing Party identifies it as confidential at the time of disclosure and summarises it in a written notice, identified as confidential, delivered to the Receiving Party within 30 days after its disclosure."
Rationale: Oral disclosures are hard to track; a written summary fixes what is protected.
Priority: Medium

## topic: nda.exclusion-prior-possession
Preferred: Excluded if known to or in the possession of the Receiving Party before disclosure, without an obligation of confidentiality to the Disclosing Party.
Fallback: Excluded if the Receiving Party can show prior possession by its records.
Prohibited / escalate: No prior-possession exclusion, or proof limited to contemporaneous written records only.
If missing: If the agreement has no prior-possession exclusion, it is not acceptable: add the exclusion from the Example Text.
Model language: "Confidential Information does not include information that was known to or in the possession of the Receiving Party before the Disclosing Party disclosed it, free of any obligation of confidentiality to the Disclosing Party."
Rationale: The Receiving Party must stay free to use what it already had.
Priority: High

## topic: nda.exclusion-independent-development
Preferred: Excluded if independently developed by or for the Receiving Party without use of the Disclosing Party's Confidential Information.
Fallback: Excluded if independently developed without use of or reference to the Disclosing Party's Confidential Information, as shown by the Receiving Party's records.
Prohibited / escalate: No independent-development exclusion, or a clean-team requirement that developers never had access to the Confidential Information.
If missing: If the agreement has no independent-development exclusion, it is not acceptable: add the exclusion from the Example Text.
Model language: "Confidential Information does not include information that is independently developed by or for the Receiving Party without use of the Disclosing Party's Confidential Information."
Rationale: Protects the Receiving Party's existing and future work in the same field.
Priority: High

## topic: nda.exclusion-third-party
Preferred: Excluded if received from a third party without a breach of an obligation of confidentiality known to the Receiving Party.
Fallback: Excluded if rightfully received from a third party without a duty of confidentiality.
Prohibited / escalate: An exclusion conditioned on the Receiving Party proving the third party's right to disclose.
If missing: If the agreement has no third-party-source exclusion, it is not acceptable: add the exclusion from the Example Text.
Model language: "Confidential Information does not include information that the Receiving Party receives from a third party, unless the Receiving Party knows that the third party disclosed it in breach of an obligation of confidentiality owed to the Disclosing Party."
Rationale: The Receiving Party cannot audit every third party's obligations; a knowledge standard is workable.
Priority: Medium

## topic: nda.purpose-limited-use
Preferred: Use only for the stated Purpose; protect with the same degree of care the Receiving Party uses for its own similar information, and no less than reasonable care.
Fallback: Use only for the Purpose; protect with reasonable care.
Prohibited / escalate: A standard of care above reasonable care (for example "highest" or "absolute"), or strict liability for any disclosure.
Model language: "The Receiving Party shall use the Disclosing Party's Confidential Information solely for the Purpose and shall protect it with the same degree of care that it uses to protect its own confidential information of a similar nature, and in no event less than reasonable care."
Rationale: A use limit is expected; the care standard should match how the Receiving Party already protects its own information.
Priority: High

## topic: nda.representatives
Preferred: Disclosure without consent to Representatives (affiliates, directors, officers, employees, contractors, professional advisors and financing sources) who need to know for the Purpose and are bound by written, professional or policy-based obligations of confidentiality; the Receiving Party is responsible for their breaches.
Fallback: Representatives bound by written obligations at least as protective as this Agreement.
Prohibited / escalate: The Disclosing Party's prior consent for each Representative, or a requirement that every Representative sign an agreement directly with the Disclosing Party.
If missing: If the agreement does not allow the Receiving Party to share Confidential Information with its Representatives, it is not acceptable: add the clause from the Example Text.
Model language: "The Receiving Party may disclose the Disclosing Party's Confidential Information to its Representatives who need to know it for the Purpose and who are bound by obligations of confidentiality, whether under a written agreement, a professional duty or the Receiving Party's policies, that are consistent with this Agreement. The Receiving Party is responsible for any breach of this Agreement by its Representatives."
Rationale: The Receiving Party cannot evaluate the opportunity without its team and advisors; responsibility for them is the fair trade.
Priority: High

## topic: nda.compelled-disclosure
Preferred: Notice where legally permitted and reasonably practicable; reasonable cooperation at the Disclosing Party's expense; disclosure of what the Receiving Party reasonably determines is legally required; no notice for routine regulatory examinations not directed at the Disclosing Party.
Fallback: Prompt notice where legally permitted, cooperation at the Disclosing Party's expense, and disclosure limited to what is legally required.
Prohibited / escalate: An obligation to resist or litigate a demand at the Receiving Party's own expense, or to give notice where notice is unlawful.
If missing: If the agreement has no exception for disclosure required by law, it is not acceptable: add the clause from the Example Text.
Model language: "If the Receiving Party or any of its Representatives is required by law, regulation, court order or other legal process to disclose any of the Disclosing Party's Confidential Information, the Receiving Party shall, to the extent legally permitted and reasonably practicable, give the Disclosing Party prompt notice so that it may seek a protective order or other remedy, and shall reasonably cooperate with those efforts at the Disclosing Party's expense. The Receiving Party may then disclose the portion of the Confidential Information that it reasonably determines it is legally required to disclose. No notice is required for a disclosure made in a routine examination by a regulatory authority that is not directed at the Disclosing Party or its Confidential Information."
Rationale: The Receiving Party must be able to obey the law without breaching the NDA or funding the Disclosing Party's fight.
Priority: High

## topic: nda.copying-and-breach-notice
Preferred: Copies as reasonably needed for the Purpose; notice of unauthorised use or disclosure promptly after the Receiving Party becomes aware of it.
Fallback: Copies only as needed for the Purpose with notices retained, and prompt written notice of unauthorised use or disclosure.
Prohibited / escalate: A notice deadline measured in hours, or an obligation to bear the Disclosing Party's investigation or remediation costs regardless of fault.
Model language: "The Receiving Party may make copies of the Disclosing Party's Confidential Information as reasonably needed for the Purpose, and shall notify the Disclosing Party promptly after becoming aware of any unauthorised use or disclosure of the Disclosing Party's Confidential Information."
Rationale: Prompt notice is reasonable; open-ended cost-shifting is not.
Priority: Low

## topic: nda.no-licence-no-warranty
Preferred: No licence is granted except to use for the Purpose; information is provided as is; nothing gives the Disclosing Party rights in the Receiving Party's own information or developments.
Fallback: No licence except for the Purpose; information provided as is.
Prohibited / escalate: An assignment or licence to the Disclosing Party of the Receiving Party's feedback, improvements or developments.
Model language: "No licence or other right in the Disclosing Party's Confidential Information or intellectual property is granted under this Agreement, except the right to use the Confidential Information for the Purpose. Nothing in this Agreement grants the Disclosing Party any right in any information, developments or materials of the Receiving Party."
Rationale: A one-way NDA should not become a route to claim the Receiving Party's work.
Priority: Medium

## topic: nda.return-destruction
Preferred: Return or destroy within 30 days after written request, with written confirmation on request; backup, archive, legally required and legal-hold copies may be kept, still subject to confidentiality.
Fallback: Certification by an officer, with the same retention exceptions.
Prohibited / escalate: A requirement to purge routine backups or archives, or a deadline shorter than 10 business days.
Model language: "Within 30 days after the Disclosing Party's written request, the Receiving Party shall return or destroy the Disclosing Party's Confidential Information in its possession and, if requested, confirm in writing that it has done so. The Receiving Party and its Representatives may keep copies held in routine backup or archive systems, copies they are required to keep by law, regulation or professional standards, and copies subject to a legal hold, and those copies remain subject to this Agreement for as long as they are kept."
Rationale: Backups cannot be selectively purged; regulated Representatives must keep records.
Priority: Medium

## topic: nda.residuals
Preferred: No residuals clause; a clause the Disclosing Party offers that lets the Receiving Party's personnel use general knowledge, skills and experience retained in unaided memory, without a licence under the Disclosing Party's patents or copyrights, is also acceptable.
Fallback: n/a
Prohibited / escalate: A restriction on the Receiving Party's personnel working on similar matters because they had access to Confidential Information.
Rationale: The Receiving Party does not need a residuals clause in standard commercial discussions, but should not accept a disguised restriction on its people.
Priority: Medium

## topic: nda.term
Preferred: A 1-year disclosure period; obligations end 2 years after disclosure; trade secrets protected for as long as they remain trade secrets.
Fallback: 3 years after disclosure, plus trade secrets for as long as they qualify.
Prohibited / escalate: Perpetual obligations for information that is not a trade secret, or a fixed term longer than 5 years.
If missing: If the agreement sets no end to the confidentiality obligations for information that is not a trade secret, it is not acceptable: add the term from the Example Text.
Model language: "The Receiving Party's obligations under this Agreement with respect to any Confidential Information continue for 2 years after the date of its disclosure, provided that obligations with respect to trade secrets continue for as long as the information remains a trade secret under applicable law."
Rationale: Obligations without an end date become impossible to administer; trade secrets keep the protection the law gives them.
Priority: High

## topic: nda.non-solicit
Preferred: No non-solicit, no-hire or non-compete in an NDA.
Fallback: Non-solicit of the Disclosing Party's employees the Receiving Party met through the discussions, up to 12 months, with a general-solicitation exception and no no-hire restriction.
Prohibited / escalate: Any non-compete or no-hire; a non-solicit longer than 12 months or without the general-solicitation exception.
Rationale: Restrictive covenants belong in the deal agreement and burden the Receiving Party's ordinary hiring.
Priority: High

## topic: nda.remedies
Preferred: The Disclosing Party may seek injunctive or other equitable relief under applicable law, in addition to other remedies.
Fallback: Acknowledgement that breach may cause irreparable harm, with "may seek" equitable relief.
Prohibited / escalate: An entitlement to an injunction without proof, a waiver of bond, liquidated damages, an indemnity for breach, or one-way fee-shifting against the Receiving Party.
Model language: "The Disclosing Party may seek injunctive or other equitable relief for an actual or threatened breach of this Agreement in accordance with applicable law, in addition to any other remedy available to it."
Rationale: Equitable relief is standard; presumptions and penalties shift the burden onto the Receiving Party.
Priority: Medium

## topic: nda.whistleblower-dtsa
Preferred: Nothing prevents reporting to a government agency; where an individual is bound, include the 18 U.S.C. 1833(b) immunity notice.
Fallback: n/a
Prohibited / escalate: Language that restricts reporting to regulators.
If missing: If the agreement binds an individual and gives no notice of the immunity under 18 U.S.C. 1833(b), add the clause from the Example Text.
Model language: "Nothing in this Agreement prevents either party or any of its Representatives from reporting a possible violation of law to, or communicating with, any government agency or regulator, or from making any other disclosure that is protected by law. Any individual bound by this Agreement is notified that, under 18 U.S.C. 1833(b), an individual is immune from criminal and civil liability under any federal or state trade secret law for disclosing a trade secret (a) in confidence to a federal, state or local government official, directly or indirectly, or to an attorney, solely to report or investigate a suspected violation of law, or (b) in a complaint or other document filed under seal in a lawsuit or other proceeding; and that an individual who sues an employer for retaliation for reporting a suspected violation of law may disclose the trade secret to the individual's attorney and use it in the court proceeding, if the individual files any document containing the trade secret under seal and does not disclose the trade secret except under court order."
Rationale: Preserves statutory rights; the notice matters where an individual signs. [verify] applicability per party type.
Priority: Medium

## topic: nda.assignment
Preferred: No assignment without consent, except to an affiliate or to a successor by merger, acquisition or sale of all or substantially all of the relevant business that assumes the agreement.
Fallback: Consent not to be unreasonably withheld, with the successor exception.
Prohibited / escalate: A restriction that treats a change of control of the Receiving Party as an assignment, or that applies to the Receiving Party only.
Model language: "Neither party may assign this Agreement without the other party's prior written consent, except to an affiliate or to a successor to all or substantially all of its business or assets, whether by merger, acquisition or otherwise, that assumes this Agreement in writing."
Rationale: Corporate reorganisations should not need the Disclosing Party's consent.
Priority: Medium

## topic: nda.governing-law-venue
Preferred: Delaware law; exclusive jurisdiction of the Delaware courts, or of the courts of the Receiving Party's home state.
Fallback: Delaware law with non-exclusive venue.
Prohibited / escalate: Exclusive venue in a jurisdiction where the Receiving Party has no presence, or a jury waiver or fee-shifting provision that applies only against the Receiving Party.
If missing: If the agreement names no governing law, add the clause from the Example Text.
Model language: "This Agreement is governed by the laws of the State of Delaware, without regard to its conflict-of-laws rules. Each party submits to the exclusive jurisdiction of the state and federal courts located in the State of Delaware for any dispute arising out of or relating to this Agreement."
Rationale: The Receiving Party is the likely defendant; a predictable, convenient forum limits its exposure.
Priority: Medium

## topic: nda.confidentiality-of-agreement
Preferred: Neither party discloses the existence or terms of the agreement or the discussions, except to Representatives or as required by law.
Fallback: n/a
Prohibited / escalate: A restriction that binds the Receiving Party only.
Model language: "Each party shall keep the existence and terms of this Agreement, and the fact and content of the parties' discussions about the Purpose, confidential, and shall disclose them only to its Representatives who need to know them or as required by law."
Rationale: The Receiving Party also has an interest in keeping its evaluation private.
Priority: Low

## topic: nda.housekeeping
Preferred: Effective date, legal names, notice details and signatory authority confirmed.
Fallback: n/a
Prohibited / escalate: Prior signature artefacts or another deal's names left in the document.
Rationale: Business confirmations: comment, do not edit.
Priority: Low
