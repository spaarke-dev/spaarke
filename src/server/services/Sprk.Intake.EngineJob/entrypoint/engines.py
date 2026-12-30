"""Run the accelerator's engines UNCHANGED, through their documented CLIs, and map their exit codes to outcomes.

The engines (src/accelerators/core/engines/, COPYed into the image at build time, never vendored here) are standard
library + lxml only, except render_word_playbook.py, which also needs python-docx. They run as child processes of the
same interpreter; nothing here imports them (and nothing in this package imports python-docx: tests/test_new_operations.py
scans for it), so no engine module ever sees an Azure SDK.

CLI contract used (accelerator engines on master after #3163 and #3237; projects/spaarke-intake-pipeline-r1/notes/
009-engine-changes.md; sequence as practices/nda/evals/run_local_e2e.py):
  segment_clauses.py DOCX --anchor-text                     0 ok (JSON on stdout) | 2 bad input
                                    (--anchor-text: each section also carries the raw visible and editable
                                    text ooxml_redline locates anchors in, for the BFF's anchor pre-check)
  ooxml_redline.py PLAN DOCX REDLINE [--external E] [--clean C] [--dry-run] [--skip-unplaceable REPORT
                                      [--comment-refused]]
                                    skip mode:              0 outputs written (read REPORT) | 2 bad input
                                                            | 3 the plan breaks the contract
                                    default mode:           0 ok | 2 bad input | 3 an edit does not fit, or the
                                                            plan breaks the contract
  summary_table.py PLAN REDLINE --out INTERNAL --intro MD [--refused REPORT]
                                                            0 ok | 2 bad input | 3 plan inconsistent with document
  check_outputs.py PLAN INTERNAL CLEAN --original DOCX --external E [--refused REPORT [--comment-refused]]
                                                            0 all checks pass | 1 a check failed | 2 bad input

Skip-and-report mode (`skip_and_report`, ON by default; owner 2026-11-26 "A, with B as backup"): every edit that fits
is applied, each refused edit is listed in REPORT by index and closed code, and summary_table / check_outputs get the
report with --refused. Default mode (the switch off) keeps master's all-or-nothing exit 3.

Skip mode always adds --comment-refused (task 015b; ooxml_redline.py and check_outputs.py): the INTERNAL redline gets a
"Change to make by hand:" margin comment on the paragraph of each refused edit that resolved one, and on the paragraph of
each plan `notes` entry that resolved one (the plan file is passed through untouched; `notes` is comment-only and never
changes text). The external and clean copies carry none. REPORT then also holds notes_total and notes_refused
([{"note": i, "code": c}], codes para_not_found / para_not_unique: no paragraph, no comment). Both keys are required here,
validated, and not forwarded: the completion message and the operations set are unchanged.

The contract agents' operations (specialist-legal-agents-contracts-r2 task 014), same child-process rules:
  segment_clauses.py DOCX --anchor-text                     review-segment: exactly as `segment`
  markup_reader.py DOCX [--clause-topics F]                 0 ok (JSON on stdout, stored as markup.json) | 2 bad input
  library_grid.py REVIEWS --topics T [--clauses-dir C] --xlsx X --html H --title TEXT
                                                            0 ok (grid.xlsx, grid.html) | 2 bad input
  render_word_playbook.py PLAYBOOK CATALOGUE --out OUT.docx --check [--preface P]        (export-playbook)
                                                            0 ok (playbook.docx; stdout ONE JSON object
                                                            {out, rows, checked: true}) | 2 bad input | 3 check failed
  For markup and library-grid any exit but 0 and 2 is `contract_error`; for export-playbook so is exit 3 (the renderer's own
  check of the file it wrote failed) and so is exit 0 with stdout that is not the one JSON object, or with no OUT.docx.
  library-grid's and export-playbook's staged inputs are bounded (LIBRARY_GRID_*, EXPORT_PLAYBOOK_* below, mirroring the BFF's
  ContractEngineLimits) BEFORE anything is downloaded or run.
  Their stdout (the change list, the grid's document names) goes to private staging blobs only, never to a log.

Exit 3 writes ONE JSON line on stderr: {"error": <text>, "code": <closed code>, "edit": <index>} ("bookmark" instead
of "edit" for a bookmark failure); no "code" when the plan breaks the contract. ADR-015: "error" quotes clause text,
so `exit3_result` reads only "code" and "edit"/"bookmark"; the line is never logged, raised, stored or sent. Stdout
of segment_clauses (clause text) and check_outputs is written to private staging blobs only.
"""
import json
import os
import re
import subprocess
import sys
import time
from dataclasses import dataclass, field

OUTCOME_COMPLETED = "completed"
OUTCOME_PLAN_DOES_NOT_FIT = "plan_does_not_fit"
OUTCOME_INPUT_INVALID = "input_invalid"
OUTCOME_CONTRACT_ERROR = "contract_error"
CHECK_PASSED, CHECK_FAILED = "passed", "failed"

# The accelerator's closed reason-code set (REPORT.json in skip mode, the exit-3 stderr "code" in default mode). A
# code outside it is a contract change this job has not adopted: `contract_error`, never passed on.
REFUSAL_CODES = frozenset({
    "para_not_found", "para_not_unique", "not_found", "not_unique", "in_existing_markup", "word_boundary",
    "old_not_in_find", "crosses_markup", "crosses_field_or_drawing", "in_field_result", "nothing_after_heading",
    "bookmark_exists",
})
EDIT_REFUSAL_CODES = REFUSAL_CODES - {"bookmark_exists"}
BOOKMARK_REFUSAL_CODES = frozenset({"para_not_found", "para_not_unique", "bookmark_exists"})
NOTE_REFUSAL_CODES = frozenset({"para_not_found", "para_not_unique"})
_BOOKMARK_RE = re.compile(r"^[A-Za-z][A-Za-z0-9_]{0,39}$")

# Output file names (also the blob names under the run's out/ prefix: envelope.StagingPaths.output).
CLAUSES = "clauses.json"
INTERNAL = "redline-internal.docx"
EXTERNAL = "redline-external.docx"
CLEAN = "clean.docx"
CHECK_REPORT = "check-report.json"
REFUSED_REPORT = "refused-report.json"
REDLINE_OUTPUTS = (INTERNAL, EXTERNAL, CLEAN, CHECK_REPORT)
MARKUP = "markup.json"
GRID_XLSX = "grid.xlsx"
GRID_HTML = "grid.html"
GRID_TITLE = "Contract library review"
EXPORT_PLAYBOOK_DOCX = "playbook.docx"

# library-grid input bounds: the BFF's ContractEngineLimits (IntakeEngineContract.cs). Checked here on the staged listing,
# before any blob is downloaded, so a breach is `input_invalid` and costs nothing.
LIBRARY_GRID_MAX_REVIEW_FILES = 25
LIBRARY_GRID_MAX_CLAUSES_FILES = 25
LIBRARY_GRID_MAX_TOTAL_BYTES = 10 * 1024 * 1024
LIBRARY_GRID_MAX_FILE_BYTES = 2 * 1024 * 1024
MARKUP_MAX_CLAUSE_TOPICS_BYTES = LIBRARY_GRID_MAX_FILE_BYTES
LIBRARY_GRID_TOPICS = "topics.json"
_REVIEWS_DIR, _CLAUSES_DIR = "reviews", "clauses"
_REVIEW_SUFFIX, _CLAUSES_SUFFIX = ".review.json", ".clauses.json"
# export-playbook input bounds: the BFF's ContractEngineLimits.MaxExportPlaybookFileBytes and MaxExportPlaybookTotalInputBytes
# (IntakeEngineContract.cs). Checked on the staged listing before anything is downloaded, and again on the downloaded bytes.
EXPORT_PLAYBOOK_MAX_FILE_BYTES = 2 * 1024 * 1024
EXPORT_PLAYBOOK_MAX_TOTAL_BYTES = 4 * 1024 * 1024
EXPORT_PLAYBOOK_PLAYBOOK = "playbook.json"
EXPORT_PLAYBOOK_CATALOGUE = "catalogue.json"
EXPORT_PLAYBOOK_PREFACE = "preface.json"  # optional
_EXPORT_PLAYBOOK_REQUIRED = (EXPORT_PLAYBOOK_PLAYBOOK, EXPORT_PLAYBOOK_CATALOGUE)
_EXPORT_PLAYBOOK_NAMES = frozenset((*_EXPORT_PLAYBOOK_REQUIRED, EXPORT_PLAYBOOK_PREFACE))
# One file name, never a path: no separators, no control characters, no leading dot.
_INPUT_NAME_RE = re.compile(r"^[^\x00-\x1f/\\:*?\"<>|.][^\x00-\x1f/\\:*?\"<>|]{0,199}$")

# Environment variables an engine child process never needs. The engines parse untrusted .docx; a parser exploit
# should not find the managed-identity endpoint, its header or the telemetry connection string in its environment.
_SCRUBBED_ENV_PREFIXES = ("AZURE_", "IDENTITY_", "MSI_", "APPLICATIONINSIGHTS_", "INTAKE_", "OTEL_")


class EngineRetryable(Exception):
    """A failure that may pass on another delivery (timeout, crash, killed process). `code` is a fixed identifier."""

    def __init__(self, code):
        super().__init__(code)
        self.code = code


@dataclass(frozen=True)
class RefusedEdit:
    edit: int  # 0-based index into the plan's edits
    code: str


@dataclass(frozen=True)
class RefusedBookmark:
    bookmark: str
    code: str


@dataclass
class EngineResult:
    outcome: str
    check_outcome: object = None  # "passed" / "failed" for a completed redline; None otherwise
    refused_edits: list = field(default_factory=list)
    refused_bookmarks: list = field(default_factory=list)
    outputs: dict = field(default_factory=dict)  # output name -> local file path; empty unless outcome completed


@dataclass(frozen=True)
class EngineSettings:
    engines_dir: str
    summary_intro: str
    skip_and_report: bool = True


def _is_index(value):
    return isinstance(value, int) and not isinstance(value, bool) and value >= 0


# --- exit 3 ------------------------------------------------------------------------------------------------------

def exit3_result(stderr, skip_and_report):
    """ooxml_redline exit 3 -> an EngineResult. Reads only "code" and "edit"/"bookmark" from the stderr JSON line;
    the "error" text (which quotes clause text) is never touched.

      no "code"                         the plan breaks the contract: plan_does_not_fit, nothing refused by code
      "code" + "edit": i                default mode, edit i does not fit: plan_does_not_fit, refusedEdits [i, code]
      "code" + "bookmark": name         default mode, a bookmark does not fit: plan_does_not_fit, refusedBookmarks
      anything else (not one JSON object, an unknown code, a code with neither key, a bad index or name, or any
      code in skip mode, where refusals go to REPORT and exit 3 means only a contract break)
                                        the engine broke its documented contract: contract_error
    """
    try:
        doc = json.loads(stderr.decode("utf-8").strip().splitlines()[-1])
    except (UnicodeDecodeError, ValueError, IndexError):
        return EngineResult(OUTCOME_CONTRACT_ERROR)
    if not isinstance(doc, dict) or not isinstance(doc.get("error"), str):
        return EngineResult(OUTCOME_CONTRACT_ERROR)
    if "code" not in doc:
        return EngineResult(OUTCOME_PLAN_DOES_NOT_FIT)
    if skip_and_report:
        return EngineResult(OUTCOME_CONTRACT_ERROR)
    code = doc["code"]
    if "bookmark" in doc and "edit" not in doc:
        name = doc["bookmark"]
        if code in BOOKMARK_REFUSAL_CODES and isinstance(name, str) and _BOOKMARK_RE.match(name):
            return EngineResult(OUTCOME_PLAN_DOES_NOT_FIT, refused_bookmarks=[RefusedBookmark(name, code)])
        return EngineResult(OUTCOME_CONTRACT_ERROR)
    if "edit" in doc and "bookmark" not in doc and code in EDIT_REFUSAL_CODES and _is_index(doc["edit"]):
        return EngineResult(OUTCOME_PLAN_DOES_NOT_FIT, refused_edits=[RefusedEdit(doc["edit"], code)])
    return EngineResult(OUTCOME_CONTRACT_ERROR)


# --- skip-mode report validation ----------------------------------------------------------------------------------

def parse_refused_report(data):
    """Validate the engine's skip-mode REPORT.json (written with --comment-refused, so it carries the note counts too).
    Returns (edits, bookmarks) or None if it breaks the contract."""
    try:
        doc = json.loads(data.decode("utf-8"))
    except (UnicodeDecodeError, ValueError):
        return None
    keys = {"engine", "report_version", "edits_total", "edits_applied", "refused", "bookmarks_refused",
            "notes_total", "notes_refused"}
    if not isinstance(doc, dict) or set(doc) != keys:
        return None
    if doc["engine"] != "ooxml_redline" or doc["report_version"] != 1:
        return None
    total, applied = doc["edits_total"], doc["edits_applied"]
    if not all(isinstance(v, int) and not isinstance(v, bool) and v >= 0 for v in (total, applied)):
        return None
    if not isinstance(doc["refused"], list) or not isinstance(doc["bookmarks_refused"], list):
        return None
    notes_total = doc["notes_total"]
    if not _is_index(notes_total) or not isinstance(doc["notes_refused"], list):
        return None
    noted = set()
    for n in doc["notes_refused"]:
        if not isinstance(n, dict) or set(n) != {"note", "code"} or not _is_index(n["note"]) or n["note"] >= notes_total \
                or n["note"] in noted or n["code"] not in NOTE_REFUSAL_CODES:
            return None
        noted.add(n["note"])
    edits, bookmarks, seen = [], [], set()
    for r in doc["refused"]:
        if not isinstance(r, dict) or set(r) != {"edit", "code"}:
            return None
        i, code = r["edit"], r["code"]
        if not isinstance(i, int) or isinstance(i, bool) or not 0 <= i < total or i in seen:
            return None
        if code not in EDIT_REFUSAL_CODES:
            return None  # an unknown code is a contract change we have not adopted
        seen.add(i)
        edits.append(RefusedEdit(i, code))
    if applied + len(edits) != total:
        return None
    for b in doc["bookmarks_refused"]:
        if not isinstance(b, dict) or set(b) != {"bookmark", "code"}:
            return None
        if (not isinstance(b["bookmark"], str) or not _BOOKMARK_RE.match(b["bookmark"])
                or b["code"] not in BOOKMARK_REFUSAL_CODES):
            return None
        bookmarks.append(RefusedBookmark(b["bookmark"], b["code"]))
    return edits, bookmarks


# --- running -----------------------------------------------------------------------------------------------------

def _child_env():
    return {k: v for k, v in os.environ.items() if not k.upper().startswith(_SCRUBBED_ENV_PREFIXES)}


def _run(settings, script, args, deadline):
    """Run one engine script. Returns (exit code, stdout bytes, stderr bytes). Raises EngineRetryable on timeout."""
    remaining = deadline - time.monotonic()
    if remaining <= 0:
        raise EngineRetryable("engine_timeout")
    cmd = [sys.executable, "-I", os.path.join(settings.engines_dir, script), *args]
    try:
        p = subprocess.run(cmd, capture_output=True, timeout=remaining, env=_child_env(), check=False)
    except subprocess.TimeoutExpired:
        raise EngineRetryable("engine_timeout") from None
    if p.returncode < 0:  # killed by a signal (e.g. the OOM killer)
        raise EngineRetryable("engine_killed")
    return p.returncode, p.stdout, p.stderr


def run_segment(settings, source, workdir, deadline):
    """segment_clauses.py --anchor-text on the draft. Completed -> outputs {clauses.json}; exit 2 -> input_invalid.

    --anchor-text: the BFF's anchor pre-check (AgreementSegmentation) needs the exact texts the redliner searches.
    """
    rc, out, _ = _run(settings, "segment_clauses.py", [source, "--anchor-text"], deadline)
    if rc == 2:
        return EngineResult(OUTCOME_INPUT_INVALID)
    if rc != 0:
        raise EngineRetryable("engine_failed")
    path = os.path.join(workdir, CLAUSES)
    with open(path, "wb") as f:
        f.write(out)
    return EngineResult(OUTCOME_COMPLETED, outputs={CLAUSES: path})


def run_review_segment(settings, source, workdir, deadline):
    """review-segment: segment_clauses.py exactly as `segment` (same arguments, limits and wrapper path); only the operation's
    name, and so the output prefix `out/review-segment/{attempt}/`, differs."""
    return run_segment(settings, source, workdir, deadline)


def run_markup(settings, source, clause_topics, workdir, deadline):
    """markup_reader.py on the marked-up draft [--clause-topics F]. Exit 0 -> outputs {markup.json} (the engine's stdout, the
    `markup-changes` document); exit 2 -> input_invalid; anything else, or stdout that is not one JSON object -> contract_error."""
    args = [source] + (["--clause-topics", clause_topics] if clause_topics else [])
    rc, out, _ = _run(settings, "markup_reader.py", args, deadline)
    if rc == 2:
        return EngineResult(OUTCOME_INPUT_INVALID)
    if rc != 0:
        return EngineResult(OUTCOME_CONTRACT_ERROR)
    try:
        if not isinstance(json.loads(out.decode("utf-8")), dict):
            raise ValueError
    except (UnicodeDecodeError, ValueError):
        return EngineResult(OUTCOME_CONTRACT_ERROR)
    path = os.path.join(workdir, MARKUP)
    with open(path, "wb") as f:
        f.write(out)
    return EngineResult(OUTCOME_COMPLETED, outputs={MARKUP: path})


def library_grid_inputs(prefix, listing):
    """Plan a library-grid run from the listing of its input prefix: `listing` is [(blob name, size in bytes)].

    Returns a list of (blob name, relative path) to download, or None when the staged inputs break the layout or a bound
    (count, per-file size, total size, a missing topics.json, no review). Nothing is downloaded or run for a None. The layout
    is closed: topics.json, reviews/NAME.review.json and clauses/NAME.clauses.json, NAME one plain file name; anything else is a
    breach. The sizes are the listing's, so the check precedes the download (the caller re-checks the real byte length after each
    download). `listing` may be lazy: iteration stops at the first breach, including a count bound, without reading the rest.
    """
    plan, reviews, clauses, total = [], 0, 0, 0
    for name, size in listing:
        rel = name[len(prefix):] if name.startswith(prefix) else None
        if not rel or not isinstance(size, int) or isinstance(size, bool) or size < 0 or size > LIBRARY_GRID_MAX_FILE_BYTES:
            return None
        total += size
        if total > LIBRARY_GRID_MAX_TOTAL_BYTES:
            return None
        if rel == LIBRARY_GRID_TOPICS:
            plan.append((name, rel))
            continue
        folder, _, leaf = rel.partition("/")
        if folder == _REVIEWS_DIR and leaf.endswith(_REVIEW_SUFFIX) and _INPUT_NAME_RE.match(leaf):
            reviews += 1
            if reviews > LIBRARY_GRID_MAX_REVIEW_FILES:
                return None
        elif folder == _CLAUSES_DIR and leaf.endswith(_CLAUSES_SUFFIX) and _INPUT_NAME_RE.match(leaf):
            clauses += 1
            if clauses > LIBRARY_GRID_MAX_CLAUSES_FILES:
                return None
        else:
            return None
        plan.append((name, rel))
    if reviews < 1 or reviews > LIBRARY_GRID_MAX_REVIEW_FILES or clauses > LIBRARY_GRID_MAX_CLAUSES_FILES:
        return None
    if not any(rel == LIBRARY_GRID_TOPICS for _, rel in plan):
        return None
    return plan


def run_library_grid(settings, inputs_dir, workdir, deadline):
    """library_grid.py REVIEWS --topics T [--clauses-dir C] --xlsx X --html H --title TEXT over the downloaded inputs
    (`inputs_dir`: topics.json, reviews/, optionally clauses/). Exit 0 -> outputs {grid.xlsx, grid.html}; exit 2 ->
    input_invalid (a review is unreadable or invalid; the engine writes nothing); anything else -> contract_error.
    The engine's stdout names the documents, so it is dropped here, never logged."""
    p = {name: os.path.join(workdir, name) for name in (GRID_XLSX, GRID_HTML)}
    clauses = os.path.join(inputs_dir, _CLAUSES_DIR)
    args = [os.path.join(inputs_dir, _REVIEWS_DIR), "--topics", os.path.join(inputs_dir, LIBRARY_GRID_TOPICS),
            *(["--clauses-dir", clauses] if os.path.isdir(clauses) else []),
            "--xlsx", p[GRID_XLSX], "--html", p[GRID_HTML], "--title", GRID_TITLE]
    rc, _, _ = _run(settings, "library_grid.py", args, deadline)
    if rc == 2:
        return EngineResult(OUTCOME_INPUT_INVALID)
    if rc != 0 or not all(os.path.isfile(path) for path in p.values()):
        return EngineResult(OUTCOME_CONTRACT_ERROR)
    return EngineResult(OUTCOME_COMPLETED, outputs=p)


def export_playbook_inputs(prefix, listing):
    """Plan an export-playbook run from the listing of its input prefix: `listing` is [(blob name, size in bytes)].

    Returns a list of (blob name, relative path) to download, or None when the staged inputs break the layout or a bound
    (an unexpected name, a missing playbook.json or catalogue.json, per-file size, total size). Nothing is downloaded or run
    for a None. The layout is closed: playbook.json, catalogue.json and an optional preface.json directly under the prefix;
    anything else is a breach. The sizes are the listing's, so the check precedes the download (the caller re-checks the real
    byte length after each download). `listing` may be lazy: iteration stops at the first breach.
    """
    plan, seen, total = [], set(), 0
    for name, size in listing:
        rel = name[len(prefix):] if name.startswith(prefix) else None
        if rel not in _EXPORT_PLAYBOOK_NAMES or rel in seen:
            return None
        if not isinstance(size, int) or isinstance(size, bool) or size < 0 or size > EXPORT_PLAYBOOK_MAX_FILE_BYTES:
            return None
        total += size
        if total > EXPORT_PLAYBOOK_MAX_TOTAL_BYTES:
            return None
        seen.add(rel)
        plan.append((name, rel))
    if not all(required in seen for required in _EXPORT_PLAYBOOK_REQUIRED):
        return None
    return plan


def run_export_playbook(settings, inputs_dir, workdir, deadline):
    """render_word_playbook.py PLAYBOOK CATALOGUE --out OUT.docx --check [--preface PREFACE] over the downloaded inputs
    (`inputs_dir`: playbook.json, catalogue.json, optionally preface.json). --check is always passed, and --topic-ids never
    (the default `none` is the Cowork shape). Exit 0 -> outputs {playbook.docx}, provided stdout is ONE JSON object
    {out, rows, checked} with `checked` true and OUT.docx exists; exit 2 -> input_invalid (the engine writes nothing);
    anything else (exit 3, the renderer's own check failed, included) -> contract_error. python-docx is imported by the
    child process only. The engine's stdout is validated and dropped, never logged."""
    out = os.path.join(workdir, EXPORT_PLAYBOOK_DOCX)
    preface = os.path.join(inputs_dir, EXPORT_PLAYBOOK_PREFACE)
    args = [os.path.join(inputs_dir, EXPORT_PLAYBOOK_PLAYBOOK), os.path.join(inputs_dir, EXPORT_PLAYBOOK_CATALOGUE),
            "--out", out, "--check", *(["--preface", preface] if os.path.isfile(preface) else [])]
    rc, stdout, _ = _run(settings, "render_word_playbook.py", args, deadline)
    if rc == 2:
        return EngineResult(OUTCOME_INPUT_INVALID)
    if rc != 0:
        return EngineResult(OUTCOME_CONTRACT_ERROR)
    try:
        doc = json.loads(stdout.decode("utf-8"))
    except (UnicodeDecodeError, ValueError):
        return EngineResult(OUTCOME_CONTRACT_ERROR)
    if (not isinstance(doc, dict) or set(doc) != {"out", "rows", "checked"} or doc["checked"] is not True
            or not isinstance(doc["out"], str) or not _is_index(doc["rows"])):
        return EngineResult(OUTCOME_CONTRACT_ERROR)
    if not os.path.isfile(out):
        return EngineResult(OUTCOME_CONTRACT_ERROR)
    return EngineResult(OUTCOME_COMPLETED, outputs={EXPORT_PLAYBOOK_DOCX: out})


def run_redline(settings, plan, source, workdir, deadline):
    """dry-run, redline, summary, check (the spaarke-nda-review sequence). Outputs are local files under `workdir`."""
    p = {name: os.path.join(workdir, name) for name in (INTERNAL, EXTERNAL, CLEAN, CHECK_REPORT, REFUSED_REPORT)}
    working = os.path.join(workdir, "redline-working.docx")
    skip = ["--skip-unplaceable", p[REFUSED_REPORT], "--comment-refused"] if settings.skip_and_report else []

    def redline_step(args):
        rc, _, err = _run(settings, "ooxml_redline.py", [plan, source, working, *args, *skip], deadline)
        if rc == 2:
            return EngineResult(OUTCOME_INPUT_INVALID)
        if rc == 3:
            # Skip mode: the plan breaks the contract (validate_plan); an edit that does not fit is in REPORT, never
            # an exit code. Default mode: also one unplaceable edit, which refuses the whole plan.
            return exit3_result(err, settings.skip_and_report)
        if rc != 0:
            raise EngineRetryable("engine_failed")
        return None

    for args in (["--dry-run"], ["--external", p[EXTERNAL], "--clean", p[CLEAN]]):
        stop = redline_step(args)
        if stop is not None:
            return stop

    refused_edits, refused_bookmarks, refused_args, check_args = [], [], [], []
    if settings.skip_and_report:
        try:
            with open(p[REFUSED_REPORT], "rb") as f:
                parsed = parse_refused_report(f.read())
        except OSError:
            parsed = None
        if parsed is None:
            return EngineResult(OUTCOME_CONTRACT_ERROR)
        refused_edits, refused_bookmarks = parsed
        refused_args = ["--refused", p[REFUSED_REPORT]]  # summary_table takes the report only
        check_args = [*refused_args, "--comment-refused"]

    rc, _, _ = _run(settings, "summary_table.py",
                    [plan, working, "--out", p[INTERNAL], "--intro", settings.summary_intro, *refused_args], deadline)
    if rc == 2:
        return EngineResult(OUTCOME_INPUT_INVALID)
    if rc == 3:  # the plan's summaries do not match the document: a contract break, no edit to name
        return EngineResult(OUTCOME_PLAN_DOES_NOT_FIT)
    if rc != 0:
        raise EngineRetryable("engine_failed")

    rc, out, _ = _run(settings, "check_outputs.py",
                      [plan, p[INTERNAL], p[CLEAN], "--original", source, "--external", p[EXTERNAL], *check_args],
                      deadline)
    if rc not in (0, 1):
        return EngineResult(OUTCOME_CONTRACT_ERROR)  # 2 = check_outputs could not read our own outputs
    try:
        checks = json.loads(out.decode("utf-8"))["checks"]
        if not isinstance(checks, list):
            raise ValueError
    except (UnicodeDecodeError, ValueError, KeyError, TypeError):
        return EngineResult(OUTCOME_CONTRACT_ERROR)
    with open(p[CHECK_REPORT], "wb") as f:
        f.write(out)
    outputs = {name: p[name] for name in REDLINE_OUTPUTS}
    if settings.skip_and_report:
        outputs[REFUSED_REPORT] = p[REFUSED_REPORT]
    return EngineResult(OUTCOME_COMPLETED, check_outcome=CHECK_PASSED if rc == 0 else CHECK_FAILED,
                        refused_edits=refused_edits, refused_bookmarks=refused_bookmarks, outputs=outputs)
