#!/usr/bin/env python
"""Copilot package guard (ratcheted): the Copilot registration rules in .claude/constraints/copilot-tenant.md.

A "Copilot package" is a Teams app manifest.json that declares agentSkills, copilotAgents or agentConnectors.
Each one is checked against the rules the repo can see:

  register   (R4) its app id appears in the tenant register, projects/spaarke-ai-platform-consolidation-r1/coordination/
             tenant-inventory.md. A placeholder id (${{...}}) is skipped here; the builder that fills it in
             runs this script with --package on the built output.
  connector  (R1/R2) no agentConnectors entry points at a Spaarke MCP URL: the BFF MCP server is registered
             once per tenant as the federated connector "Spaarke MCP". An agent's own private MCP action
             (a plugin runtime inside copilotAgents) is allowed (R1').
  name       (R3) name.short starts with "Spaarke" (any case); every agentSkills folder is
             ^spaarke(-[a-z0-9]+)+$ and at most 64 characters.
  test-name  (R3) a package under projects/ is a test artifact: name.short or name.full contains "test",
             "probe" or "spike". A package under src/ is product and contains none of them.

Rules R5-R8 cannot be read from a manifest; the constraint file says how each is enforced.

Scope: tracked manifest.json files outside knowledge/ (Microsoft samples) and .claude/archive/.

RATCHET: findings listed in the baseline ("path|rule") are reported but pass. A new finding exits 1. Delete a
baseline line when it is fixed; --update-baseline rewrites the file from the current findings (review first).

Run:  python scripts/quality/check-copilot-packages.py [--root DIR] [--baseline FILE] [--register FILE]
      python scripts/quality/check-copilot-packages.py --package DIR_OR_ZIP [--product]   (one built package;
             without --product it is treated as a test artifact)
Tests: scripts/quality/tests/test_check_copilot_packages.py
"""
import argparse
import io
import json
import os
import re
import subprocess
import sys
import zipfile

DEFAULT_BASELINE = "scripts/quality/copilot-packages.baseline.txt"
DEFAULT_REGISTER = "projects/spaarke-ai-platform-consolidation-r1/coordination/tenant-inventory.md"
EXCLUDED_PREFIXES = ("knowledge/", ".claude/archive/")
COPILOT_KEYS = ("agentSkills", "copilotAgents", "agentConnectors")
SKILL_NAME = re.compile(r"^spaarke(-[a-z0-9]+)+$")
MAX_SKILL_NAME = 64
TEST_MARKER = re.compile(r"test|probe|spike", re.I)
PLACEHOLDER = re.compile(r"\$\{\{")
CONSTRAINT = ".claude/constraints/copilot-tenant.md"


def load_json(text):
    return json.loads(text.lstrip("﻿"))


def is_copilot_package(manifest):
    return isinstance(manifest, dict) and any(k in manifest for k in COPILOT_KEYS)


def connector_urls(manifest):
    """Every mcpServerUrl (or other http URL) inside agentConnectors."""
    urls = []
    for entry in manifest.get("agentConnectors") or []:
        urls.extend(re.findall(r"(?:https?://|\$\{\{)[^\"'\s,}]*", json.dumps(entry)))
    return urls


def check_manifest(manifest, rel, register_text, kind):
    """Findings [(rule, message)] for one manifest. kind: 'test', 'product' or None (not path-classified)."""
    out = []
    app_id = str(manifest.get("id", "")).strip()
    if not app_id:
        out.append(("register", "the manifest has no app id"))
    elif not PLACEHOLDER.search(app_id) and app_id.lower() not in register_text:
        out.append(("register", f"app id {app_id} is not in the tenant register ({DEFAULT_REGISTER}); "
                                "add its row before uploading (R4)"))

    for url in connector_urls(manifest):
        if "spaarke" in url.lower() or PLACEHOLDER.search(url):
            out.append(("connector", f"agentConnectors points at {url}; the Spaarke MCP server is registered once "
                                     "per tenant as the federated connector 'Spaarke MCP'. Carry skills, or give an "
                                     "agent its own private action (R1/R2/R1')"))

    name = manifest.get("name") or {}
    short = str(name.get("short", "")) if isinstance(name, dict) else ""
    full = str(name.get("full", "")) if isinstance(name, dict) else ""
    if not short.lower().startswith("spaarke"):
        out.append(("name", f"name.short {short!r} does not start with 'Spaarke' (R3)"))
    for entry in manifest.get("agentSkills") or []:
        folder = entry.get("folder", "") if isinstance(entry, dict) else ""
        skill = os.path.basename(str(folder).rstrip("/\\"))
        if not SKILL_NAME.match(skill) or len(skill) > MAX_SKILL_NAME:
            out.append(("name", f"skill folder {skill!r} does not match {SKILL_NAME.pattern} (<= {MAX_SKILL_NAME} "
                                "characters) (R3)"))

    marked = bool(TEST_MARKER.search(short) or TEST_MARKER.search(full))
    if kind == "test" and not marked:
        out.append(("test-name", f"test package {short!r} has no 'test', 'probe' or 'spike' in its name (R3)"))
    if kind == "product" and marked:
        out.append(("test-name", f"product package {short!r} has 'test', 'probe' or 'spike' in its name (R3)"))
    return out


def kind_for(rel):
    if rel.startswith("projects/"):
        return "test"
    if rel.startswith("src/"):
        return "product"
    return None


def tracked_manifests(root):
    out = subprocess.run(["git", "ls-files", "-z", "--", "*manifest.json"], cwd=root, capture_output=True,
                         check=True)
    paths = [p for p in out.stdout.decode("utf-8", "replace").split("\0") if p]
    return sorted(p for p in paths if os.path.basename(p) == "manifest.json"
                  and not p.startswith(EXCLUDED_PREFIXES) and "/node_modules/" not in p)


def read_register(path):
    try:
        with open(path, encoding="utf-8", errors="replace") as f:
            return f.read().lower()
    except OSError:
        return ""


def scan(root, register_text):
    findings = []
    for rel in tracked_manifests(root):
        try:
            with open(os.path.join(root, rel), encoding="utf-8", errors="replace") as f:
                manifest = load_json(f.read())
        except (OSError, ValueError):
            continue  # not JSON we can read; other gates own manifest validity
        if not is_copilot_package(manifest):
            continue
        findings.extend((rel, rule, msg) for rule, msg in check_manifest(manifest, rel, register_text, kind_for(rel)))
    return findings


def read_package_manifest(path):
    """The manifest of a built package: a folder (manifest.json or appPackage/manifest.json) or a .zip."""
    if os.path.isdir(path):
        for cand in ("manifest.json", os.path.join("appPackage", "manifest.json")):
            full = os.path.join(path, cand)
            if os.path.isfile(full):
                with open(full, encoding="utf-8", errors="replace") as f:
                    return load_json(f.read())
        raise FileNotFoundError(f"no manifest.json in {path}")
    with zipfile.ZipFile(path) as z:
        names = [n for n in z.namelist() if n.replace("\\", "/").split("/")[-1] == "manifest.json"]
        if not names:
            raise FileNotFoundError(f"no manifest.json in {path}")
        names.sort(key=lambda n: n.count("/"))
        return load_json(io.TextIOWrapper(z.open(names[0]), encoding="utf-8").read())


def load_baseline(path):
    known = set()
    if os.path.exists(path):
        with open(path, encoding="utf-8") as f:
            for line in f:
                line = line.strip()
                if line and not line.startswith("#") and "|" in line:
                    known.add(tuple(line.split("|", 1)))
    return known


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=".")
    ap.add_argument("--baseline", default=None)
    ap.add_argument("--register", default=None)
    ap.add_argument("--package", default=None, help="check one built package folder or .zip")
    ap.add_argument("--product", action="store_true", help="with --package: a product package, not a test one")
    ap.add_argument("--update-baseline", action="store_true")
    args = ap.parse_args(argv)
    root = os.path.abspath(args.root)
    register_text = read_register(args.register or os.path.join(root, DEFAULT_REGISTER))

    if args.package:
        try:
            manifest = read_package_manifest(args.package)
        except (OSError, ValueError, zipfile.BadZipFile) as e:
            print(f"check-copilot-packages: cannot read {args.package}: {e}")
            return 1
        found = check_manifest(manifest, args.package, register_text, "product" if args.product else "test")
        for rule, msg in found:
            print(f"FAIL {args.package}: [{rule}] {msg}")
        if found:
            print(f"Rules: {CONSTRAINT}")
            return 1
        print(f"check-copilot-packages: {args.package} passes")
        return 0

    baseline_path = args.baseline or os.path.join(root, DEFAULT_BASELINE)
    findings = scan(root, register_text)
    if args.update_baseline:
        with open(baseline_path, "w", encoding="utf-8", newline="\n") as f:
            f.write("# Known Copilot package findings (path|rule). New findings fail; delete a line when fixed.\n")
            for key in sorted({(p, r) for p, r, _ in findings}):
                f.write(f"{key[0]}|{key[1]}\n")
        print(f"Baseline rewritten: {len(findings)} finding(s)")
        return 0

    known = load_baseline(baseline_path)
    new = [(p, r, m) for p, r, m in findings if (p, r) not in known]
    for p, r, m in findings:
        print(f"{'FAIL' if (p, r, m) in new else 'known'} {p}: [{r}] {m}")
    if new:
        print(f"{len(new)} new finding(s). Rules: {CONSTRAINT}")
        return 1
    print(f"check-copilot-packages: {len(findings)} known finding(s), none new")
    return 0


if __name__ == "__main__":
    sys.exit(main())
