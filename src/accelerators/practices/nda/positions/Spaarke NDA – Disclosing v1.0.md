# Playbook: Spaarke NDA – Disclosing v1.0
Version: 1.0 | Owner: Spaarke Legal Engineering | Effective: 2026-12-06 | Jurisdiction default: Delaware | Side: disclosing | Status: Release candidate

Scope. Agreement family: one-way non-disclosure agreement where the represented party only discloses its information to the other party. Represented side: disclosing (the Disclosing Party). Commercial context: standard commercial discussions between businesses, not M&A. Jurisdiction: United States; Delaware default. Negotiation stage: acceptable end state; fallbacks in order. Positions favor the Disclosing Party but stay within what a reasonable receiving party will sign. Do not use for: mutual NDAs, NDAs where the represented party also receives, M&A confidentiality agreements, employee confidentiality agreements.

Defined terms. Model language uses Confidential Information, Disclosing Party, Receiving Party, Purpose, Representatives, Effective Date and this Agreement.

Sources. Model language is adapted, with changes, from the Common Paper Mutual Non-Disclosure Agreement (Version 1.0), the Bonterms Mutual NDA (Version 1.0), © 2021, and the Common Paper AI Addendum, each licensed under CC BY 4.0, and from the text of 18 U.S.C. § 1833(b).

## topic: nda.definition-unmarked
Preferred: Confidential Information covers all non-public information disclosed by or on behalf of the Disclosing Party in connection with the Purpose, in any form, whether or not marked, including disclosures made before signing, together with the Receiving Party's notes and analyses to the extent they contain it.
Fallback: The two-part test: information identified as confidential, or that should reasonably be understood to be confidential from its nature and the circumstances of its disclosure.
Prohibited / escalate: Marking-only definition, or a written-designation rule with no window or a window under 30 days.
Model language: "In this Agreement, "Confidential Information" means all non-public information, in any form, that is disclosed by or on behalf of the Disclosing Party to the Receiving Party or its Representatives in connection with the Purpose, whether before or after the Effective Date and whether or not it is marked or identified as confidential, together with all notes, analyses, summaries and other materials prepared by or for the Receiving Party to the extent that they contain or reflect that information. Confidential Information does not include information that is excluded under the exclusions stated in this Agreement."
Rationale: The Disclosing Party should not lose protection through a missed marking, and a written NDA does not reach disclosures made before signing unless it says so. The link to the Purpose keeps the definition tied to information that is confidential in fact. Keep marking as an internal practice even though the clause does not require it, because trade-secret status depends on reasonable measures to keep the information secret (18 U.S.C. § 1839(3)(A)).
Priority: High

## topic: nda.oral-disclosure
Preferred: Oral and visual disclosures, including information seen on a site visit or by inspection, are protected in the same way as written ones, with no identification or summary condition.
Fallback: First, the two-part test (identified as confidential, or reasonably understood to be confidential). As a last resort, written confirmation within not less than 30 days, accepted only where the business confirms it can run the process.
Prohibited / escalate: Oral disclosures excluded entirely; a confirmation window under 30 days. Escalate before accepting any written-confirmation condition, so that the business commits to the process.
Model language: "Confidential Information includes information disclosed orally, visually or through inspection of premises, systems or materials, whether or not it is identified as confidential at the time of disclosure, and that information is protected on the same terms as information disclosed in writing."
Rationale: Much early-stage diligence is oral or happens on site. A confirm-in-writing rule is enforced as written, so every missed confirmation forfeits protection for what was said.
Priority: Medium

## topic: nda.exclusion-prior-possession
Preferred: Excluded only if the Receiving Party can show by written records made at the time that it lawfully had the information, free of any confidentiality obligation, before disclosure.
Fallback: Excluded if the Receiving Party "can document" prior knowledge or possession; then "can demonstrate".
Prohibited / escalate: Bare prior knowledge with no burden on the Receiving Party. Redline first; escalate only if refused.
Model language: "Confidential Information does not include information that the Receiving Party can show, by written records made at the time, it lawfully knew or possessed, free of any confidentiality obligation, before receiving it from the Disclosing Party."
Rationale: The burden of proof belongs with the party claiming the exclusion. The records standard is stricter than the balanced model forms and is an opening position; "can document" is the floor.
Priority: Medium

## topic: nda.exclusion-independent-development
Preferred: Excluded only if independently developed without use of or reference to the Confidential Information, as the Receiving Party can document by written records.
Fallback: Excluded if independently developed without using or referencing the Confidential Information, as the Receiving Party "can demonstrate".
Prohibited / escalate: No "without use" qualifier; a freedom-to-operate sentence without the proviso that the Receiving Party must not breach the agreement. Escalate to decide either stronger option for highly sensitive technical disclosures: (a) a requirement that the developers had no access to the Confidential Information, or (b) deleting the exclusion.
Model language: "Confidential Information does not include information that the Receiving Party can document, by written records, was independently developed by or for the Receiving Party without use of or reference to the Disclosing Party's Confidential Information."
Rationale: Independent derivation is lawful (18 U.S.C. § 1839(6)(B)), so the exclusion is expected; the qualifier and the records requirement prevent disclosed information from being passed off as independent work. A no-access rule is a clean-team term that most recipients refuse, so it is a decision for a senior attorney, not the standard position.
Priority: High

## topic: nda.exclusion-third-party
Preferred: Excluded only if rightfully received from a third party that was free to disclose it without restriction and without breach of an obligation owed to the Disclosing Party.
Fallback: Excluded unless the Receiving Party knew or had reason to know of the third party's breach.
Prohibited / escalate: An exclusion for anything received from any third party, with no condition.
Model language: "Confidential Information does not include information that the Receiving Party can demonstrate it rightfully received from a third party that was free to disclose it without restriction and without breach of any obligation owed to the Disclosing Party."
Rationale: Information that reached the Receiving Party through a leak should stay protected. The Fallback uses "knew or had reason to know" because that is the statutory standard for misappropriation (18 U.S.C. § 1839(5)(B)(ii); 6 Del. C. § 2001(2)); an actual-knowledge clause is weaker than the law that already applies.
Priority: Medium

## topic: nda.one-sided-carveouts
Preferred: No exclusions beyond the standard four (public, prior possession, third-party source, independent development).
Fallback: A narrow carve-out that does not remove a class of the Disclosing Party's information (for example feedback the Disclosing Party volunteers about the Receiving Party's products, provided as is and without a license to the Disclosing Party's Confidential Information).
Prohibited / escalate: A carve-out that removes a class of the Disclosing Party's information (general business information, information "related to" a field, anything retained in memory). Escalate.
Model language: n/a
Rationale: An extra carve-out removes the contractual duty for that class of information and can be used to argue that the Disclosing Party did not take reasonable measures to protect it (18 U.S.C. § 1839(3)(A)). The fix is to delete the carve-out, not to insert a clause.
Priority: High

## topic: nda.purpose-limited-use
Preferred: Use solely for the Purpose; no disclosure except as the agreement permits; protect with at least the care the Receiving Party uses for its own similar information and no less than reasonable care.
Fallback: Use solely for the Purpose; protect with reasonable care.
Prohibited / escalate: No purpose limit; use "for any lawful purpose"; a blank or open-ended Purpose (for example "any business purpose").
Model language: "The Receiving Party shall (a) use the Disclosing Party's Confidential Information solely for the Purpose, (b) not disclose the Disclosing Party's Confidential Information to any third party without the Disclosing Party's prior written approval, except to its Representatives and as required by law, in each case as this Agreement permits, and (c) protect the Disclosing Party's Confidential Information using at least the same protections that the Receiving Party uses for its own similar information, and no less than a reasonable standard of care."
Rationale: The use restriction is the core of an NDA. Use beyond what the owner consented to is misappropriation of a trade secret (18 U.S.C. § 1839(5)(B)), and the Purpose defines that consent, so an open-ended Purpose gives the protection away.
Priority: High

## topic: nda.representatives
Preferred: Disclosure only to Representatives who need to know for the Purpose, have been told the information is confidential, and are bound by written obligations at least as protective (for professional advisors, professional duties suffice); the Receiving Party is responsible for their acts as its own.
Fallback: Representatives bound by confidentiality obligations no less protective; the Receiving Party remains responsible for their compliance.
Prohibited / escalate: No responsibility for Representatives; disclosure to persons other than Representatives without the Disclosing Party's consent.
Model language: "The Receiving Party may disclose the Disclosing Party's Confidential Information only to those of its employees, agents, advisors and contractors ("Representatives") who need to know it for the Purpose, who have been informed that it is confidential and who are bound by written confidentiality obligations at least as protective of the Disclosing Party as those in this Agreement; for professional advisors, their professional duties of confidentiality are sufficient. A provider of a third-party software tool or service is a Representative only if it is bound in that way. The Receiving Party is responsible for the acts and omissions of its Representatives as if they were its own."
Rationale: Representatives are not parties, so the remedy must lie against the party that chose to share. Lawyers and auditors do not sign confidentiality undertakings, so their professional duties stand in. Entering information into a third-party tool is a disclosure to that tool's provider, so the provider counts only when it is bound like any other Representative.
Priority: High

## topic: nda.compelled-disclosure
Preferred: Prompt written notice where legally permitted; reasonable cooperation at the Disclosing Party's expense; disclosure limited to the portion counsel advises is legally required; reasonable efforts to obtain confidential treatment.
Fallback: The balanced clause: reasonable advance notice where legally permitted, reasonable cooperation at the Disclosing Party's expense, and disclosure to the extent required.
Prohibited / escalate: The Receiving Party may disclose on its own judgment with no notice.
If missing: If the compelled-disclosure clause has no obligation to notify the Disclosing Party, it is not acceptable: add the notice obligation from the Example Text.
Model language: "The Receiving Party may disclose the Disclosing Party's Confidential Information to the extent required by law, regulation, a regulatory authority, subpoena or court order, provided that, to the extent legally permitted, the Receiving Party gives the Disclosing Party prompt written notice before the disclosure and reasonably cooperates, at the Disclosing Party's expense, with the Disclosing Party's efforts to obtain a protective order or confidential treatment. The Receiving Party shall disclose only the portion of the Confidential Information that its legal counsel advises is legally required to be disclosed, shall use reasonable efforts to obtain confidential treatment for what is disclosed, and shall continue to treat the information disclosed as Confidential Information for all other purposes. This notice obligation does not apply to a report to, or a communication with, a government agency that is protected by law."
Rationale: A contract cannot stop a party from obeying legal process; the clause gives the Disclosing Party the chance to seek a protective order first and keeps the disclosure narrow. The notice duty must not reach protected reports to government agencies (18 U.S.C. § 1833(b); 17 C.F.R. § 240.21F-17(a)).
Priority: Medium

## topic: nda.reverse-engineering
Preferred: No reverse engineering, decompiling, disassembling or analyzing the composition of technology or materials provided as Confidential Information, and no removal or alteration of proprietary or confidentiality notices.
Fallback: n/a
Prohibited / escalate: Silence where prototypes, samples, hardware, firmware or software are disclosed; an express right to reverse engineer. Escalate if the Receiving Party asks for an express right to reverse engineer.
If missing: If the agreement has no reverse-engineering restriction and the Purpose or the disclosures involve prototypes, samples, hardware, firmware or software, it is not acceptable: add the restriction from the Example Text.
Model language: "The Receiving Party shall not reverse engineer, decompile or disassemble any technology, software, prototype, sample or other material provided as Confidential Information, shall not analyze the composition of any sample or material provided as Confidential Information, and shall not remove or alter any proprietary or confidentiality notice on Confidential Information."
Rationale: Reverse engineering is lawful unless a contract forbids it (18 U.S.C. § 1839(6)(B)). A recipient that lawfully holds a prototype or software and reverse engineers it commits no misappropriation, so silence leaves the Disclosing Party with no claim.
Priority: High

## topic: nda.copying-and-breach-notice
Preferred: Copies only as needed for the Purpose, with notices retained; prompt written notice of actual or suspected unauthorized use or disclosure; reasonable cooperation to recover the information and prevent further misuse.
Fallback: Prompt notice of unauthorized use or disclosure.
Prohibited / escalate: n/a
If missing: If the agreement has no obligation to notify the Disclosing Party of unauthorized use or disclosure, add the clause from the Example Text; do not escalate its absence.
Model language: "The Receiving Party may copy the Disclosing Party's Confidential Information only as needed for the Purpose and shall reproduce on each copy any confidentiality or proprietary notice that appears on the original. The Receiving Party shall notify the Disclosing Party in writing promptly after becoming aware of any actual or suspected unauthorized use or disclosure of the Disclosing Party's Confidential Information, and shall reasonably cooperate with the Disclosing Party to recover the Confidential Information and to prevent any further unauthorized use or disclosure."
Rationale: No law requires a recipient to report a breach of an NDA, so the duty exists only if the contract creates it. Prompt notice lets the Disclosing Party act while relief is still available: the limitation period for a federal trade-secret claim runs from when the misappropriation is or should have been discovered (18 U.S.C. § 1836(d)). The balanced model forms are silent, so the clause is added by redline, not escalated.
Priority: Medium

## topic: nda.data-use-licence-back
Preferred: No use of the Disclosing Party's information, or anything derived from it, other than for the Purpose; expressly including no use to train or improve any machine-learning or artificial-intelligence model, and no input into a third-party tool that trains on or retains it.
Fallback: n/a
Prohibited / escalate: Use of derived, anonymized or aggregated data for general product development, model training or third parties. Escalate any derived-data or aggregated-data license: it belongs in the definitive agreement.
Model language: "The Receiving Party shall not use the Disclosing Party's Confidential Information, or any data or information derived from it, including in anonymized or aggregated form, for any purpose other than the Purpose. Without limiting the previous sentence, the Receiving Party shall not (a) use the Disclosing Party's Confidential Information to train, fine-tune or otherwise create or improve any machine-learning or artificial-intelligence model, or (b) enter the Disclosing Party's Confidential Information into any software tool or system whose provider may use it to create or improve a model or may retain it beyond the session in which it is entered, unless that provider is bound as a Representative under this Agreement. Any output of a tool or system that contains the Disclosing Party's Confidential Information remains the Disclosing Party's Confidential Information."
Rationale: Any use outside the Purpose is already a breach and, for trade secrets, misappropriation (18 U.S.C. § 1839(5)(B)); a derived-data or "improve our products" clause is a license that removes that protection. Information absorbed into a model cannot be returned or destroyed, so the bar on training is stated expressly. A license to improve services has no place in an NDA, which precedes any services.
Priority: High

## topic: nda.no-licence-no-warranty
Preferred: Confidential Information remains the Disclosing Party's property; no license is granted except to use for the Purpose; information is provided as is; the Disclosing Party has no liability for the Receiving Party's use of it.
Fallback: No license except to use for the Purpose; each party keeps its rights; information provided as is.
Prohibited / escalate: An implied license; a warranty of accuracy given by the Disclosing Party; a license to the Receiving Party of improvements based on the Confidential Information.
Model language: "All Confidential Information remains the property of the Disclosing Party. The Disclosing Party retains all of its intellectual property and other rights in its Confidential Information, and its disclosure of Confidential Information to the Receiving Party grants no license under those rights, other than the right to use the Confidential Information for the Purpose as this Agreement permits. All Confidential Information is provided on an "as is" basis, with all faults and without warranties of any kind, including warranties of accuracy, completeness, title, merchantability and fitness for a particular purpose, and the Disclosing Party has no liability arising from the Receiving Party's use of it."
Rationale: Disclosure for an evaluation should create no rights in the Disclosing Party's information and no liability for its content.
Priority: Low

## topic: nda.return-destruction
Preferred: Return or destroy promptly, and within 30 days, after written request, including notes and analyses that contain the information; written certification signed by an authorized representative, without a further request; only backup copies and legally required copies may be kept, still subject to the agreement.
Fallback: The balanced clause: return or destroy promptly on request; written confirmation on request; copies kept under standard backup or record-retention policies or as required by law stay subject to the agreement.
Prohibited / escalate: No obligation to return or destroy; no deadline and no "promptly".
If missing: If the agreement has no obligation to return or destroy Confidential Information, it is not acceptable: add the obligation from the Example Text.
Model language: "On expiration or termination of this Agreement, the Receiving Party shall cease using the Disclosing Party's Confidential Information. Promptly, and in any event within 30 days, after the Disclosing Party's written request, the Receiving Party shall destroy or return to the Disclosing Party all of the Disclosing Party's Confidential Information, including all notes, analyses and other materials that contain it, and shall deliver to the Disclosing Party a written certificate, signed by an authorized representative of the Receiving Party, that it has done so. The Receiving Party may retain only copies held in its standard backup systems and copies that it is required by law to keep, and this Agreement continues to apply to those copies for as long as they are retained, even after this Agreement expires or is terminated."
Rationale: The Disclosing Party should be able to recall its information once discussions end, with proof that it was done. Retained copies must stay under the agreement without time limit, or retention undermines the reasonable measures a trade secret requires (18 U.S.C. § 1839(3)(A)).
Priority: Medium

## topic: nda.residuals
Preferred: No residuals clause.
Fallback: n/a
Prohibited / escalate: Any residuals clause. Escalate. If a senior attorney decides to accept one, the minimum limits are: unaided memory of individuals who had authorized access; no intentional memorization; no reference to documents or systems (an artificial-intelligence system is not memory); trade secrets, source code and personal data excluded; a right to use only, with no right to disclose; no license under patents or copyrights.
Model language: n/a
Rationale: A residuals clause is consent to use whatever stays in memory, and use with consent is not misappropriation (18 U.S.C. § 1839(5)(B)), so the clause works as a defense that can swallow the protection and can be used to argue that memorable information was not protected by reasonable measures. The fix is deletion.
Priority: High

## topic: nda.term
Preferred: A 1- to 2-year term for disclosures; obligations continue for 3 years after the agreement expires or is terminated; trade secrets are protected for as long as they remain trade secrets.
Fallback: 2 years, with trade secrets protected for as long as they qualify.
Prohibited / escalate: Obligations end with the agreement; obligations lasting under 2 years; trade secrets lose protection at a fixed date. Escalate any clause that ends trade-secret protection at a fixed date.
Model language: "This Agreement begins on the Effective Date and expires 2 years after the Effective Date, and either party may terminate it earlier by written notice to the other party. The Receiving Party's obligations with respect to Confidential Information disclosed before expiration or termination continue for 3 years after this Agreement expires or is terminated, except that they continue (a) for any Confidential Information that is a trade secret, for as long as it remains a trade secret under applicable law, and (b) for any Confidential Information retained after that period as this Agreement permits, for as long as it is retained."
Rationale: A longer tail suits a one-way disclosure, and 3 years is within market practice. The open-ended period for trade secrets matters most: letting the obligation lapse can be used as evidence that the owner stopped taking reasonable measures to keep the information secret (18 U.S.C. § 1839(3)(A)).
Priority: High

## topic: nda.non-solicit
Preferred: No non-solicit, no-hire or non-compete in an NDA.
Fallback: Non-solicit by the Receiving Party of the Disclosing Party's employees it met through the discussions, 12 months, with exceptions for general advertising and for employees who approach unprompted.
Prohibited / escalate: Any non-compete, whichever party it binds; any restriction on the Disclosing Party's own hiring. Also escalate any non-solicit where either party or the affected employees are in California.
Model language: n/a
Rationale: Restrictive covenants belong in the definitive agreement. An agreement between businesses not to recruit, solicit or hire each other's workers, or not to compete, carries antitrust exposure for both parties unless it is narrow and reasonably necessary to a broader collaboration, and state law on restraints of trade varies, with California the strictest. The fix is deletion.
Priority: High

## topic: nda.remedies
Preferred: Breach would cause irreparable harm; the Disclosing Party is entitled to seek injunctive and other equitable relief without proving actual damages and, to the extent permitted by law, without posting a bond, in addition to other remedies.
Fallback: The balanced clause: breach may cause irreparable harm, and the Disclosing Party is entitled to seek equitable relief, including an injunction, in addition to its other remedies.
Prohibited / escalate: Waiver of equitable relief; a liability cap or consequential-damages exclusion that applies to confidentiality breaches. Escalate any cap on confidentiality liability.
If missing: If the agreement does not address equitable relief for a breach of confidentiality, add the clause from the Example Text.
Model language: "The Receiving Party acknowledges that a breach of this Agreement would cause the Disclosing Party irreparable harm for which monetary damages are an insufficient remedy. Upon a breach or threatened breach of this Agreement, the Disclosing Party is entitled to seek injunctive and other equitable relief, without proving actual damages and, to the extent permitted by law, without posting a bond or other security, in addition to its other remedies."
Rationale: Speed matters once information is out, and a damages cap would make breach cheap. The acknowledgement of irreparable harm carries the most weight in Delaware state courts and less in federal courts, and the court decides whether security is required, so the clause supports a request for an injunction but does not guarantee one. Remedies under trade-secret law exist independently of the clause (18 U.S.C. § 1836(b)(3); 6 Del. C. § 2007(b)(1)).
Priority: High

## topic: nda.whistleblower-dtsa
Preferred: Nothing in the NDA prevents any person from reporting possible violations of law to, or communicating with, a government agency, and no notice to or consent of the other party is needed for that; where an individual is a party or signs in a personal capacity, include the 18 U.S.C. § 1833(b) immunity notice.
Fallback: n/a
Prohibited / escalate: Language that restricts reporting to regulators, or requires notice or consent before such a report. Escalate any restriction on communications with regulators.
If missing: If the agreement has no statement preserving reports to government agencies, add the first sentence of the Example Text. If an individual is a party to the agreement or signs it in a personal capacity (typically a contractor or consultant) and the agreement gives no notice of the immunity under 18 U.S.C. § 1833(b), add the whole Example Text.
Model language: "Nothing in this Agreement prohibits or restricts any person from reporting possible violations of law to, or communicating with, any government agency or regulatory authority, and no person is required to give notice to, or obtain the consent of, either party before doing so, including under the compelled-disclosure provisions of this Agreement. Each individual who is a party to this Agreement or who signs it in a personal capacity is notified, as provided in 18 U.S.C. § 1833(b), that an individual shall not be held criminally or civilly liable under any federal or state trade secret law for the disclosure of a trade secret that (a) is made (i) in confidence to a federal, state or local government official, either directly or indirectly, or to an attorney, and (ii) solely for the purpose of reporting or investigating a suspected violation of law, or (b) is made in a complaint or other document filed in a lawsuit or other proceeding, if such filing is made under seal. An individual who files a lawsuit for retaliation by an employer for reporting a suspected violation of law may disclose the trade secret to the attorney of the individual and use the trade secret information in the court proceeding, if the individual (a) files any document containing the trade secret under seal and (b) does not disclose the trade secret, except pursuant to court order."
Rationale: The notice protects the Disclosing Party's own remedies: a party that omits it cannot recover exemplary damages or attorney fees from an individual employee, contractor or consultant (18 U.S.C. § 1833(b)(3)). It is not required between two companies, and the immunity exists whether or not the contract mentions it (18 U.S.C. § 1833(b)(1)). No person may enforce a confidentiality agreement to impede an individual from communicating with the Securities and Exchange Commission (17 C.F.R. § 240.21F-17(a)), so every NDA carries the reporting sentence. Treat this topic as High priority when an individual is bound.
Priority: Medium

## topic: nda.trade-secret-preservation
Preferred: Nothing in the NDA limits the Disclosing Party's rights and remedies for trade secrets under applicable law, and trade-secret obligations outlast the fixed term.
Fallback: n/a
Prohibited / escalate: Language disclaiming duties implied by law; trade-secret protection ending at a fixed date. Escalate either.
If missing: If the agreement does not preserve trade-secret rights and remedies under applicable law, it is not acceptable: add the clause from the Example Text. Correct a marking-only definition or a fixed end date for trade secrets under the definition and term topics; this clause does not cure them.
Model language: "Nothing in this Agreement limits the Disclosing Party's rights or remedies under applicable trade secret law. The Receiving Party's obligations under this Agreement are in addition to, and do not replace, its duties under that law, and its obligations with respect to trade secrets continue for the period stated in the term provisions of this Agreement."
Rationale: Statutory and contractual remedies coexist (6 Del. C. § 2007(b)(1)), but an NDA's own terms can cap what the law would otherwise protect, which undermines the reasonable measures a trade secret requires (18 U.S.C. § 1839(3)(A)). The duration of trade-secret obligations is stated once, in the term clause, so the two clauses cannot conflict.
Priority: High

## topic: nda.assignment
Preferred: No assignment by either party without consent, except to a successor of the business; and the Disclosing Party may require return or destruction on notice of the Receiving Party's assignment or change of control.
Fallback: The balanced clause: no assignment without consent, except in connection with a merger, acquisition or transfer of all or substantially all of the business or assets.
Prohibited / escalate: Free assignment by the Receiving Party. Escalate to decide the stronger option, a one-sided clause barring the Receiving Party's assignment by operation of law and on a change of control, for use where the Receiving Party is a likely acquisition target of a competitor; such a clause must name change of control and operation of law expressly.
If missing: If the agreement has no assignment clause, add the restriction from the Example Text.
Model language: "Neither party may assign this Agreement without the prior written consent of the other party, except that either party may assign this Agreement without consent in connection with a merger, reorganization, acquisition or other transfer of all or substantially all of its business, assets or voting securities. Any other attempted assignment is void. This Agreement binds and benefits each party's permitted successors and assigns. The Receiving Party shall notify the Disclosing Party promptly of any assignment of this Agreement by the Receiving Party or any change of control of the Receiving Party, and the Disclosing Party may then, by written notice, require the Receiving Party to return or destroy the Disclosing Party's Confidential Information as this Agreement provides."
Rationale: The Disclosing Party chose whom to trust with its information. Contract rights are generally assignable unless the contract says otherwise, so silence means free assignment; the right to recall the information when the Receiving Party changes hands is the practical protection, and it does not depend on blocking the transaction.
Priority: Medium

## topic: nda.governing-law-venue
Preferred: Delaware law (or the law of the Disclosing Party's home state); exclusive jurisdiction of the state and federal courts there; the Disclosing Party may seek equitable relief in any court of competent jurisdiction.
Fallback: The other party's home state, keeping the exception for equitable relief.
Prohibited / escalate: Exclusive venue in the Receiving Party's home jurisdiction, or in a place neither party is in, with no exception for equitable relief.
If missing: If the agreement names no governing law, add the clause from the Example Text; where neither party has a Delaware connection, name the Disclosing Party's home state in place of Delaware.
Model language: "This Agreement is governed by the laws of the State of Delaware, without regard to its conflict-of-laws rules. The state and federal courts located in the State of Delaware have exclusive jurisdiction and venue over any dispute arising out of or relating to this Agreement, and each party submits to the jurisdiction of those courts, except that the Disclosing Party may seek equitable relief or enforcement of a judgment in any court of competent jurisdiction."
Rationale: The Disclosing Party may need to stop a misuse wherever it happens, so the exception for equitable relief is kept in every position. Delaware's statute makes a choice of Delaware law conclusive when the parties submit to Delaware jurisdiction, but it does not apply to a contract involving less than $100,000 (6 Del. C. § 2708), so the Disclosing Party's home state is the safer choice where neither party has a Delaware connection.
Priority: Medium

## topic: nda.confidentiality-of-agreement
Preferred: The existence and terms of the NDA and the discussions are the Disclosing Party's Confidential Information.
Fallback: Mutual treatment: the existence and status of the discussions and the terms of the NDA are Confidential Information of both parties.
Prohibited / escalate: n/a
Model language: "The existence and status of the parties' discussions about the Purpose and the terms of this Agreement are the Disclosing Party's Confidential Information."
Rationale: Protects deal confidentiality. The compelled-disclosure and government-reporting provisions apply to this information as they do to any other Confidential Information.
Priority: Low

## topic: nda.housekeeping
Preferred: Effective date, legal names, notice details and signatory authority confirmed.
Fallback: n/a
Prohibited / escalate: Prior signature artifacts or another deal's names left in the document.
Model language: n/a
Rationale: Business confirmations: comment, do not edit. Also comment where (a) an entire-agreement clause would replace an earlier NDA between the same parties, including one with longer protection, (b) disclosures were made before the effective date and the definition does not cover them, or (c) an individual signs in a personal capacity, which brings in the immunity notice under the whistleblower topic.
Priority: Low
