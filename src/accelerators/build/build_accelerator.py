"""build_accelerator.py - assemble, gate and package one practice accelerator (design §5.5).

Usage: <real python> build_accelerator.py --practice nda [--out DIR] [--skip-tests] [--regen-corpus] [--for-upload]
Normally run through Build-Accelerator.ps1. Build-time dependencies: PyYAML, python-docx, lxml.

Steps: topics.yaml -> topics.json + review-checklist.md; playbooks validated against the topic
catalogue and rendered as Word playbooks; skills assembled (engines -> scripts/, shared references
-> references/); lint gates; engine and gate tests; local end-to-end run; Cowork plugin zip
(unified manifest, agentSkills[]), Claude-format plugin zip, per-skill zips; manifest.json with
the version and SHA-256 of every output; the Copilot registration guard on the plugin zip (recorded in
manifest.json). Exit 0 when every build gate passes; a failed registration guard ends the log with
"BUILD OK (NOT UPLOADABLE ...)" and exits 0, except with --for-upload, where it exits 1. Build with
--for-upload (Build-Accelerator.ps1 -ForUpload) for any package that goes to the tenant.
"""
import argparse
import hashlib
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import uuid
import zipfile
import zlib
from datetime import datetime, timezone

import yaml

BUILD = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(BUILD)
ENGINES = os.path.join(ROOT, "core", "engines")
sys.path.insert(0, ENGINES)
sys.path.insert(0, BUILD)

import gates  # noqa: E402
import playbook_parse  # noqa: E402
import render_word_playbook  # noqa: E402


class GateFailure(Exception):
    pass


def log(msg):
    print(msg, flush=True)


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def write(path, text):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)


# ---------- the declared standard ----------
# accelerator.yaml may declare its standard once, as a top-level `standard: { source: <path> }` (path relative to
# src/accelerators). Every other entry names it with the token STANDARD_TOKEN (`from: standard`, `source: standard`),
# so moving the accelerator to a new standard is a one-line change. Other services compare their own copy with the
# file this key names.
STANDARD_TOKEN = "standard"


def accelerator_text(practice_dir):
    """The text of practices/<practice>/accelerator.yaml (the standard guard reads its comments too)."""
    with open(os.path.join(practice_dir, "accelerator.yaml"), encoding="utf-8") as f:
        return f.read()


def standard_source(acc):
    """The declared standard's path (relative to src/accelerators), or None when the accelerator declares none."""
    std = acc.get("standard")
    if std is None:
        return None
    if not isinstance(std, dict) or not isinstance(std.get("source"), str) or not std["source"].strip():
        raise GateFailure("accelerator.yaml: standard must be { source: <path relative to src/accelerators> }")
    return std["source"]


def resolve_source(acc, src):
    """A source path from accelerator.yaml, with the STANDARD_TOKEN resolved to the declared standard."""
    if src != STANDARD_TOKEN:
        return src
    declared = standard_source(acc)
    if declared is None:
        raise GateFailure(f"accelerator.yaml names '{STANDARD_TOKEN}' but declares no top-level "
                          "standard: { source: <path> }")
    return declared


def resolve_standard(acc):
    """A copy of accelerator.yaml's content with every `from: standard` (skills) and `source: standard` (playbooks)
    replaced by the declared standard's path."""
    out = dict(acc)
    out["skills"] = []
    for spec in acc.get("skills", []):
        spec = dict(spec)
        for kind in ("references", "assets"):
            if kind in spec:
                spec[kind] = [{**item, "from": resolve_source(acc, item["from"])} if isinstance(item, dict) else
                              resolve_source(acc, item) for item in spec[kind]]
        out["skills"].append(spec)
    if "playbooks" in acc:
        out["playbooks"] = [{**pb, "source": resolve_source(acc, pb["source"])} for pb in acc["playbooks"]]
    return out


def playbook_side(path):
    """The Side of a Markdown playbook's header line, lower case, or None."""
    with open(path, encoding="utf-8-sig") as f:
        for line in f:
            m = re.search(r"(?:^|\|)\s*Side:\s*([A-Za-z-]+)", line)
            if m and line.lower().lstrip().startswith("version:"):
                return m.group(1).lower()
    return None


def _sources(acc):
    """Every source path accelerator.yaml names, as written: skills' references and assets, and playbooks."""
    for spec in acc.get("skills", []) or []:
        for kind in ("references", "assets"):
            for item in spec.get(kind, []) or []:
                yield item.get("from") if isinstance(item, dict) else item
    for pb in acc.get("playbooks", []) or []:
        if isinstance(pb, dict):
            yield pb.get("source")


def _names_stem(text, stem):
    """True when text names the playbook stem: 'Spaarke NDA – Mutual v1.3' but not 'Spaarke NDA – Mutual v1.30' or
    'v1.3.1' (another version); a following '.md' still counts."""
    return re.search(re.escape(stem.lower()) + r"(?!\d|\.\d)", text.lower()) is not None


def standard_problems(practice_dir, acc, text):
    """The standard guard: accelerator.yaml names no mutual playbook other than the declared standard, so the declared
    file is the only mutual standard the build can ship. Checked two ways: the text (comments included) names no other
    mutual playbook of the practice's positions/ folder, and no source the build resolves (skills' references and
    assets, playbooks) is a mutual playbook other than the declared one, however the YAML spells it (escapes such as
    \\u2013 included). One-sided playbooks (receiving, disclosing) may be named freely. Returns a list of messages."""
    declared = standard_source(acc)
    if declared is None:
        return []
    problems = []
    if not os.path.isfile(os.path.join(ROOT, declared)):
        problems.append(f"the declared standard {declared!r} does not exist")
    elif playbook_side(os.path.join(ROOT, declared)) != "mutual":
        problems.append(f"the declared standard {declared!r} is not a mutual playbook")
    positions = os.path.join(practice_dir, "positions")
    declared_abs = os.path.normcase(os.path.abspath(os.path.join(ROOT, declared)))
    named = set()  # basenames already reported, so a file is reported once
    for name in sorted(os.listdir(positions)) if os.path.isdir(positions) else []:
        path = os.path.join(positions, name)
        if not name.endswith(".md") or os.path.normcase(os.path.abspath(path)) == declared_abs:
            continue
        if playbook_side(path) == "mutual" and _names_stem(text, os.path.splitext(name)[0]):
            named.add(name)
            problems.append(f"accelerator.yaml names the mutual playbook {name!r}, which is not the declared "
                            f"standard ({declared!r}); name the standard only through '{STANDARD_TOKEN}'")
    for src in _sources(acc):
        if not isinstance(src, str) or src == STANDARD_TOKEN or not src.lower().endswith(".md"):
            continue
        path = os.path.join(ROOT, src)
        if (os.path.isfile(path) and os.path.normcase(os.path.abspath(path)) != declared_abs
                and playbook_side(path) == "mutual" and os.path.basename(path) not in named):
            named.add(os.path.basename(path))
            problems.append(f"accelerator.yaml ships the mutual playbook {src!r}, which is not the declared "
                            f"standard ({declared!r}); name the standard only through '{STANDARD_TOKEN}'")
    return problems


def standard_name(practice):
    """The declared standard's name as the package shows it (its title, with its version), or None."""
    practice_dir = os.path.join(ROOT, "practices", practice)
    declared = standard_source(yaml.safe_load(accelerator_text(practice_dir)))
    if declared is None:
        return None
    with open(os.path.join(practice_dir, "topics.yaml"), encoding="utf-8") as f:
        sides = {t["id"]: set(t.get("sides", [])) for t in yaml.safe_load(f)["topics"] if t.get("status") != "retired"}
    with open(os.path.join(ROOT, declared), encoding="utf-8") as f:
        return render_word_playbook.word_name(playbook_parse.parse(f.read(), sides))


# ---------- generated references ----------
def generate_topic_files(practice_dir, gen_dir):
    with open(os.path.join(practice_dir, "topics.yaml"), encoding="utf-8") as f:
        cat = yaml.safe_load(f)
    ids = [t["id"] for t in cat["topics"]]
    if len(ids) != len(set(ids)):
        raise GateFailure("topics.yaml has duplicate ids")
    for t in cat["topics"]:
        for k in ("id", "title", "question", "sides", "default_priority"):
            if k not in t:
                raise GateFailure(f"topic {t.get('id')} missing {k}")
    write(os.path.join(gen_dir, "topics.json"), json.dumps(cat, ensure_ascii=False, indent=1))
    lines = [f"# {cat['practice'].upper()} review checklist (topic catalogue v{cat['version']})", "",
             "Evaluate every topic that applies to the review side. Use the topic id in the edit plan "
             "(`topic`) and in the review result.", "",
             "| Topic id | Topic | Decide | Look for | Sides | Default priority |", "|---|---|---|---|---|---|"]
    for t in cat["topics"]:
        if t.get("status") == "retired":
            continue
        lines.append(f"| `{t['id']}` | {t['title']} | {t['question']} | {', '.join(t.get('look_for', []))} | "
                     f"{', '.join(t['sides'])} | {t['default_priority']} |")
    write(os.path.join(gen_dir, "review-checklist.md"), "\n".join(lines) + "\n")
    return cat


# ---------- skills ----------
def check_model_language(parsed, status, label):
    """Model-language completeness (design 5.7-14): fails a release build, warns on any other status."""
    level, msg = gates.model_language_gate(parsed, status, label)
    if level == "fail":
        raise GateFailure(f"model language ({status}): {msg}")
    if level == "warn":
        log(f"  WARNING: {msg}")
    return level


def assemble_skill(spec, gen_dir, out_dir, version=None):
    """Copy one skill and its engines/references/assets; version = the accelerator's version, stamped into it."""
    dst = os.path.join(out_dir, spec["name"])
    if os.path.exists(dst):
        shutil.rmtree(dst)
    shutil.copytree(os.path.join(ROOT, spec["source"]), dst,
                    ignore=shutil.ignore_patterns("__pycache__", "*.pyc", ".*"))
    if spec.get("engines"):
        os.makedirs(os.path.join(dst, "scripts"), exist_ok=True)
        for e in spec["engines"]:
            shutil.copy2(os.path.join(ENGINES, e + ".py"), os.path.join(dst, "scripts", e + ".py"))
    for kind in ("references", "assets"):
        for item in spec.get(kind, []):
            src, name = (item["from"], item["as"]) if isinstance(item, dict) else (item, os.path.basename(item))
            src_path = os.path.join(gen_dir, src[len("generated/"):]) if src.startswith("generated/") \
                else os.path.join(ROOT, src)
            os.makedirs(os.path.join(dst, kind), exist_ok=True)
            shutil.copy2(src_path, os.path.join(dst, kind, name))
    if version is not None:
        gates.stamp_version(dst, version)
    return dst


def zip_dir(src_dir, zip_path, arc_prefix=""):
    if os.path.exists(zip_path):
        os.remove(zip_path)
    with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED) as z:
        for dp, dn, fn in os.walk(src_dir):
            dn.sort()
            for f in sorted(fn):
                full = os.path.join(dp, f)
                rel = os.path.relpath(full, src_dir).replace("\\", "/")
                z.write(full, (arc_prefix + rel) if arc_prefix else rel)
    return zip_path


# ---------- icons (placeholder; stdlib PNG writer) ----------
def png(path, w, h, pixel):
    raw = b"".join(b"\x00" + b"".join(struct.pack("BBBB", *pixel(x, y)) for x in range(w)) for y in range(h))

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)
    data = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)) + \
        chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")
    with open(path, "wb") as f:
        f.write(data)


def make_icons(folder):
    navy, white, clear = (0x1F, 0x38, 0x64, 255), (255, 255, 255, 255), (0, 0, 0, 0)

    def color(x, y):  # navy tile, white page with three text lines and a red tracked line
        if 56 <= x < 136 and 36 <= y < 156:
            if 70 <= x < 122 and y in range(60, 66):
                return (0xC0, 0x00, 0x00, 255)
            if 70 <= x < 122 and (y in range(80, 86) or y in range(100, 106) or y in range(120, 126)):
                return navy
            return white
        return navy

    def outline(x, y):  # white page outline on transparent
        inside = 8 <= x < 24 and 4 <= y < 28
        edge = inside and (x in (8, 23) or y in (4, 27))
        line = 11 <= x < 21 and y in (11, 16, 21)
        return white if edge or line else clear
    png(os.path.join(folder, "color.png"), 192, 192, color)
    png(os.path.join(folder, "outline.png"), 32, 32, outline)


# ---------- plugin ----------
FINAL_VERSION_RE = re.compile(r"^(\d+)\.(\d+)\.(\d+)$")
RC_VERSION_RE = re.compile(r"^(\d+)\.0\.0-rc\.(\d+)$")


def manifest_version(version):
    """The Teams manifest version (major.minor.patch, numbers only) for an accelerator version, ordered so that every
    release candidate sorts above the uploads before it and below its final release: '1.0.0-rc.N' -> '0.99.N',
    '1.0.0' -> '1.0.0' (uploads before were 0.1.x). Any other pre-release shape fails the build rather than collide."""
    if FINAL_VERSION_RE.match(version):
        return ".".join(str(int(n)) for n in version.split("."))
    m = RC_VERSION_RE.match(version)
    if m and int(m.group(1)) >= 1:
        return f"{int(m.group(1)) - 1}.99.{int(m.group(2))}"
    raise GateFailure(f"accelerator.yaml version {version!r} has no manifest version: use <major>.<minor>.<patch> or "
                      "<major>.0.0-rc.<n> (major 1 or more)")


def build_plugins(acc, skill_dirs, t0, topic_ids):
    # lint again: tests ran in between, and what ships is what must pass
    problems = [f"{os.path.basename(d)}: {r}: {m}" for d in skill_dirs
                for r, m in gates.lint_skill(d, topic_ids, str(acc["version"]))]
    if problems:
        raise GateFailure("lint before packaging:\n    " + "\n    ".join(problems))
    p = acc["plugin"]
    pkg = p["package"]
    version = manifest_version(str(acc["version"]))
    plug = os.path.join(t0, "plugin")
    if os.path.exists(plug):
        shutil.rmtree(plug)
    os.makedirs(os.path.join(plug, "skills"))
    for d in skill_dirs:
        shutil.copytree(d, os.path.join(plug, "skills", os.path.basename(d)))
    make_icons(plug)
    manifest = {
        "$schema": "https://developer.microsoft.com/json-schemas/teams/v1.30/MicrosoftTeams.schema.json",
        "manifestVersion": "1.30",
        "version": version,
        "id": str(uuid.uuid5(uuid.NAMESPACE_URL, f"https://spaarke.com/accelerators/{pkg}")),
        "developer": {"name": p["developer"]["name"], "websiteUrl": p["developer"]["website"],
                      "privacyUrl": p["developer"]["privacy"], "termsOfUseUrl": p["developer"]["terms"]},
        "name": {"short": p["name_short"], "full": p["name_full"]},
        "description": {"short": p["description_short"], "full": " ".join(p["description_full"].split())},
        "icons": {"color": "color.png", "outline": "outline.png"},
        "accentColor": p["accent_color"],
        "agentSkills": [{"folder": f"./skills/{os.path.basename(d)}"} for d in skill_dirs],
    }
    write(os.path.join(plug, "manifest.json"), json.dumps(manifest, indent=2))
    problems = gates.lint_plugin(os.path.join(plug, "manifest.json"))
    if problems:
        raise GateFailure("plugin gate: " + "; ".join(f"{r}: {m}" for r, m in problems))
    cowork_zip = zip_dir(plug, os.path.join(t0, f"{pkg}.zip"))

    claude = os.path.join(t0, "claude-plugin", pkg)
    if os.path.exists(os.path.dirname(claude)):
        shutil.rmtree(os.path.dirname(claude))
    os.makedirs(os.path.join(claude, ".claude-plugin"))
    shutil.copytree(os.path.join(plug, "skills"), os.path.join(claude, "skills"))
    write(os.path.join(claude, ".claude-plugin", "plugin.json"), json.dumps({  # semver: the skills' own version
        "name": pkg, "version": str(acc["version"]), "description": p["description_short"],
        "author": {"name": p["developer"]["name"], "url": p["developer"]["website"]},
        "homepage": p["developer"]["website"], "license": "Proprietary"}, indent=2))
    claude_zip = zip_dir(claude, os.path.join(t0, f"{pkg}-claude-format.zip"))
    return manifest, [cowork_zip, claude_zip]


REPO = os.path.dirname(os.path.dirname(ROOT))
COPILOT_GUARD = os.path.join(REPO, "scripts", "quality", "check-copilot-packages.py")


PRODUCT_STATUSES = ("release-candidate", gates.RELEASE_STATUS)  # accelerator.yaml status: named and checked as product


def practice_has_evals(practice_dir, status):
    """True when the practice has an evals/ folder (corpus builder + local end-to-end). A practice without one
    (Legal Hold today) builds only as mvp-test: a release-candidate or release must carry its evals."""
    if os.path.isdir(os.path.join(practice_dir, "evals")):
        return True
    if status in PRODUCT_STATUSES:
        raise GateFailure(f"{os.path.basename(practice_dir)}: status {status} needs an evals/ folder "
                          "(build_corpus.py + run_local_e2e.py); only an mvp-test practice may build without one")
    return False


def copilot_guard(package, product=False, register=None):
    """Run the Copilot registration guard (.claude/constraints/copilot-tenant.md, R3/R4) on one built package.

    Returns (passed, lines). R4 asks for the app id's register row before an upload, not before a build, so the
    caller decides whether a failure stops the build (a build for upload) or is only recorded."""
    if not os.path.isfile(COPILOT_GUARD):
        return False, [f"guard not found: {COPILOT_GUARD}"]
    args = [sys.executable, "-B", COPILOT_GUARD, "--root", REPO, "--package", package]
    args += (["--product"] if product else []) + (["--register", register] if register else [])
    p = subprocess.run(args, capture_output=True, text=True, encoding="utf-8", errors="replace", env=child_env())
    return p.returncode == 0, [ln for ln in (p.stdout + p.stderr).strip().splitlines() if ln.strip()]


def child_env():
    """The environment of a child Python run: no __pycache__ in assembled skills, and UTF-8 output whatever the
    console's code page (a cp437 or cp1252 console otherwise made the child write bytes the build cannot decode)."""
    return dict(os.environ, PYTHONDONTWRITEBYTECODE="1", PYTHONIOENCODING="utf-8")


def run_py(args, label):
    log(f"  - {label}")
    p = subprocess.run([sys.executable, "-B", *args], capture_output=True, text=True, encoding="utf-8",
                       errors="replace", env=child_env())
    tail = (p.stdout + p.stderr).strip().splitlines()[-6:]
    if p.returncode != 0:
        raise GateFailure(f"{label} failed:\n    " + "\n    ".join(tail))
    return tail


def main(argv=None):
    ap = argparse.ArgumentParser(description="Assemble, gate and package one practice accelerator.")
    ap.add_argument("--practice", required=True)
    ap.add_argument("--out", default=os.path.join(BUILD, "out"))
    ap.add_argument("--skip-tests", action="store_true")
    ap.add_argument("--regen-corpus", action="store_true")
    ap.add_argument("--for-upload", action="store_true",
                    help="the plugin zip is going to the tenant: fail unless the Copilot registration guard passes")
    a = ap.parse_args(argv)
    practice_dir = os.path.join(ROOT, "practices", a.practice)
    text = accelerator_text(practice_dir)
    acc = yaml.safe_load(text)
    out = os.path.join(a.out, a.practice)
    gen, t0 = os.path.join(out, "generated"), os.path.join(out, "t0")
    for d in (gen, t0):
        os.makedirs(d, exist_ok=True)
    results = {"practice": a.practice, "version": acc["version"], "gates": {}}
    try:
        bad_status = gates.status_problem(acc.get("status"), f"practices/{a.practice}/accelerator.yaml")
        if bad_status:
            raise GateFailure(bad_status)
        bad_standard = standard_problems(practice_dir, acc, text)
        if bad_standard:
            raise GateFailure("standard: " + "; ".join(bad_standard))
        if standard_source(acc):
            results["standard"] = standard_source(acc)
            log(f"  standard: {standard_source(acc)}")
        acc = resolve_standard(acc)
        manifest_version(str(acc["version"]))  # an unmappable version fails before anything is built
        log(f"[1/8] topic catalogue ({a.practice})")
        cat = generate_topic_files(practice_dir, gen)
        topic_sides = {t["id"]: set(t["sides"]) for t in cat["topics"] if t.get("status") != "retired"}
        topic_ids = set(topic_sides)

        log("[2/8] playbooks: validate against the catalogue, render for Word")
        wp_dir = os.path.join(t0, "word-playbooks")
        os.makedirs(wp_dir, exist_ok=True)
        rendered = []
        for pb in acc.get("playbooks", []):
            with open(os.path.join(ROOT, pb["source"]), encoding="utf-8") as f:
                text = f.read()
            try:
                parsed = playbook_parse.parse(text, topic_sides)
            except playbook_parse.FormatError as ex:
                raise GateFailure(f"{pb['source']}: " + "; ".join(ex.args[0])) from None
            log(f"  - {pb['source']}: {len(parsed['topics'])} topics, silent {parsed['silent_topics']}")
            if not pb.get("sample"):  # a sample customer playbook is not a standard we ship
                check_model_language(parsed, acc.get("status"), pb["source"])
            # Word copy: Microsoft's four-column shape (design §5.3, OD-39), checked like
            # create-playbook's verify-playbook.py.
            word_path = render_word_playbook.render_table(parsed, cat, os.path.join(wp_dir, pb["word"]))
            problems = render_word_playbook.check_table(word_path, parsed, cat)
            if problems:
                raise GateFailure(f"{pb['word']}: " + "; ".join(problems))
            rendered.append(word_path)
        results["gates"]["topic-alignment"] = "ok"

        log("[3/8] eval corpus")
        has_evals = practice_has_evals(practice_dir, acc.get("status"))
        if not has_evals:
            log("  - none: this practice has no evals/ folder (allowed only for an mvp-test practice)")
        else:
            corpus = os.path.join(practice_dir, "evals", "corpus")
            if a.regen_corpus or not os.path.isdir(corpus) or not os.listdir(corpus):
                run_py([os.path.join(practice_dir, "evals", "build_corpus.py"), corpus], "build_corpus.py")

        log("[4/8] assemble skills")
        skills_out = os.path.join(t0, "skills")
        os.makedirs(skills_out, exist_ok=True)
        version = str(acc["version"])
        skill_dirs = [assemble_skill(s, gen, skills_out, version) for s in acc["skills"]]

        log("[5/8] lint gates")
        all_problems = []
        for d in skill_dirs:
            probs = gates.lint_skill(d, topic_ids, version)
            files = sum(len(fn) for _, _, fn in os.walk(d)) - 1
            log(f"  - {os.path.basename(d)}: {files} companion files, {len(probs)} problem(s)")
            all_problems += [f"{os.path.basename(d)}: {r}: {m}" for r, m in probs]
        if all_problems:
            raise GateFailure("lint:\n    " + "\n    ".join(all_problems))
        results["gates"]["lint"] = "ok"

        if not a.skip_tests:
            log("[6/8] tests")
            results["gates"]["engine-tests"] = run_py(
                ["-m", "unittest", "discover", "-s", os.path.join(ENGINES, "tests")], "engine tests")[-1]
            results["gates"]["gate-tests"] = run_py(
                ["-m", "unittest", "discover", "-s", os.path.join(BUILD, "tests")], "gate tests")[-1]
            log("[7/8] local end-to-end")
            if has_evals:
                e2e = os.path.join(out, "e2e")
                run_py([os.path.join(practice_dir, "evals", "run_local_e2e.py"),
                        os.path.join(skill_dirs[0], "scripts"), e2e], "run_local_e2e.py (shipped scripts)")
                results["gates"]["e2e"] = "ok"
            else:
                log("  - none: no evals for this practice")
                results["gates"]["e2e"] = "none (practice has no evals; mvp-test only)"
        else:
            log("[6-7/8] tests SKIPPED (--skip-tests)")
            results["gates"]["tests"] = "skipped"

        log("[8/8] package")
        # in_plugin: false = a personal skill (OneDrive folder or single-skill upload), zipped but not in the plugin
        plugin_dirs = [d for s, d in zip(acc["skills"], skill_dirs) if s.get("in_plugin", True)]
        results["personal_skills"] = [os.path.basename(d) for d in skill_dirs if d not in plugin_dirs]
        skill_zips = [zip_dir(d, d + ".zip", arc_prefix=os.path.basename(d) + "/") for d in skill_dirs]
        if "plugin" not in acc:
            # A practice with no plugin section (Legal Hold) ships personal skills only; nothing to register (R4).
            log("  - no plugin: this practice ships personal skills only")
            manifest, zips = None, []
            results["copilot_guard"] = {"passed": True, "for_upload": a.for_upload, "output": ["no plugin built"]}
        else:
            manifest, zips = build_plugins(acc, plugin_dirs, t0, topic_ids)

        # Copilot registration guard on the plugin zip (zips[0]), when there is one. A build whose status is mvp-test is a test build: its
        # name carries "test" (R3); release-candidate and release are product and carry none. Recorded on every build; it stops only a build for upload, because R4 asks for the
        # register row before the upload, not before the build.
        passed, lines = (True, []) if not zips else copilot_guard(zips[0], product=acc.get("status") in PRODUCT_STATUSES)
        if zips:
            results["copilot_guard"] = {"passed": passed, "for_upload": a.for_upload, "output": lines}
        log(f"  - Copilot registration guard: {'pass' if passed else 'FAIL'}"
            + ("" if passed or a.for_upload else " (recorded; not uploadable until it passes)"))
        for ln in lines if not passed else []:
            log(f"      {ln}")
        if a.for_upload and not passed:
            raise GateFailure("Copilot registration guard (--for-upload): fix the findings above, or send the "
                              "register row to the AI coordination session (spaarke-ai-platform-consolidation-r1) first (R4)")
    except GateFailure as ex:
        log(f"\nBUILD FAILED: {ex}")
        return 1

    outputs = zips + skill_zips + rendered
    results.update({
        "built_at": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "git_commit": subprocess.run(["git", "rev-parse", "--short", "HEAD"], capture_output=True, text=True,
                                     cwd=ROOT).stdout.strip() or None,
        "plugin": None if manifest is None else
                  {"id": manifest["id"], "version": manifest["version"], "skills": [s["folder"] for s in manifest["agentSkills"]]},
        "topic_catalogue": cat["version"],
        "outputs": {os.path.relpath(o, out).replace("\\", "/"): sha256(o) for o in outputs},
    })
    write(os.path.join(out, "manifest.json"), json.dumps(results, indent=2))
    log("\nBUILD OK" + ("" if results["copilot_guard"]["passed"] else
                        " (NOT UPLOADABLE: the Copilot registration guard failed; see above. Do not upload this "
                        "plugin zip; rebuild with --for-upload once the findings are fixed)"))
    for o in outputs:
        log(f"  {os.path.relpath(o, out)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
