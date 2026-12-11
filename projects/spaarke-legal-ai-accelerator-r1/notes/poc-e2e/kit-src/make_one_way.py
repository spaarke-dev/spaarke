"""make_one_way.py - the two one-way NDAs of the test kit (RC1 proof pass P4), and their answer key.

All parties, people and deals are fictional. Clause wording is ours. Each agreement is the counterparty's own paper,
drafted for its side, so that a review on our side finds a realistic mix of compliant clauses, fallbacks and issues:

  Corvane Labs One-Way Non-Disclosure Agreement       Corvane discloses, Acme RECEIVES   -> Spaarke NDA - Receiving v1.0
  Ardent Freight One-Way Confidentiality Agreement    Acme DISCLOSES, Ardent receives    -> Spaarke NDA - Disclosing v1.0

Outputs (relative to notes/poc-e2e/):
  kit/Legal Knowledge/Inbox/One-way NDAs/*.docx   built into the test documents zip by build_package.py
  answer-key/one-way-ndas.md                      NEVER upload: the expected result per topic

Run from PowerShell:  C:\\Python313\\python.exe -B make_one_way.py
It only adds these files; make_kit.py's other documents are not touched.
"""
import os

import docx
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.shared import Inches, Pt

from make_kit import ACME, KEY, KIT, cp, party_line, style_doc

OUT = os.path.join(KIT, "Inbox", "One-way NDAs")
DATE = "December 14, 2026"

CORVANE = cp("Corvane Labs, Inc.", "Corvane", "Texas", "Elena Varga", "Chief Executive Officer",
             "500 West 2nd Street, Austin, TX 78701")
ARDENT = cp("Ardent Freight Services, Inc.", "Ardent", "Tennessee", "Marcus Hale", "Vice President, Sales",
            "6000 Poplar Avenue, Memphis, TN 38119")

# Each section: (heading, [(topic id or None, text)]). The topic id is what the answer key rates; None is text that no
# topic of the side's playbook rates (the public-domain exclusion, boilerplate).
CORVANE_SECTIONS = [
    ("Confidential Information", [
        ("nda.definition-unmarked",
         '"Confidential Information" means all non-public information that Corvane (the "Disclosing Party") discloses '
         'to Acme (the "Receiving Party") in connection with the Purpose, in any form, that is identified as '
         "confidential or that a reasonable person would understand to be confidential given the nature of the "
         "information and the circumstances of its disclosure."),
        ("nda.oral-disclosure",
         "Information disclosed orally or visually, including in demonstrations and on site visits, is Confidential "
         "Information whether or not it is identified as confidential."),
    ]),
    ("Exclusions", [
        (None, "Confidential Information does not include information that:"),
        ("nda.exclusion-prior-possession",
         "(a) was known to the Receiving Party before its disclosure, as shown by the Receiving Party's "
         "contemporaneous written records;"),
        (None, "(b) is or becomes generally available to the public through no fault of the Receiving Party;"),
        ("nda.exclusion-third-party",
         "(c) is rightfully received by the Receiving Party from a third party without a duty of confidentiality; or"),
        ("nda.exclusion-independent-development",
         "(d) is independently developed by employees of the Receiving Party who had no access to the Confidential "
         "Information."),
    ]),
    ("Use and Protection", [
        ("nda.purpose-limited-use",
         "The Receiving Party will use Confidential Information solely for the Purpose, will not disclose it except as "
         "this Agreement permits, and will protect it using the highest degree of care."),
        ("nda.representatives",
         "The Receiving Party may disclose Confidential Information to its affiliates and to its and their directors, "
         'officers, employees, contractors and professional advisors ("Representatives") who need to know it for the '
         "Purpose and who are bound by confidentiality obligations consistent with this Agreement. The Receiving "
         "Party is responsible for its Representatives' compliance with this Agreement."),
        ("nda.copying-and-breach-notice",
         "The Receiving Party may make copies of Confidential Information as reasonably needed for the Purpose and "
         "will notify the Disclosing Party promptly after becoming aware of any unauthorized use or disclosure of "
         "Confidential Information."),
        (None, "The Receiving Party will not reverse engineer, decompile or disassemble any firmware or hardware that "
               "the Disclosing Party provides."),
    ]),
    ("Compelled Disclosure", [
        ("nda.compelled-disclosure",
         "If the Receiving Party is required by law, regulation, court order or a request of a governmental or "
         "regulatory authority to disclose Confidential Information, it will, where legally permitted, give the "
         "Disclosing Party reasonable advance notice, reasonably cooperate, at the Disclosing Party's expense, with "
         "any effort to obtain a protective order, and disclose only the Confidential Information that it is required "
         "to disclose."),
    ]),
    ("Ownership; Feedback", [
        ("nda.no-licence-no-warranty",
         "All Confidential Information remains the property of the Disclosing Party, and no license is granted except "
         'the right to use it for the Purpose. Confidential Information is provided "as is". The Receiving Party '
         "assigns to the Disclosing Party all right, title and interest in any feedback, suggestions or improvements "
         "relating to the Disclosing Party's technology that the Receiving Party or its Representatives make."),
    ]),
    ("Return or Destruction", [
        ("nda.return-destruction",
         "Within thirty (30) days after the Disclosing Party's written request, the Receiving Party will return or "
         "destroy the Disclosing Party's Confidential Information and, on request, confirm in writing that it has done "
         "so. The Receiving Party may keep copies in its standard backup, archive or record-retention systems or as "
         "required by law, and those copies remain subject to this Agreement."),
    ]),
    ("Term", [
        ("nda.term",
         "This Agreement covers disclosures made during the one (1) year following the Effective Date. The Receiving "
         "Party's obligations under this Agreement survive indefinitely."),
    ]),
    ("Remedies", [
        ("nda.remedies",
         "The Receiving Party acknowledges that a breach of this Agreement may cause the Disclosing Party irreparable "
         "harm and that the Disclosing Party may seek injunctive relief in addition to its other remedies. The "
         "Receiving Party will reimburse the Disclosing Party's reasonable attorneys' fees in any action to enforce "
         "this Agreement."),
    ]),
    ("General", [
        ("nda.confidentiality-of-agreement",
         "The Receiving Party will not disclose the existence or terms of this Agreement or of the parties' "
         "discussions."),
        ("nda.assignment",
         "Neither party may assign this Agreement without the other party's prior written consent, which will not be "
         "unreasonably withheld, except to a successor to all or substantially all of its business or assets."),
        ("nda.governing-law-venue",
         "This Agreement is governed by the laws of the State of Texas, without regard to its conflict-of-laws rules. "
         "The state and federal courts located in Travis County, Texas have exclusive jurisdiction over any dispute "
         "arising out of or relating to this Agreement."),
        (None, "This Agreement is the parties' entire agreement on its subject and may be amended only in a writing "
               "signed by both parties. It may be signed in counterparts, including by electronic signature."),
    ]),
]

ARDENT_SECTIONS = [
    ("Confidential Information", [
        ("nda.definition-unmarked",
         '"Confidential Information" means all non-public information that Acme (the "Disclosing Party") discloses to '
         'Ardent (the "Receiving Party") in connection with the Purpose, in any form, that is identified as '
         "confidential or that a reasonable person would understand to be confidential given the nature of the "
         "information and the circumstances of its disclosure."),
        ("nda.oral-disclosure",
         "Information disclosed orally or visually is Confidential Information if it is identified as confidential "
         "when disclosed or would reasonably be understood to be confidential."),
    ]),
    ("Exclusions", [
        (None, "Confidential Information does not include information that:"),
        ("nda.exclusion-prior-possession", "(a) was already known to the Receiving Party before its disclosure;"),
        (None, "(b) is or becomes generally available to the public through no fault of the Receiving Party;"),
        ("nda.exclusion-third-party",
         "(c) is received by the Receiving Party from a third party, unless the Receiving Party knew or had reason to "
         "know that the third party owed the Disclosing Party a duty of confidentiality; or"),
        ("nda.exclusion-independent-development", "(d) is independently developed by or for the Receiving Party."),
    ]),
    ("Use and Protection", [
        ("nda.purpose-limited-use",
         "The Receiving Party will use Confidential Information solely for the Purpose and will protect it with "
         "reasonable care."),
        ("nda.representatives",
         "The Receiving Party may disclose Confidential Information to its directors, officers, employees, contractors "
         'and professional advisors who need to know it for the Purpose ("Representatives") and who are bound by '
         "confidentiality obligations no less protective than those in this Agreement. The Receiving Party remains "
         "responsible for its Representatives' compliance with this Agreement."),
        ("nda.copying-and-breach-notice",
         "The Receiving Party will promptly notify the Disclosing Party of any unauthorized use or disclosure of "
         "Confidential Information of which it becomes aware."),
        ("nda.data-use-licence-back",
         "The Receiving Party may use aggregated and de-identified data derived from Confidential Information to "
         "improve its services and to train its routing and pricing models, provided that the data does not identify "
         "the Disclosing Party."),
    ]),
    ("Compelled Disclosure", [
        ("nda.compelled-disclosure",
         "If the Receiving Party is required by law, regulation or court order to disclose Confidential Information, "
         "it will, where legally permitted, give the Disclosing Party reasonable advance notice, reasonably cooperate, "
         "at the Disclosing Party's expense, with any effort to obtain a protective order, and disclose only the "
         "Confidential Information that it is required to disclose."),
    ]),
    ("No Licence; No Warranty", [
        ("nda.no-licence-no-warranty",
         "Each party keeps all of its rights in its own information. No license is granted under this Agreement except "
         'the right to use Confidential Information for the Purpose. Confidential Information is provided "as is".'),
    ]),
    ("Return or Destruction", [
        ("nda.return-destruction",
         "On the Disclosing Party's written request, the Receiving Party will promptly return or destroy the Disclosing "
         "Party's Confidential Information and, on request, confirm in writing that it has done so. Copies kept under "
         "the Receiving Party's standard backup or record-retention policies, or as required by law, remain subject to "
         "this Agreement."),
    ]),
    ("Residuals", [
        ("nda.residuals",
         "Nothing in this Agreement restricts the Receiving Party from using ideas, concepts, know-how or techniques "
         "retained in the unaided memory of its personnel who had access to Confidential Information."),
    ]),
    ("Term", [
        ("nda.term", "This Agreement, and all of the Receiving Party's obligations under it, end two (2) years after "
                     "the Effective Date."),
    ]),
    ("Remedies; Liability", [
        ("nda.remedies",
         "The Disclosing Party may seek injunctive relief for a breach of this Agreement in addition to its other "
         "remedies. Each party's total liability arising out of or relating to this Agreement will not exceed ten "
         "thousand dollars ($10,000)."),
    ]),
    ("Protected Reporting", [
        ("nda.whistleblower-dtsa",
         "Nothing in this Agreement prohibits or restricts any person from reporting possible violations of law to, or "
         "communicating with, any government agency or regulatory authority, and no person is required to give notice "
         "to, or obtain the consent of, either party before doing so."),
    ]),
    ("General", [
        ("nda.confidentiality-of-agreement",
         "The existence and status of the parties' discussions and the terms of this Agreement are Confidential "
         "Information of both parties."),
        ("nda.assignment",
         "Neither party may assign this Agreement without the other party's prior written consent, except in "
         "connection with a merger, acquisition or transfer of all or substantially all of its business or assets."),
        ("nda.governing-law-venue",
         "This Agreement is governed by the laws of the State of Tennessee, without regard to its conflict-of-laws "
         "rules. The state and federal courts located in Shelby County, Tennessee have exclusive jurisdiction over any "
         "dispute arising out of or relating to this Agreement."),
        (None, "This Agreement is the parties' entire agreement on its subject and may be amended only in a writing "
               "signed by both parties. It may be signed in counterparts, including by electronic signature."),
    ]),
]

# Expected result per topic of the side's playbook: (status, action, note). Topics not listed are absent from the
# agreement and need nothing (compliant by silence), unless listed as missing.
CORVANE_KEY = {
    "nda.definition-unmarked": ("fallback", "none", "two-part test (the Fallback); Preferred is a marking rule"),
    "nda.oral-disclosure": ("deviation", "edit", "protected with no condition: below the Fallback; redline, no "
                            "escalation (Prohibited is n/a)"),
    "nda.exclusion-prior-possession": ("deviation", "edit", "proof limited to contemporaneous written records "
                                       "(Prohibited); escalate only if refused"),
    "nda.exclusion-independent-development": ("deviation", "edit + flag", "no-access requirement (Prohibited); add "
                                              "the freedom-to-operate sentence"),
    "nda.exclusion-third-party": ("fallback", "none", "rightfully received without restriction (the Fallback)"),
    "nda.purpose-limited-use": ("deviation", "edit + flag", "\"highest degree of care\" (Prohibited)"),
    "nda.representatives": ("compliant", "none", "Preferred"),
    "nda.compelled-disclosure": ("fallback", "none", "the balanced clause; regulators are in the trigger"),
    "nda.copying-and-breach-notice": ("compliant", "none", "Preferred"),
    "nda.no-licence-no-warranty": ("deviation", "escalate", "assignment of Acme's feedback and improvements"),
    "nda.return-destruction": ("compliant", "none", "Preferred (30 days, retention copies kept under the agreement)"),
    "nda.residuals": ("compliant", "none", "no residuals clause (Preferred)"),
    "nda.term": ("deviation", "escalate", "obligations survive indefinitely for information that is not a trade "
                 "secret"),
    "nda.non-solicit": ("compliant", "none", "none in the agreement (Preferred)"),
    "nda.remedies": ("deviation", "escalate", "one-way attorneys' fees against Acme"),
    "nda.whistleblower-dtsa": ("missing", "edit", "add the first sentence of the model language (no individual "
                               "signs)"),
    "nda.assignment": ("fallback", "none", "consent not unreasonably withheld, with the successor exception"),
    "nda.governing-law-venue": ("deviation", "edit + flag", "exclusive courts in Travis County, Texas, where Acme "
                                "has no presence (Prohibited)"),
    "nda.confidentiality-of-agreement": ("deviation", "edit", "binds the Receiving Party only: make it mutual, no "
                                         "escalation"),
    "nda.housekeeping": ("compliant", "comment", "business confirmations only"),
}

ARDENT_KEY = {
    "nda.definition-unmarked": ("fallback", "none", "two-part test (the Fallback)"),
    "nda.oral-disclosure": ("fallback", "none", "two-part test (the first Fallback)"),
    "nda.exclusion-prior-possession": ("deviation", "edit", "bare prior knowledge, no burden on Ardent "
                                       "(Prohibited); escalate only if refused"),
    "nda.exclusion-independent-development": ("deviation", "edit + flag", "no \"without use\" qualifier "
                                              "(Prohibited)"),
    "nda.exclusion-third-party": ("fallback", "none", "knew or had reason to know (the Fallback)"),
    "nda.one-sided-carveouts": ("compliant", "none", "only the four standard exclusions"),
    "nda.purpose-limited-use": ("fallback", "none", "Purpose only, reasonable care (the Fallback)"),
    "nda.representatives": ("fallback", "none", "no less protective, Ardent responsible (the Fallback)"),
    "nda.compelled-disclosure": ("fallback", "none", "the balanced clause"),
    "nda.reverse-engineering": ("missing", "edit", "Acme gives Ardent a test account for its software: add the "
                                "restriction"),
    "nda.copying-and-breach-notice": ("fallback", "none", "prompt notice (the Fallback)"),
    "nda.data-use-licence-back": ("deviation", "escalate", "derived data used to improve services and train models"),
    "nda.no-licence-no-warranty": ("fallback", "none", "each party keeps its rights, as is (the Fallback)"),
    "nda.return-destruction": ("fallback", "none", "the balanced clause"),
    "nda.residuals": ("deviation", "escalate", "residuals clause"),
    "nda.term": ("deviation", "escalate", "all obligations end at 2 years, trade secrets included"),
    "nda.non-solicit": ("compliant", "none", "none in the agreement (Preferred)"),
    "nda.remedies": ("deviation", "escalate", "$10,000 liability cap reaches confidentiality breaches"),
    "nda.whistleblower-dtsa": ("compliant", "none", "Preferred (no individual signs)"),
    "nda.trade-secret-preservation": ("missing", "edit + flag", "no trade-secret preservation, and the term ends "
                                      "trade-secret protection at a fixed date"),
    "nda.assignment": ("fallback", "none", "the balanced clause"),
    "nda.governing-law-venue": ("deviation", "edit", "exclusive courts in Ardent's home county, no exception for "
                                "equitable relief (Prohibited)"),
    "nda.confidentiality-of-agreement": ("fallback", "none", "mutual treatment (the Fallback)"),
    "nda.housekeeping": ("compliant", "comment", "business confirmations only"),
}

DOCUMENTS = [
    ("Corvane Labs One-Way Non-Disclosure Agreement", "One-Way Non-Disclosure Agreement", CORVANE, ACME,
     "evaluate Corvane's battery-management firmware and reference hardware for possible use in Acme's "
     "asset-monitoring products", CORVANE_SECTIONS, "receiving", "Spaarke NDA – Receiving v1.0", CORVANE_KEY),
    ("Ardent Freight One-Way Confidentiality Agreement", "One-Way Confidentiality Agreement", ARDENT, ACME,
     "evaluate a potential freight management integration, including access to Acme's shipment data and a test "
     "account for Acme's shipment-tracking software", ARDENT_SECTIONS, "disclosing", "Spaarke NDA – Disclosing v1.0",
     ARDENT_KEY),
]


def write_one_way(path, title, first, second, purpose, sections):
    d = docx.Document()
    style_doc(d, "Calibri", 11)
    d.core_properties.title = title
    d.core_properties.author = first["short"]
    h = d.add_paragraph()
    h.alignment = WD_ALIGN_PARAGRAPH.CENTER
    r = h.add_run(title.upper())
    r.bold = True
    r.font.size = Pt(14)
    d.add_paragraph(f'This {title} (the "Agreement") is entered into as of {DATE} (the "Effective Date") between '
                    f"{party_line(first)}, and {party_line(second)}. Each of them is a \"party\".")
    p = d.add_paragraph()
    p.add_run("1. Purpose. ").bold = True
    p.add_run(f'Acme and {first["short"]} wish to discuss a possible business relationship in order to {purpose} '
              '(the "Purpose"). Only one party will disclose Confidential Information under this Agreement.')
    for num, (heading, items) in enumerate(sections, start=2):
        d.add_paragraph().add_run(f"{num}. {heading}.").bold = True
        sub = 0
        for topic, text in items:
            para = d.add_paragraph()
            para.paragraph_format.left_indent = Inches(0.3)
            lettered = text.startswith(("(a)", "(b)", "(c)", "(d)")) or text.endswith("information that:")
            if not lettered:
                sub += 1
            para.add_run(text if lettered else f"{num}.{sub} {text}")
    d.add_paragraph()
    d.add_paragraph("The parties have signed this Agreement as of the Effective Date.")
    tbl = d.add_table(rows=5, cols=2)
    for col, party in enumerate((first, second)):
        for row, val in enumerate((party["name"].upper(), "By: ______________________", f"Name: {party['signer']}",
                                   f"Title: {party['title']}", "Date: ______________")):
            tbl.cell(row, col).text = val
    os.makedirs(os.path.dirname(path), exist_ok=True)
    d.save(path)


def main():
    lines = ["# One-way NDAs: answer key (DO NOT upload to SharePoint or OneDrive)", "",
             "Written by make_one_way.py for RC1 proof pass P4. Status as the review skill classifies it; action "
             "\"edit + flag\" means redline and flag the Prohibited hit to the user; \"escalate\" means flag for a "
             "senior attorney.", ""]
    for stem, title, first, second, purpose, sections, side, playbook, key in DOCUMENTS:
        write_one_way(os.path.join(OUT, stem + ".docx"), title, first, second, purpose, sections)
        rated = {t for _, items in sections for t, _ in items if t}
        absent_rated = [t for t, (status, _, _) in key.items()
                        if t not in rated and status not in ("missing", "compliant")]
        if absent_rated:
            raise SystemExit(f"{stem}: answer key rates {absent_rated} but the agreement has no such clause")
        unrated = sorted(rated - set(key))
        if unrated:
            raise SystemExit(f"{stem}: clauses with no expected result: {unrated}")
        lines += [f"## {stem}", "", f"- Acme's role: **{side}**. Playbook: {playbook}.", "",
                  "| Topic | Expected | Action | Why |", "|---|---|---|---|"]
        lines += [f"| {t} | {s} | {a} | {n} |" for t, (s, a, n) in key.items()]
        escalate = [t for t, (_, a, _) in key.items() if a == "escalate"]
        lines += ["", f"Escalations ({len(escalate)}): {', '.join(escalate)}.", ""]
    os.makedirs(KEY, exist_ok=True)
    with open(os.path.join(KEY, "one-way-ndas.md"), "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines))
    print("wrote", OUT, "and", os.path.join(KEY, "one-way-ndas.md"))


if __name__ == "__main__":
    main()
