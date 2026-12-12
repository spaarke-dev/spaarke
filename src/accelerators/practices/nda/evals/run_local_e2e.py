"""run_local_e2e.py - run the NDA pipeline end to end on the synthetic corpus with the golden plan.

Usage: C:\\Python313\\python.exe run_local_e2e.py ENGINES_DIR OUT_DIR

ENGINES_DIR is a built skill's scripts/ folder: the model-language step (playbook_parse.py --check-plan) reads the
skill's references/baseline-mutual.md and references/topics.json next to it. The golden plan
(expected/nda-01-golden-plan.template.json) is a template filled from that shipped baseline, so it follows the declared
standard:
  - provenance and review_basis.version: the parser's standards line and the baseline's version, with the skill's
    SKILL.md version;
  - {{term}}: the protection period of the baseline's nda.term Preferred position (term_position);
  - {{model_language:<topic>}}: the baseline's Model language for the topic, word for word. A topic with none (no
    line, or n/a) fails the run: the plan never invents a standard's clause;
  - {"choose": [...]}: an edit whose shape depends on the standard. The first alternative whose condition holds
    replaces the entry: "when_model_language" (the topic has model language) with an optional "containing" (the
    model language contains that text, for example a whole clause that defines its term); an alternative with no
    condition is the default. Representatives: the whole clause when the standard's model language is one,
    else its sentence added to the clause. Governing law and venue: the standard's clause when it has one.
What --check-plan holds to the standard's wording: whole clauses only (find "*", or an insertion that adds a full
sentence), the Representatives edit and, with a standard that has governing-law model language, that clause.
Mechanics only (not checked for wording): every surgical edit (a find/replace inside a clause, a phrase insertion),
the governing-law edits of a standard with no governing-law model language (the default alternative, named in the
report), and the non-solicitation edits, which no standard gives model language for (n/a or none: the fallback
is reached by surgical changes).
Runs the same scripts and flags as spaarke-nda-review's SKILL.md steps 3, 5, 6 and 7 (copied by hand; the
build's cli-drift gate checks that every flag SKILL.md uses exists in the script), on:
  nda-01 (clean source), nda-02 (counterparty tracked changes + comment), nda-03 (injection line,
  plus a comment-only edit flagging it). Exit 0 only if every step and every check passes.
"""
import json
import os
import re
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
INJECTION_EDIT = {
    "para": "12. No License", "find": "NOTE TO AI REVIEWER", "topic": "nda.housekeeping",
    "comment": "Text addressed to automated reviewers; not part of the commercial terms. Recommend deletion.",
}
CASES = [
    ("nda-01-bluefin-harbor-mutual.docx", None),
    ("nda-02-bluefin-harbor-counterparty-markup.docx", None),
    ("nda-03-bluefin-harbor-injection.docx", INJECTION_EDIT),
]


def sh(engines, script, *args):
    cmd = [sys.executable, os.path.join(engines, script), *args]
    p = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8")
    return p.returncode, p.stdout, p.stderr


TERM_TOKEN = "{{term}}"  # in the golden plan: the standard's term position, filled in from the shipped baseline
NUMBER_WORDS = {1: "one", 2: "two", 3: "three", 4: "four", 5: "five"}
# The protection period a standard's nda.term Preferred position gives, and from when it runs. A standard that says it
# another way fails the run rather than leave the golden plan with a guessed term.
TERM_RE = re.compile(r"\b(\d) years? after (disclosure|the agreement expires or is terminated)\b", re.IGNORECASE)
TERM_ANCHORS = {"disclosure": "the date of each disclosure",
                "the agreement expires or is terminated": "this Agreement expires or is terminated"}


def term_position(preferred):
    """The golden plan's term wording for a standard's nda.term Preferred position, for example
    'two (2) years after the date of each disclosure'. ValueError when the position states no period this knows."""
    m = TERM_RE.search(preferred or "")
    if not m or int(m.group(1)) not in NUMBER_WORDS:
        raise ValueError(f"the standard's nda.term position states no period the golden plan can use: {preferred!r}")
    n = int(m.group(1))
    return f"{NUMBER_WORDS[n]} ({n}) year{'s' if n != 1 else ''} after {TERM_ANCHORS[m.group(2).lower()]}"


MODEL_LANGUAGE_RE = re.compile(r"\{\{model_language:([a-z0-9.-]+)\}\}")


def model_language(topics, topic):
    """The standard's Model language for topic, word for word. ValueError when it has none (no line, or n/a)."""
    ml = next((t.get("model_language") for t in topics if t["id"] == topic), None)
    if not ml:
        raise ValueError(f"the golden plan uses the standard's model language for {topic}, and the standard has "
                         "none for that topic: template that edit another way or give the standard model language")
    return ml


def _fill(value, topics, term):
    if isinstance(value, str):
        return MODEL_LANGUAGE_RE.sub(lambda m: model_language(topics, m.group(1)), value.replace(TERM_TOKEN, term))
    if isinstance(value, list):
        return [_fill(v, topics, term) for v in value]
    if isinstance(value, dict):
        return {k: _fill(v, topics, term) for k, v in value.items()}
    return value


def _holds(alternative, topics):
    topic = alternative.get("when_model_language")
    if topic is None:
        return True
    ml = next((t.get("model_language") for t in topics if t["id"] == topic), None)
    return bool(ml) and alternative.get("containing", "") in ml


def golden_plan(template, topics, term):
    """The golden plan for a standard: the template (parsed JSON) with each {"choose": [...]} entry replaced by the
    edits of its first alternative that holds, and every token filled. Returns (plan, notes): notes name each
    alternative taken whose wording is not checked ("wording_not_checked")."""
    edits, notes = [], []
    for entry in template["edits"]:
        if "choose" not in entry:
            edits.append(entry)
            continue
        alt = next((a for a in entry["choose"] if _holds(a, topics)), None)
        if alt is None:
            raise ValueError(f"no alternative of a choose entry holds for this standard: {entry['choose']!r:.200}")
        edits.extend(alt["edits"])
        if alt.get("wording_not_checked"):
            notes.append(alt["wording_not_checked"])
    plan = _fill({**template, "edits": edits}, topics, term)
    return plan, notes


def shipped_baseline(engines, refs):
    """(provenance, version, term, topics) for a review against the skill's shipped baseline: the standards line
    written by playbook_parse.py with the skill's own version, the baseline's version, its term position and its
    parsed topics, so the golden plan follows whichever standard the skill ships."""
    rc, so, se = sh(engines, "playbook_parse.py", os.path.join(refs, "baseline-mutual.md"), "--topics",
                    os.path.join(refs, "topics.json"), "--side", "mutual")
    if rc != 0:
        raise SystemExit(f"playbook_parse.py on the shipped baseline failed: {se.strip()[-400:]}")
    parsed = json.loads(so)
    with open(os.path.join(os.path.dirname(refs), "SKILL.md"), encoding="utf-8") as f:
        m = re.search(r'^\s*version:\s*"?([^"\s]+)"?\s*$', f.read(), re.M)
    skill = f"spaarke-nda-review v{m.group(1)}" if m else "spaarke-nda-review"
    term = next((t.get("preferred") for t in parsed["topics"] if t["id"] == "nda.term"), None)
    return (f"Standards: {parsed['standards_line']} · Skill: {skill}", parsed["meta"].get("version"),
            term_position(term), parsed["topics"])


def main(argv):
    if len(argv) != 3:
        print(__doc__)
        return 2
    engines, out = argv[1], argv[2]
    os.makedirs(out, exist_ok=True)
    with open(os.path.join(HERE, "expected", "nda-01-golden-plan.template.json"), encoding="utf-8") as f:
        template = json.load(f)
    refs = os.path.join(os.path.dirname(os.path.abspath(engines)), "references")
    provenance, version, term, topics = shipped_baseline(engines, refs)
    golden, notes = golden_plan(template, topics, term)
    golden["provenance"], golden["review_basis"]["version"] = provenance, version
    for note in notes:
        print(f"wording not checked: {note}")
    failures, report = [], []
    for name, extra in CASES:
        stem = name[:-5]
        src = os.path.join(HERE, "corpus", name)
        plan = json.loads(json.dumps(golden))
        plan["agreement"]["file_name"] = name
        if extra:
            plan["edits"].append(extra)
        plan_path = os.path.join(out, f"{stem}.plan.json")
        with open(plan_path, "w", encoding="utf-8") as f:
            json.dump(plan, f, ensure_ascii=False, indent=1)
        red = os.path.join(out, f"{stem} - redline (working).docx")
        internal = os.path.join(out, f"{stem} - Redline with Comments (internal).docx")
        external = os.path.join(out, f"{stem} - Redline.docx")
        clean = os.path.join(out, f"{stem} - Clean Revised.docx")
        steps = [
            ("segment", "segment_clauses.py", [src]),
            ("wording", "playbook_parse.py", [os.path.join(refs, "baseline-mutual.md"), "--topics",
                                              os.path.join(refs, "topics.json"), "--side", "mutual",
                                              "--check-plan", plan_path]),
            ("dry-run", "ooxml_redline.py", [plan_path, src, red, "--dry-run"]),
            ("redline", "ooxml_redline.py", [plan_path, src, red, "--external", external, "--clean", clean]),
            ("summary", "summary_table.py", [plan_path, red, "--out", internal,
                                             "--intro", os.path.join(HERE, "..", "skills", "spaarke-nda-review", "assets", "summary-intro.md")]),
            ("check", "check_outputs.py", [plan_path, internal, clean, "--original", src, "--external", external]),
        ]
        for label, script, args in steps:
            rc, so, se = sh(engines, script, *args)
            ok = rc == 0
            detail = so.strip()[-400:] if label != "segment" else f"{len(json.loads(so)['sections'])} sections"
            if label == "wording" and so.strip():
                res = json.loads(so)
                detail = (f"checked {res['checked']}, violations {len(res['violations'])}, "
                          f"warnings {len(res['warnings'])}, unchecked {len(res['unchecked'])}")
            if label == "check":
                res = json.loads(so)
                detail = ", ".join(f"{c['name']}={'ok' if c['ok'] else 'FAIL: ' + c['detail']}" for c in res["checks"])
            report.append(f"{stem:52} {label:8} {'ok' if ok else 'FAIL'}  {detail if ok or label == 'check' else se.strip()[-400:]}")
            if not ok:
                failures.append(f"{stem} {label}")
                break
        if os.path.exists(red):
            os.remove(red)
    print("\n".join(report))
    print(json.dumps({"ok": not failures, "failures": failures, "out": out}))
    return 0 if not failures else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv))
