"""Regenerates the NDA harness test fixtures (spaarke-intake-pipeline-r1 task 015).

The intake engine job's redline sequence in skip-and-report mode (the job's default, with --comment-refused since task 015b), called on the engine CLIs directly as
src/server/services/Sprk.Intake.EngineJob/tests/test_golden_parity.py `run_direct` does (that test proves the job's runner and
this sequence write byte-identical files), on the accelerator's SYNTHETIC corpus and golden plan only (NFR-10: no answer-key, no
real NDA). Each case folder holds what the job writes to staging for one run: clauses.json (segment) and the redline outputs,
plus the plan it ran.

    py -3.13 tests/fixtures/intake/nda-harness/generate_fixtures.py

Needs lxml (the engines' only dependency) in the running interpreter. The .docx files are reproducible (fixed zip dates, #3237)
within one zlib build.
"""
import json
import os
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", "..", "..", ".."))
ENGINES = os.path.join(REPO, "src", "accelerators", "core", "engines")
PRACTICE = os.path.join(REPO, "src", "accelerators", "practices", "nda")
CORPUS = os.path.join(PRACTICE, "evals", "corpus")
GOLDEN_PLAN = os.path.join(PRACTICE, "evals", "expected", "nda-01-golden-plan.json")
INTRO = os.path.join(PRACTICE, "skills", "nda-review", "assets", "summary-intro.md")

# A synthetic quote that occurs in no clause of the corpus: the engine refuses it not_found and applies every other edit.
UNPLACEABLE_FIND = "the Zanzibar formula held in escrow"

CASES = [
    # (folder, corpus file, append one unplaceable edit)
    ("nda-01", "nda-01-bluefin-harbor-mutual.docx", False),
    ("nda-02-refused", "nda-02-bluefin-harbor-counterparty-markup.docx", True),
]


def plan_for(name, unplaceable):
    with open(GOLDEN_PLAN, encoding="utf-8") as f:
        plan = json.load(f)
    plan["agreement"]["file_name"] = name
    if unplaceable:
        first = plan["edits"][0]
        plan["edits"].append({"para": first["para"], "find": UNPLACEABLE_FIND, "topic": first["topic"],
                              "comment": "Synthetic probe edit that cannot be placed."})
    return plan


def run(*args, check=True):
    return subprocess.run([sys.executable, *args], capture_output=True, check=check, timeout=300)


def write(path, data):
    with open(path, "wb") as f:
        f.write(data.replace(b"\r\n", b"\n"))


def main():
    for folder, name, unplaceable in CASES:
        target = os.path.join(HERE, folder)
        os.makedirs(target, exist_ok=True)
        src = os.path.join(CORPUS, name)
        plan = os.path.join(target, "plan.json")
        with open(plan, "w", encoding="utf-8", newline="\n") as f:
            json.dump(plan_for(name, unplaceable), f, ensure_ascii=False, indent=1)
        out = {n: os.path.join(target, n) for n in
               ("redline-internal.docx", "redline-external.docx", "clean.docx", "refused-report.json")}
        skip = ["--skip-unplaceable", out["refused-report.json"], "--comment-refused"]  # task 015b: the job always passes it
        refused = ["--refused", out["refused-report.json"]]
        eng = lambda s: os.path.join(ENGINES, s)  # noqa: E731
        with tempfile.TemporaryDirectory() as work:
            working = os.path.join(work, "working.docx")
            write(os.path.join(target, "clauses.json"), run(eng("segment_clauses.py"), src, "--anchor-text").stdout)
            run(eng("ooxml_redline.py"), plan, src, working, "--dry-run", *skip)
            run(eng("ooxml_redline.py"), plan, src, working, "--external", out["redline-external.docx"],
                "--clean", out["clean.docx"], *skip)
            run(eng("summary_table.py"), plan, working, "--out", out["redline-internal.docx"], "--intro", INTRO, *refused)
            check = run(eng("check_outputs.py"), plan, out["redline-internal.docx"], out["clean.docx"], "--original", src,
                        "--external", out["redline-external.docx"], *refused, "--comment-refused", check=False)
            write(os.path.join(target, "check-report.json"), check.stdout)
        with open(out["refused-report.json"], encoding="utf-8") as f:
            report = json.load(f)
        print(f"{folder}: check exit {check.returncode}, applied {report['edits_applied']}/{report['edits_total']}, "
              f"refused {[(r['edit'], r['code']) for r in report['refused']]}")


if __name__ == "__main__":
    main()
