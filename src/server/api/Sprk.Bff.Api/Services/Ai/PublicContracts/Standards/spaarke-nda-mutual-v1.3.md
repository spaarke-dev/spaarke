# Playbook: Spaarke NDA – Mutual v1.3
Version: 1.3 | Owner: Spaarke Legal Engineering | Effective: 2026-12-06 | Jurisdiction default: Delaware | Side: mutual | Status: Release candidate

Scope. Agreement family: non-disclosure agreement where each party discloses and receives. Represented side: mutual (apply every position to both parties). Commercial context: standard commercial discussions between businesses, not M&A. Jurisdiction: United States; Delaware default. Negotiation stage: acceptable end state; fallbacks in order. Do not use for: one-way NDAs, M&A confidentiality agreements, employee confidentiality agreements.

Defined terms. Model language uses Confidential Information, Disclosing Party, Receiving Party, Purpose, Representatives, Effective Date and this Agreement. The Disclosing Party and the Receiving Party are roles: each party is the Disclosing Party for the information it discloses and the Receiving Party for the information it receives, so every obligation runs both ways.

Sources. Model language is adapted, with changes, from the Common Paper Mutual Non-Disclosure Agreement (Version 1.0), the Bonterms Mutual NDA (Version 1.0), © 2021, and the Common Paper AI Addendum, each licensed under CC BY 4.0, and from the text of 18 U.S.C. § 1833(b).

## topic: nda.definition-unmarked
Preferred: Confidential Information is information disclosed in connection with the Purpose, in any form, that is identified as confidential or that should reasonably be understood to be confidential from its nature and the circumstances of its disclosure.
Fallback: Marking required, with written designation within 30 days for information disclosed unmarked or orally.
Prohibited / escalate: Marking-only definition with no designation window.
Model language: "In this Agreement, "Confidential Information" means information, in any form (including written, electronic, oral and visual information and information learned by inspection), that is disclosed by or on behalf of a party (the "Disclosing Party") to the other party (the "Receiving Party") in connection with the Purpose and that (a) is marked or otherwise identified as confidential or proprietary when it is disclosed, or (b) should reasonably be understood to be confidential or proprietary due to its nature and the circumstances of its disclosure. Confidential Information does not include information that is excluded under the exclusions stated in this Agreement."
Rationale: The two-part test is the balanced market standard and the only form that survives a missed marking. A written NDA sets what the recipient owes, and trade-secret status depends on reasonable measures to keep the information secret (18 U.S.C. § 1839(3)(A); 6 Del. C. § 2001(4)), so a definition that forfeits unmarked information puts that status at risk.
Priority: High

## topic: nda.oral-disclosure
Preferred: No separate rule: oral and visual disclosures are protected under the same two-part test as written ones.
Fallback: Protected if summarized in writing within 30 days.
Prohibited / escalate: Oral disclosures excluded entirely. Comment on a confirmation window shorter than 30 days; do not escalate it.
Model language: "Confidential Information may be disclosed in any form, including in writing, electronically, orally, visually or by inspection, and information disclosed orally, visually or by inspection is Confidential Information on the same terms as information disclosed in writing."
Rationale: Much early-stage discussion is oral. A separate confirm-in-writing rule is enforced as written and forfeits protection whenever a confirmation is missed, so one definition covers every form of disclosure.
Priority: Medium

## topic: nda.exclusion-prior-possession
Preferred: Excluded if the recipient can demonstrate that it rightfully knew or possessed the information, without confidentiality restrictions, before receipt.
Fallback: Excluded if already known to the recipient before disclosure (no proof wording).
Prohibited / escalate: n/a
If missing: If the agreement has no prior-possession exclusion, it is not acceptable: add the exclusion from the Example Text.
Model language: "Confidential Information does not include information that the Receiving Party can demonstrate it rightfully knew or possessed, without confidentiality restrictions, before receiving it from the Disclosing Party."
Rationale: Standard exclusion. Information the recipient already had was not acquired under a duty to keep it secret (18 U.S.C. § 1839(5)); putting the burden on the recipient keeps the exclusion provable. Without the standard exclusions each party's obligations would reach information it already owns.
Priority: Medium

## topic: nda.exclusion-independent-development
Preferred: Excluded if independently developed without using or referencing the other party's Confidential Information, as the recipient can demonstrate.
Fallback: n/a
Prohibited / escalate: Independent development without the "without using" qualifier.
Model language: "Confidential Information does not include information that the Receiving Party can demonstrate was independently developed by or for the Receiving Party without using or referencing the Disclosing Party's Confidential Information."
Rationale: Independent derivation is lawful (18 U.S.C. § 1839(6)(B)), so legitimate parallel work stays free; the qualifier prevents disclosed information from being passed off as independent work.
Priority: Medium

## topic: nda.exclusion-third-party
Preferred: Excluded if rightfully received from a third party without confidentiality restrictions.
Fallback: Excluded unless the recipient knew or had reason to know that the third party was breaching a confidentiality obligation.
Prohibited / escalate: n/a
Model language: "Confidential Information does not include information that the Receiving Party can demonstrate it rightfully received from a third party without confidentiality restrictions."
Rationale: Standard exclusion. The Fallback uses "knew or had reason to know" because that is the statutory standard for misappropriation (18 U.S.C. § 1839(5)(B)(ii); 6 Del. C. § 2001(2)); an actual-knowledge clause is weaker than the law that already applies to trade secrets.
Priority: Medium

## topic: nda.one-sided-carveouts
Preferred: No exclusions beyond the standard four (public, prior possession, third-party source, independent development), and every exclusion applies equally to both parties.
Fallback: A narrow, defined carve-out that applies to both parties (for example a mutual feedback clause limited to feedback about the other party's own products).
Prohibited / escalate: A carve-out that removes a class of only one party's information. Escalate any one-sided carve-out the other party will not delete or make mutual.
Model language: n/a
Rationale: A mutual NDA should be mutual in substance. An extra carve-out removes the contractual duty for that class of information and can be used to argue that its owner did not take reasonable measures to protect it (18 U.S.C. § 1839(3)(A)). The fix is to delete the carve-out or redraft it to apply to both parties, not to insert a clause.
Priority: High

## topic: nda.purpose-limited-use
Preferred: Use solely for the Purpose; no disclosure except as the agreement permits; protect with at least the care used for its own similar information and no less than reasonable care.
Fallback: Use solely for the Purpose; protect with reasonable care.
Prohibited / escalate: No purpose limit; use "for any lawful purpose"; a blank or open-ended Purpose (for example "any business purpose"). Comment where the Purpose is too vague to enforce; do not escalate it.
Model language: "The Receiving Party shall (a) use the Disclosing Party's Confidential Information solely for the Purpose, (b) not disclose the Disclosing Party's Confidential Information to any third party without the Disclosing Party's prior written approval, except to its Representatives and as required by law, in each case as this Agreement permits, and (c) protect the Disclosing Party's Confidential Information using at least the same protections that the Receiving Party uses for its own similar information, and no less than a reasonable standard of care."
Rationale: The use restriction is the core of an NDA. Use beyond what the owner consented to is misappropriation of a trade secret (18 U.S.C. § 1839(5)(B)), and the Purpose defines that consent, so a vague Purpose weakens the whole agreement.
Priority: High

## topic: nda.representatives
Preferred: Disclosure to Representatives with a need to know for the Purpose who are bound by confidentiality obligations no less protective; each party is responsible for its Representatives' compliance.
Fallback: Representatives bound by written or professional obligations of confidentiality.
Prohibited / escalate: No responsibility for Representatives.
Model language: "The Receiving Party may disclose the Disclosing Party's Confidential Information to its employees, agents, advisors, contractors and other representatives ("Representatives") who have a reasonable need to know it for the Purpose, provided that those Representatives are bound by confidentiality obligations no less protective of the Disclosing Party than those in this Agreement. A provider of a third-party software tool or service is a Representative only if it is bound in that way. The Receiving Party remains responsible for its Representatives' compliance with this Agreement."
Rationale: Representatives are not parties, so the remedy must lie against the party that chose to share. Entering information into a third-party tool is a disclosure to that tool's provider, so the provider counts only when it is bound like any other Representative.
Priority: High

## topic: nda.compelled-disclosure
Preferred: Disclosure to the extent required by law, regulation, subpoena or court order; prompt notice where legally permitted; reasonable cooperation at the disclosing party's expense; disclosure limited to what is legally required.
Fallback: Notice where legally permitted.
Prohibited / escalate: Recipient may disclose on its own judgment with no notice.
If missing: If the compelled-disclosure clause has no obligation to notify the disclosing party, it is not acceptable: add the notice obligation from the Example Text.
Model language: "The Receiving Party may disclose the Disclosing Party's Confidential Information to the extent required by law, regulation, a regulatory authority, subpoena or court order, provided that, to the extent legally permitted, the Receiving Party gives the Disclosing Party reasonable advance written notice of the required disclosure and reasonably cooperates, at the Disclosing Party's expense, with the Disclosing Party's efforts to obtain a protective order or confidential treatment. The Receiving Party shall disclose only the portion of the Confidential Information that it is legally required to disclose, and the information disclosed remains Confidential Information for all other purposes. This notice obligation does not apply to a report to, or a communication with, a government agency that is protected by law."
Rationale: A contract cannot stop a party from obeying legal process; the clause exists so the owner can seek a protective order first. The trigger is stated in full because a narrow "legally required" exception can fail the party relying on it, and the notice duty must not reach protected reports to government agencies (18 U.S.C. § 1833(b); 17 C.F.R. § 240.21F-17(a)).
Priority: Medium

## topic: nda.reverse-engineering
Preferred: No reverse engineering, decompiling, disassembling or analyzing the composition of technology or materials provided as Confidential Information.
Fallback: n/a
Prohibited / escalate: Silence where prototypes, samples, hardware, firmware or software are disclosed; an express right to reverse engineer. Escalate if the other party asks for an express right to reverse engineer.
If missing: If the agreement has no reverse-engineering restriction and the Purpose or the disclosures involve prototypes, samples, hardware, firmware or software, it is not acceptable: add the restriction from the Example Text.
Model language: "The Receiving Party shall not reverse engineer, decompile or disassemble any technology, software, prototype, sample or other material provided as Confidential Information, and shall not analyze the composition of any sample or material provided as Confidential Information."
Rationale: Reverse engineering is lawful unless a contract forbids it (18 U.S.C. § 1839(6)(B)). A party that lawfully holds a prototype or software and reverse engineers it commits no misappropriation, so silence leaves the owner with no claim whenever tangible items or software change hands.
Priority: High

## topic: nda.copying-and-breach-notice
Preferred: Copies only as needed for the Purpose, with notices retained; prompt notice of unauthorized use or disclosure.
Fallback: Prompt notice of unauthorized disclosure.
Prohibited / escalate: n/a
Model language: "The Receiving Party may copy the Disclosing Party's Confidential Information only as needed for the Purpose and shall reproduce on each copy any confidentiality or proprietary notice that appears on the original. The Receiving Party shall notify the Disclosing Party in writing promptly after becoming aware of any unauthorized use or disclosure of the Disclosing Party's Confidential Information."
Rationale: No law requires a recipient to report a breach of an NDA, so the duty exists only if the contract creates it. Prompt notice lets the owner act while relief is still available: the limitation period for a federal trade-secret claim runs from when the misappropriation is or should have been discovered (18 U.S.C. § 1836(d)). The balanced model forms are silent on this topic, so its absence is not a defect.
Priority: Low

## topic: nda.data-use-licence-back
Preferred: No use of the other party's information, or anything derived from it, other than for the Purpose; expressly including no use to train or improve any machine-learning or artificial-intelligence model, and no input into a third-party tool that trains on or retains it.
Fallback: A mutual feedback clause limited to feedback about the other party's own products.
Prohibited / escalate: Use of derived, anonymized or aggregated data for general product development, model training or third parties. Escalate any derived-data or aggregated-data license: it belongs in the definitive agreement.
Model language: "The Receiving Party shall not use the Disclosing Party's Confidential Information, or any data or information derived from it, including in anonymized or aggregated form, for any purpose other than the Purpose. Without limiting the previous sentence, the Receiving Party shall not (a) use the Disclosing Party's Confidential Information to train, fine-tune or otherwise create or improve any machine-learning or artificial-intelligence model, or (b) enter the Disclosing Party's Confidential Information into any software tool or system whose provider may use it to create or improve a model or may retain it beyond the session in which it is entered, unless that provider is bound as a Representative under this Agreement. Any output of a tool or system that contains the Disclosing Party's Confidential Information remains the Disclosing Party's Confidential Information."
Rationale: Any use outside the Purpose is already a breach and, for trade secrets, misappropriation (18 U.S.C. § 1839(5)(B)); a derived-data or "improve our products" clause is a license that removes that protection. The clause bars training and tools that train on or retain the information, not the use of artificial-intelligence tools as such, because each party is also a recipient and information absorbed into a model cannot be returned or destroyed.
Priority: High

## topic: nda.no-licence-no-warranty
Preferred: No license is granted except to use for the Purpose; each party keeps its rights; information is provided as is.
Fallback: n/a
Prohibited / escalate: An implied license; a warranty of accuracy or completeness given by either party.
Model language: "The Disclosing Party retains all of its intellectual property and other rights in its Confidential Information, and its disclosure of Confidential Information to the Receiving Party grants no license under those rights, other than the right to use the Confidential Information for the Purpose as this Agreement permits. All Confidential Information is provided on an "as is" basis, with all faults and without warranties of any kind, including warranties of accuracy, completeness, title, merchantability and fitness for a particular purpose."
Rationale: Standard and symmetric: an evaluation should create no rights in the other party's information and no liability for its content.
Priority: Low

## topic: nda.return-destruction
Preferred: Stop using at expiration or termination; return or destroy promptly, and within 30 days, after written request; written confirmation on request; copies kept under standard backup or record-retention policies or as required by law stay subject to the agreement.
Fallback: Return or destroy on request, without a deadline.
Prohibited / escalate: No obligation to return or destroy.
If missing: If the agreement has no obligation to return or destroy Confidential Information, it is not acceptable: add the obligation from the Example Text.
Model language: "On expiration or termination of this Agreement, the Receiving Party shall cease using the Disclosing Party's Confidential Information. Promptly, and in any event within 30 days, after the Disclosing Party's written request, the Receiving Party shall destroy the Disclosing Party's Confidential Information in its possession or control or return it to the Disclosing Party and, if the Disclosing Party requests, confirm in writing that it has done so. The Receiving Party may retain Confidential Information in accordance with its standard backup or record retention policies or as required by law, and this Agreement continues to apply to any Confidential Information so retained for as long as it is retained."
Rationale: Workable for both parties: use stops when the agreement ends, destruction follows a request, and the retention exception reflects how backup systems and record-keeping duties work. Retained copies must stay under the agreement without time limit, or retention undermines the reasonable measures a trade secret requires (18 U.S.C. § 1839(3)(A)).
Priority: Medium

## topic: nda.residuals
Preferred: No residuals clause.
Fallback: n/a
Prohibited / escalate: Any residuals clause allowing use of information retained in unaided memory. Escalate; do not negotiate its wording at reviewer level.
Model language: n/a
Rationale: A residuals clause is consent to use whatever stays in memory, and use with consent is not misappropriation (18 U.S.C. § 1839(5)(B)), so the clause works as a defense that can swallow the protection. The fix is deletion. If the other party's concern is freedom to operate, offer instead a sentence confirming that neither party is prevented from developing similar or competing products provided it does not breach the agreement.
Priority: High

## topic: nda.term
Preferred: A 1- to 2-year term for disclosures that either party may end by notice; obligations continue for 2 years after the agreement expires or is terminated; trade secrets are protected for as long as they remain trade secrets.
Fallback: Obligations lasting not less than 1 year, with trade secrets protected for as long as they qualify (18 months is acceptable).
Prohibited / escalate: Obligations end with the agreement, or trade secrets lose protection at a fixed date. Comment on perpetual obligations for all information; do not escalate them.
Model language: "This Agreement begins on the Effective Date and expires 1 year after the Effective Date, and either party may terminate it earlier by written notice to the other party. The Receiving Party's obligations with respect to Confidential Information disclosed before expiration or termination continue for 2 years after this Agreement expires or is terminated, except that they continue (a) for any Confidential Information that is a trade secret, for as long as it remains a trade secret under applicable law, and (b) for any Confidential Information retained after that period as this Agreement permits, for as long as it is retained."
Rationale: No law fixes the number of years; 2 years sits within market practice for commercial NDAs, and a single end date is simpler to administer than a clock that runs from each disclosure. The open-ended period for trade secrets matters most: letting the obligation lapse can be used as evidence that the owner stopped taking reasonable measures to keep the information secret (18 U.S.C. § 1839(3)(A)).
Priority: High

## topic: nda.non-solicit
Preferred: No non-solicit, no-hire or non-compete in an NDA.
Fallback: Mutual non-solicit of employees the party met through the discussions, 12 months, with exceptions for general advertising and for employees who approach unprompted; no bar on hiring.
Prohibited / escalate: Any non-compete; any no-hire; a non-solicit longer than 12 months, covering all employees, or without the general-solicitation exception. Also escalate any non-solicit where either party or the affected employees are in California.
Model language: n/a
Rationale: Restrictive covenants belong in the definitive agreement. An agreement between businesses not to recruit, solicit or hire each other's workers carries antitrust exposure unless it is narrow and reasonably necessary to a broader collaboration, and state law on restraints of trade varies, with California the strictest. The fix is deletion.
Priority: High

## topic: nda.remedies
Preferred: Breach may cause irreparable harm; the Disclosing Party may seek equitable relief, including an injunction, in addition to other remedies.
Fallback: n/a
Prohibited / escalate: Waiver of equitable relief; a liability cap that applies to confidentiality breaches. Escalate liquidated damages, an indemnity or one-way fee-shifting.
If missing: If the agreement does not address equitable relief for a breach of confidentiality, add the clause from the Example Text.
Model language: "Each party acknowledges that a breach of this Agreement may cause irreparable harm for which monetary damages are an insufficient remedy. Upon a breach or threatened breach of this Agreement, the Disclosing Party is entitled to seek appropriate equitable relief, including an injunction, in addition to its other remedies."
Rationale: Symmetric remedies. An injunction is at the court's discretion, so the clause gives a right to seek relief and an acknowledgement that supports the request; remedies under trade-secret law exist independently of the clause (18 U.S.C. § 1836(b)(3); 6 Del. C. § 2007(b)(1)).
Priority: Medium

## topic: nda.whistleblower-dtsa
Preferred: Nothing in the NDA prevents any person from reporting possible violations of law to, or communicating with, a government agency, and no notice to or consent of the other party is needed for that; where an individual is a party or signs in a personal capacity, include the 18 U.S.C. § 1833(b) immunity notice.
Fallback: n/a
Prohibited / escalate: Language that restricts reporting to regulators, or requires notice or consent before such a report. Escalate any restriction on communications with regulators.
If missing: If the agreement has no statement preserving reports to government agencies, add the first sentence of the Example Text. If an individual is a party to the agreement or signs it in a personal capacity (typically a contractor or consultant) and the agreement gives no notice of the immunity under 18 U.S.C. § 1833(b), add the whole Example Text.
Model language: "Nothing in this Agreement prohibits or restricts any person from reporting possible violations of law to, or communicating with, any government agency or regulatory authority, and no person is required to give notice to, or obtain the consent of, either party before doing so, including under the compelled-disclosure provisions of this Agreement. Each individual who is a party to this Agreement or who signs it in a personal capacity is notified, as provided in 18 U.S.C. § 1833(b), that an individual shall not be held criminally or civilly liable under any federal or state trade secret law for the disclosure of a trade secret that (a) is made (i) in confidence to a federal, state or local government official, either directly or indirectly, or to an attorney, and (ii) solely for the purpose of reporting or investigating a suspected violation of law, or (b) is made in a complaint or other document filed in a lawsuit or other proceeding, if such filing is made under seal. An individual who files a lawsuit for retaliation by an employer for reporting a suspected violation of law may disclose the trade secret to the attorney of the individual and use the trade secret information in the court proceeding, if the individual (a) files any document containing the trade secret under seal and (b) does not disclose the trade secret, except pursuant to court order."
Rationale: The immunity exists whether or not the contract mentions it (18 U.S.C. § 1833(b)(1)). The notice is owed only to an individual employee, contractor or consultant, and a party that omits it cannot recover exemplary damages or attorney fees from that individual (18 U.S.C. § 1833(b)(3)); it is not required between two companies. No person may enforce a confidentiality agreement to impede an individual from communicating with the Securities and Exchange Commission (17 C.F.R. § 240.21F-17(a)), so every NDA carries the reporting sentence. Treat this topic as High priority when an individual is bound.
Priority: Medium

## topic: nda.trade-secret-preservation
Preferred: Nothing in the NDA limits either party's rights and remedies for trade secrets under applicable law, and trade-secret obligations outlast the fixed term.
Fallback: n/a
Prohibited / escalate: Language disclaiming duties implied by law; trade-secret protection ending at a fixed date. Escalate either.
If missing: If the agreement does not preserve trade-secret rights and remedies under applicable law, it is not acceptable: add the clause from the Example Text. Correct a marking-only definition or a fixed end date for trade secrets under the definition and term topics; this clause does not cure them.
Model language: "Nothing in this Agreement limits either party's rights or remedies under applicable trade secret law. Each party's obligations under this Agreement are in addition to, and do not replace, its duties under that law, and its obligations with respect to trade secrets continue for the period stated in the term provisions of this Agreement."
Rationale: Statutory and contractual remedies coexist (6 Del. C. § 2007(b)(1)), but an NDA's own terms can cap what the law would otherwise protect, which undermines the reasonable measures a trade secret requires (18 U.S.C. § 1839(3)(A)). The duration of trade-secret obligations is stated once, in the term clause, so the two clauses cannot conflict.
Priority: High

## topic: nda.assignment
Preferred: No assignment without consent, except to a successor in a merger, acquisition or transfer of all or substantially all of the business or assets, which is bound by the agreement.
Fallback: Consent not to be unreasonably withheld.
Prohibited / escalate: Free assignment.
If missing: If the agreement has no assignment clause, add the restriction from the Example Text.
Model language: "Neither party may assign this Agreement without the prior written consent of the other party, except that either party may assign this Agreement without consent in connection with a merger, reorganization, acquisition or other transfer of all or substantially all of its business, assets or voting securities. Any other attempted assignment is void. This Agreement binds and benefits each party's permitted successors and assigns."
Rationale: Symmetric and market standard. Contract rights are generally assignable unless the contract says otherwise, so silence means free assignment. A party concerned about the other's successor can end the agreement by notice and require return or destruction.
Priority: Medium

## topic: nda.governing-law-venue
Preferred: Delaware law where either party has a Delaware connection (otherwise the law of one party's home state); exclusive jurisdiction of the state and federal courts there; either party may seek equitable relief in any court of competent jurisdiction.
Fallback: The other party's home-state law and courts on the same mutual terms; or non-exclusive jurisdiction.
Prohibited / escalate: Exclusive venue in a place where neither party has a presence.
If missing: If the agreement names no governing law, add the clause from the Example Text; where neither party has a Delaware connection, name the home state of one party in place of Delaware.
Model language: "This Agreement is governed by the laws of the State of Delaware, without regard to its conflict-of-laws rules. The state and federal courts located in the State of Delaware have exclusive jurisdiction and venue over any dispute arising out of or relating to this Agreement, and each party submits to the jurisdiction of those courts, except that either party may seek equitable relief or enforcement of a judgment in any court of competent jurisdiction."
Rationale: Exclusive courts avoid parallel suits, and the equitable-relief exception keeps the freedom to stop a misuse wherever it happens. Delaware's statute makes a choice of Delaware law conclusive when the parties submit to Delaware jurisdiction, but it does not apply to a contract involving less than $100,000 (6 Del. C. § 2708), and an NDA usually states no value; Delaware is therefore the default only where a party has a Delaware connection. The clause names the state and federal courts in the state, not a single court.
Priority: Medium

## topic: nda.confidentiality-of-agreement
Preferred: The existence and status of the discussions and the terms of the NDA are Confidential Information of both parties.
Fallback: Each party may disclose the NDA's existence and terms, in confidence, to current or prospective investors, lenders or acquirers.
Prohibited / escalate: n/a
Model language: "The existence and status of the parties' discussions about the Purpose and the terms of this Agreement are the Confidential Information of each party."
Rationale: Protects deal confidentiality for both parties. The compelled-disclosure and government-reporting provisions apply to this information as they do to any other Confidential Information.
Priority: Low

## topic: nda.housekeeping
Preferred: Effective date, legal names, notice details and signatory authority confirmed.
Fallback: n/a
Prohibited / escalate: Prior signature artifacts or another deal's names left in the document.
Model language: n/a
Rationale: Business confirmations: comment, do not edit. Also comment where (a) an entire-agreement clause would replace an earlier NDA between the same parties, including one with longer protection, (b) disclosures were made before the effective date and the definition does not cover them, or (c) an individual signs in a personal capacity, which brings in the immunity notice under the whistleblower topic.
Priority: Low
