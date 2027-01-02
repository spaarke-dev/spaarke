"""gates.py - build-time lint for assembled skill folders and plugins (design §5.5, gate 3).

Each rule has a must-fire and a must-not-fire test in build/tests/test_gates.py.
Build-time only (uses PyYAML); never shipped in a skill.
"""
import ast
import json
import os
import re

import yaml

SPEC_KEYS = {"name", "description", "license", "compatibility", "metadata", "allowed-tools"}
NAME_RE = re.compile(r"^[a-z0-9]+(-[a-z0-9]+)*$")
SPAARKE_NAME_RE = re.compile(r"^spaarke(-[a-z0-9]+)+$")  # R3; same pattern as scripts/quality/check-copilot-packages.py
MAX_COMPANIONS, MAX_FILE, MAX_TOTAL = 20, 5 * 1024 * 1024, 10 * 1024 * 1024
MAX_PLUGIN_SKILLS = 20
# Microsoft: SKILL.md under 20,000 characters (required for declarative-agent skills, recommended for Copilot Chat;
# not listed in the Cowork plugin validation rules). Kept as a precaution: whether the admin-center upload enforces it
# is unconfirmed (it refused probe v0.6 too, whose SKILL.md files were all under 20,000; the 0.x version is the
# likelier cause, 2026-11-27).
MAX_SKILL_MD_CHARS = 20_000
# Legal for Cowork / Word legal plugin skill names we must not collide with (design §5.7-1)
RESERVED_NAMES = {"review-contract", "edit-contract", "draft-new-contract", "summarize-redlines", "create-playbook",
                  "extract-obligations-and-deadlines", "legal-reasoning", "triage-nda", "legal-research"}
TRADEMARKS = re.compile(r"microsoft|copilot|claude|anthropic|ledes|openai|gpt", re.I)
# home-directory and drive paths; a drive path needs two segments so regexes like "topic:\s*" don't match
HOST_PATHS = re.compile(r"~/\.claude|\.claude/|(?<![A-Za-z0-9])[A-Za-z]:\\{1,2}[\w .-]+\\{1,2}[\w .-]+|/Users/|/home/")
# every practice prefix we use or plan (design §8.3), so another practice's ids are checked too
PRACTICE_PREFIXES = {"nda", "lh", "msa", "svc", "lic", "dpa", "intake", "invoice", "cre", "employment", "patent"}
FILE_EXT = r"docx|docm|dotx|md|json|ya?ml|pdf|html?|txt|py|zip|xlsx?|csv|pptx|png|jpe?g|eml|msg|rtf"
REF_RE = re.compile(r"(?<![\w/-])((?:scripts|references|assets)/[A-Za-z0-9_.\-/]+[A-Za-z0-9_])")
PATTERN_TAIL_RE = re.compile(r"[-._/][<*{]")  # REF_RE stopped at a placeholder: 'references/baseline-<side>.md'
CMD_RE = re.compile(r"python\s+scripts/([A-Za-z0-9_]+\.py)([^\n`]*)")
TEXT_EXT = {".md", ".py", ".json", ".html", ".txt", ".yaml", ".yml"}


def topic_re(topic_ids):
    prefixes = PRACTICE_PREFIXES | {t.split(".")[0] for t in topic_ids}
    return re.compile(r"\b(?:%s)\.(?!(?:%s)\b)[a-z0-9]+(?:-[a-z0-9]+)*\b" % ("|".join(sorted(prefixes)), FILE_EXT))


def read_frontmatter(skill_md):
    text = _read(skill_md)
    m = re.match(r"^---\r?\n(.*?)\r?\n---\r?\n(.*)$", text, re.S)
    if not m:
        return None, text
    return yaml.safe_load(m.group(1)) or {}, m.group(2)


def _read(path):
    with open(path, encoding="utf-8", errors="replace") as f:
        return f.read()


def _files(root):
    for dp, dn, fn in os.walk(root):
        for d in dn:
            yield os.path.join(dp, d), True
        for f in fn:
            yield os.path.join(dp, f), False


VERSION_TOKEN = "{{version}}"  # in a skill's source text: the build writes the accelerator's version there
ENGINE_VERSION_RE = re.compile(r'^VERSION = "([^"]*)"', re.M)  # review_visuals.py: shown in dashboard footers
STAMPED_EXT = {".md", ".html", ".txt"}


SELF_VERSION_RE = r"(?<![\w-]){name} v(\d+(?:\.\d+)*(?:-[0-9A-Za-z]+(?:\.[0-9A-Za-z]+)*)?)"  # '<skill> v<x>'


def _version_problems(folder, fm, version):
    """version-stamp: the built skill shows the accelerator's version and no other (one version stamp per release):
    metadata.version, no unreplaced token, the review_visuals footer, and every '<skill name> v<x>' in its text."""
    out = []
    shown = (fm.get("metadata") or {}).get("version") if isinstance(fm.get("metadata"), dict) else None
    if str(shown) != version:
        out.append(("version-stamp", f"SKILL.md metadata.version is {shown!r}, the accelerator version is {version!r}"))
    name = str(fm.get("name") or os.path.basename(os.path.normpath(folder)))
    self_version = re.compile(SELF_VERSION_RE.format(name=re.escape(name)))
    for path, is_dir in _files(folder):
        if is_dir:
            continue
        rel = os.path.relpath(path, folder)
        ext = os.path.splitext(path)[1].lower()
        if ext in STAMPED_EXT and VERSION_TOKEN in _read(path):
            out.append(("version-stamp", f"{rel} still holds the unreplaced token {VERSION_TOKEN}"))
        if ext in STAMPED_EXT:
            for other in sorted({m.group(1) for m in self_version.finditer(_read(path))} - {version}):
                out.append(("version-stamp", f"{rel} names the skill as '{name} v{other}', the accelerator version "
                                             f"is {version!r}"))
        if os.path.basename(path) == "review_visuals.py":
            m = ENGINE_VERSION_RE.search(_read(path))
            if m and m.group(1) != version:
                out.append(("version-stamp", f"{rel} shows VERSION {m.group(1)!r}, the accelerator version is "
                                             f"{version!r}"))
    return out


def stamp_version(folder, version):
    """Write the accelerator's version into an assembled skill: the {{version}} token in its text files, the SKILL.md
    metadata.version line, and the VERSION constant of a copied review_visuals.py. accelerator.yaml `version` is the
    only place a version is written by hand."""
    for path, is_dir in _files(folder):
        if is_dir:
            continue
        ext = os.path.splitext(path)[1].lower()
        name = os.path.basename(path)
        if ext not in STAMPED_EXT and name != "review_visuals.py":
            continue
        with open(path, encoding="utf-8", newline="") as f:  # newline="": keep the file's line endings
            text = f.read()
        new = text.replace(VERSION_TOKEN, version)
        if name == "review_visuals.py":
            new = ENGINE_VERSION_RE.sub(lambda m: f'VERSION = "{version}"', new, count=1)
        elif name == "SKILL.md":
            m = re.match(r"^(---\r?\n)(.*?)(\r?\n---\r?\n.*)$", new, re.S)
            if m:
                head = re.sub(r"(?m)^([ \t]+version:)[ \t]*[^\r\n]*", lambda mm: f"{mm.group(1)} {version}", m.group(2), count=1)
                new = m.group(1) + head + m.group(3)
        if new != text:
            with open(path, "w", encoding="utf-8", newline="") as f:
                f.write(new)


def lint_skill(folder, topic_ids, version=None):
    """Return a list of (rule, message) for one assembled skill folder.

    version = the accelerator's version: when given, the built skill must show exactly that (rule version-stamp)."""
    out = []
    add = lambda rule, msg: out.append((rule, msg))  # noqa: E731
    skill_md = os.path.join(folder, "SKILL.md")
    if not os.path.isfile(skill_md):
        return [("skill-md", "SKILL.md missing")]
    fm, body = read_frontmatter(skill_md)
    if fm is None:
        return [("frontmatter", "SKILL.md has no YAML frontmatter")]

    extra = set(fm) - SPEC_KEYS
    if extra:
        add("frontmatter-keys", f"keys outside the Agent Skills spec: {sorted(extra)}")
    name = str(fm.get("name", ""))
    if not name or not NAME_RE.match(name) or len(name) > 64:
        add("name-format", f"name {name!r} must be lowercase letters, digits and hyphens, <= 64 chars")
    if name and not SPAARKE_NAME_RE.match(name):
        add("name-prefix", f"name {name!r} must start with 'spaarke-' (Copilot registration rule R3, "
                           ".claude/constraints/copilot-tenant.md)")
    if name != os.path.basename(os.path.normpath(folder)):
        add("name-folder", f"name {name!r} differs from folder {os.path.basename(folder)!r}")
    if name in RESERVED_NAMES:
        add("name-collision", f"name {name!r} collides with a Microsoft legal skill")
    if TRADEMARKS.search(name):
        add("trademark", f"name {name!r} contains an upstream trademark")
    # Cowork's OneDrive folder loader shows block scalars (">-", "|") and quotes literally (L22).
    raw = re.search(r"^description:[ \t]*(.*)$", _read(skill_md), re.M)
    if raw and (not raw.group(1).strip() or raw.group(1).lstrip()[0] in ">|'\""):
        add("description-plain", "description must be one plain line (no >- / | block, no quotes)")
    desc = str(fm.get("description", ""))
    if not desc or len(desc) > 1024:
        add("description-length", f"description is {len(desc)} chars (1..1024)")
    md_chars = len(_read(skill_md))
    if md_chars > MAX_SKILL_MD_CHARS:
        add("skill-md-size", f"SKILL.md is {md_chars:,} chars (<= {MAX_SKILL_MD_CHARS:,}); move detail to references/")
    if not re.search(r"\bUse (for|when)\b", desc):
        add("description-triggers", "description has no 'Use for ...' trigger phrases")
    if "Do NOT use for" not in desc:
        add("description-routing", "description has no 'Do NOT use for ...' line")
    # D-A13 (owner 2026-12-05): Legal for Cowork is off for Spaarke users, so a description never sends the user to
    # one of its skills; exclude the task and say "outside this skill" (or name the Spaarke skill) instead.
    handoffs = sorted(n for n in RESERVED_NAMES if re.search(r"(?<![\w-])%s(?![\w-])" % re.escape(n), desc))
    if handoffs:
        add("description-handoff", f"description names Microsoft legal skill(s) {handoffs}; Legal for Cowork is off "
                                   "for Spaarke users (D-A13), so say 'outside this skill' instead")
    if "compatibility" in fm and len(str(fm["compatibility"])) > 500:
        add("compatibility-length", "compatibility exceeds 500 chars")
    md = fm.get("metadata", {})
    if md is not None and (not isinstance(md, dict) or any(isinstance(v, (dict, list)) for v in md.values())):
        add("metadata-flat", "metadata must be a map of flat string values")
    if not fm.get("license"):
        add("license", "license missing (Spaarke content: Proprietary)")

    topic_pat = topic_re(topic_ids)
    md_texts = {"SKILL.md": body}
    companions, total = 0, 0
    for path, is_dir in _files(folder):
        base = os.path.basename(path)
        if base.startswith(".") or base == "__pycache__" or base.endswith(".pyc"):
            add("hidden-files", f"hidden or generated file {os.path.relpath(path, folder)}")
        if is_dir:
            continue
        size = os.path.getsize(path)
        total += size
        if os.path.abspath(path) != os.path.abspath(skill_md):
            companions += 1
        if size > MAX_FILE:
            add("file-size", f"{os.path.relpath(path, folder)} is {size} bytes (> 5 MB)")
        ext = os.path.splitext(path)[1].lower()
        if ext in TEXT_EXT:
            text = _read(path)
            if HOST_PATHS.search(text):
                add("host-paths", f"{os.path.relpath(path, folder)} contains a host-specific path "
                                  f"({HOST_PATHS.search(text).group(0)!r})")
            if ext == ".py":
                continue  # code identifiers like "nda.something" are not topic references; help texts name examples
            if os.path.abspath(path) != os.path.abspath(skill_md):
                md_texts[os.path.relpath(path, folder)] = text  # every shipped text is checked for missing references
            for m in topic_pat.finditer(text):
                if m.group(0) not in topic_ids:
                    add("topic-ids", f"{os.path.relpath(path, folder)} uses unknown topic id {m.group(0)}")
    if companions > MAX_COMPANIONS:
        add("file-count", f"{companions} companion files (> {MAX_COMPANIONS})")
    if total > MAX_TOTAL:
        add("total-size", f"skill is {total} bytes (> 10 MB)")

    if not os.path.isfile(os.path.join(folder, "references", "guardrails.md")):
        add("guardrails", "references/guardrails.md missing")
    if "guardrails.md" not in body:
        add("guardrails", "SKILL.md does not point to references/guardrails.md")
    # No disclaimer rule: the owner rejected disclaimers in outputs (the user knows they are using an AI tool).

    if version is not None:
        out.extend(_version_problems(folder, fm, version))

    # every scripts/, references/ or assets/ path named in the skill's text files (SKILL.md and every Markdown, HTML,
    # text, JSON or YAML file it ships; not the scripts, whose help texts name example paths) must be in the skill; a
    # pattern such as references/baseline-<side>.md is not a path
    for src, text in md_texts.items():
        refs = {m.group(1) for m in REF_RE.finditer(text) if not PATTERN_TAIL_RE.match(text, m.end())}
        for ref in sorted(refs):
            if "<" in ref or "*" in ref:
                continue
            if not os.path.exists(os.path.join(folder, ref)):
                add("missing-reference", f"{src} refers to {ref}, which is not in the skill")

    scripts = os.path.join(folder, "scripts")
    for script, args in CMD_RE.findall(body):  # SKILL.md commands must match the scripts' real CLIs
        path = os.path.join(scripts, script)
        if not os.path.isfile(path):
            continue  # reported by missing-reference
        src = _read(path)
        for flag in re.findall(r"(?<![\w-])(--[a-z][a-z0-9-]*)", args):
            if f'"{flag}"' not in src:
                add("cli-drift", f"SKILL.md runs scripts/{script} with {flag}, which the script does not accept")
    if os.path.isdir(scripts):
        local = {f[:-3] for f in os.listdir(scripts) if f.endswith(".py")}
        for f in os.listdir(scripts):
            if not f.endswith(".py"):
                continue
            tree = ast.parse(_read(os.path.join(scripts, f)))
            for node in ast.walk(tree):
                mods = []
                if isinstance(node, ast.Import):
                    mods = [a.name.split(".")[0] for a in node.names]
                elif isinstance(node, ast.ImportFrom) and node.module:
                    mods = [node.module.split(".")[0]]
                for mod in mods:
                    if mod in ALLOWED_IMPORTS or mod in local:
                        continue
                    add("script-imports", f"scripts/{f} imports {mod!r}: not stdlib, lxml or a sibling script")
    return out


ALLOWED_IMPORTS = {
    "argparse", "ast", "collections", "copy", "csv", "datetime", "decimal", "importlib", "io", "json", "math",
    "os", "platform", "posixpath", "re", "shutil", "string", "sys", "tempfile", "textwrap", "typing",
    "unicodedata", "zipfile", "lxml",
}


def lint_plugin(manifest_path):
    out = []
    m = json.loads(_read(manifest_path))
    root = os.path.dirname(manifest_path)
    skills = m.get("agentSkills", [])
    if not skills or len(skills) > MAX_PLUGIN_SKILLS:
        out.append(("plugin-skill-count", f"{len(skills)} skills (1..{MAX_PLUGIN_SKILLS})"))
    for s in skills:
        if not os.path.isfile(os.path.join(root, s.get("folder", ""), "SKILL.md")):
            out.append(("plugin-skill-folder", f"{s.get('folder')} has no SKILL.md"))
    for k in ("id", "version", "developer", "name", "description", "icons"):
        if k not in m:
            out.append(("plugin-manifest", f"manifest missing {k!r}"))
    for k in ("color", "outline"):
        if not os.path.isfile(os.path.join(root, m.get("icons", {}).get(k, "-"))):
            out.append(("plugin-icons", f"icon {k} missing"))
    if len(m.get("name", {}).get("short", "")) > 30:
        out.append(("plugin-manifest", "name.short exceeds 30 chars"))
    if len(m.get("description", {}).get("short", "")) > 80:
        out.append(("plugin-manifest", "description.short exceeds 80 chars"))
    if len(m.get("description", {}).get("full", "")) > 4000:
        out.append(("plugin-manifest", "description.full exceeds 4000 chars"))
    return out


# ---------------------------------------------------------------- model-language completeness (release gate)
RELEASE_STATUS = "release"  # accelerator.yaml status; every other status (mvp-test, release-candidate) only warns
STATUSES = ("mvp-test", "release-candidate", RELEASE_STATUS)  # the closed set of accelerator.yaml statuses


def status_problem(status, label="accelerator.yaml"):
    """None when status is one of STATUSES, else why the build must stop (a typo must never pass as a non-release)."""
    if status in STATUSES:
        return None
    return f"{label}: status {status!r} is not one of {', '.join(STATUSES)}"


def model_language_gaps(parsed):
    """Topic ids of a parsed playbook (playbook_parse.parse output) with no model language that are not marked
    'Model language: n/a' on purpose. Catalogue topics the playbook is silent on have none either, so they count."""
    gaps = [t["id"] for t in parsed["topics"] if not t.get("model_language") and not t.get("model_language_na")]
    return gaps + list(parsed.get("silent_topics", []))  # silent topics are never among the playbook's topics


def model_language_gate(parsed, status, label):
    """Design rule 5.7-14 needs wording to quote: every non-retired topic has model language or says n/a.

    Returns (level, message): level 'ok' (message None), 'warn' (the build continues) or 'fail'. A playbook of an
    accelerator whose status is 'release' fails the build; mvp-test and release-candidate print the warning and go on;
    a status outside STATUSES fails."""
    bad = status_problem(status, label)
    if bad:
        return "fail", bad
    gaps = model_language_gaps(parsed)
    if not gaps:
        return "ok", None
    total = len(parsed["topics"]) + len(parsed.get("silent_topics", []))
    msg = (f"{label}: model language missing on {len(gaps)} of {total} topics "
           f"(write it, or 'Model language: n/a' where none is meant): {', '.join(gaps)}")
    return ("fail" if status == RELEASE_STATUS else "warn"), msg


# ---------------------------------------------------------------- package gates (build_package.py)
MAX_PACKAGE_PATH = 200       # characters, counted from the zip root's parent ("Documents/..."), OneDrive adds more
MAX_CUSTOM_INSTRUCTION = 1500
KNOWLEDGE_TREE = "Cowork/Playbooks"   # playbooks, review method, Start here
SKILLS_TREE = "Cowork/Skills"
FORBIDDEN_IN_PACKAGE = re.compile(r"answer[- ]?key|corteva|\brpx\b|helios", re.I)


def lint_package(root, prefix, custom_instruction=None, allowed_duplicates=(), scan_text=False):
    """Gate for one package folder (one zip, checked on its own). Returns a list of (rule, message).

    path-length      no file path (prefix + path inside the package) exceeds 200 characters;
    unique-names     no two files under Cowork/Playbooks/ share a file name, and none of them shares a name with a
                     file under Cowork/Skills/ (Word finds files by name, anywhere in OneDrive). Skill folders repeat
                     SKILL.md, guardrails.md and so on among themselves by design. allowed_duplicates = names a
                     package deliberately repeats (a decoy). A package with neither tree is checked on all of
                     its files;
    custom-instruction  the custom instruction text is at most 1,500 characters;
    forbidden        no file name (and, with scan_text, no .docx text) mentions an answer key, Corteva, RPX or Helios;
    unreadable       (scan_text only) every .docx opens as a zip.
    """
    out = []
    files = []
    for dp, _, fn in os.walk(root):
        for f in fn:
            files.append(os.path.relpath(os.path.join(dp, f), root).replace("\\", "/"))
    for rel in sorted(files):
        if len(prefix + rel) > MAX_PACKAGE_PATH:
            out.append(("path-length", f"{len(prefix + rel)} characters (> {MAX_PACKAGE_PATH}): {prefix + rel}"))
        if FORBIDDEN_IN_PACKAGE.search(rel):
            out.append(("forbidden", f"file name {rel!r} mentions material that must not ship"))
    allowed = set(allowed_duplicates)
    knowledge = [f for f in files if f.startswith(KNOWLEDGE_TREE + "/")]
    pool = knowledge if knowledge or any(f.startswith(SKILLS_TREE + "/") for f in files) else files
    names = {}
    for rel in pool:
        names.setdefault(os.path.basename(rel), []).append(rel)
    for name, rels in sorted(names.items()):
        if len(rels) > 1 and name not in allowed:
            out.append(("unique-names", f"{name!r} appears {len(rels)} times: {', '.join(rels)}"))
    skill_names = {os.path.basename(f) for f in files if f.startswith(SKILLS_TREE + "/")}
    for name in sorted({os.path.basename(f) for f in knowledge} & skill_names - allowed):
        out.append(("unique-names", f"{name!r} is in Cowork/Playbooks and also inside Cowork/Skills"))
    if custom_instruction is not None and len(custom_instruction) > MAX_CUSTOM_INSTRUCTION:
        out.append(("custom-instruction", f"{len(custom_instruction)} characters (> {MAX_CUSTOM_INSTRUCTION})"))
    if scan_text:
        import zipfile
        for rel in files:
            if rel.lower().endswith(".docx"):
                try:
                    with zipfile.ZipFile(os.path.join(root, rel)) as z:
                        text = " ".join(re.sub(r"<[^>]+>", "", z.read(n).decode("utf-8", "replace"))
                                        for n in z.namelist() if n.startswith("word/") and n.endswith(".xml"))
                except zipfile.BadZipFile:
                    out.append(("unreadable", f"{rel} is not a readable .docx"))
                    continue
                m = FORBIDDEN_IN_PACKAGE.search(text)
                if m:
                    out.append(("forbidden", f"{rel} mentions {m.group(0)!r}"))
    return out
