#!/usr/bin/env python
"""Microsoft name and trigger gate for the Spaarke plugin package (specialist-legal-agents-contracts-r2 task 032, FR-25, D-A13).

Reuses, read-only, the accelerator's build lint src/accelerators/build/gates.py (lint_skill and its RESERVED_NAMES, the Legal for
Cowork skill names). It never edits anything under src/accelerators/. For each packaged skill folder, and for the agent's text
(name, description, instructions, starters, action descriptions) treated as one more skill description, it keeps only the rules
about Microsoft's names and triggers:

  name-collision       the skill (or agent) name is one of Microsoft's Legal for Cowork skill names
  trademark            the name contains microsoft, copilot, claude, anthropic, openai, ...
  description-handoff  the description names one of those skills (Legal for Cowork is off for Spaarke users, D-A13)
  frontmatter, skill-md  the SKILL.md is missing or has no frontmatter, so the lint could not check it

The other lint_skill rules (guardrails.md, license, version stamp, ...) belong to accelerator skills and are not this package's.

Run:  py -3 scripts/microsoft-name-gate.py PACKAGE_ROOT [--gates PATH_TO_gates.py]
Exit: 0 passes; 1 a rule fired (FAIL lines); 2 the gate could not run (missing gates.py or PyYAML, or the lint crashed): the build treats that as a failure.
"""
import argparse
import importlib.util
import json
import os
import re
import sys
import tempfile

# frontmatter and skill-md: a SKILL.md the lint cannot read is a failure, not noise (the other rules would never have run on it)
KEPT_RULES = {"name-collision", "trademark", "description-handoff", "frontmatter", "skill-md"}
HERE = os.path.dirname(os.path.abspath(__file__))
DEFAULT_GATES = os.path.normpath(os.path.join(HERE, "..", "..", "..", "..", "..", "src", "accelerators", "build", "gates.py"))


def load_gates(path):
    sys.dont_write_bytecode = True  # importing gates.py must not leave a __pycache__ in src/accelerators/
    spec = importlib.util.spec_from_file_location("accelerator_gates", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def slug(name):
    return re.sub(r"[^a-z0-9]+", "-", name.lower()).strip("-")


def agent_texts(root):
    """(agent name, one string with every agent-facing text) for each declarative agent the manifest names; [] when none."""
    app = os.path.join(root, "appPackage")
    with open(os.path.join(app, "manifest.json"), encoding="utf-8") as f:
        manifest = json.load(f)
    found = []
    for entry in (manifest.get("copilotAgents") or {}).get("declarativeAgents") or []:
        with open(os.path.join(app, entry["file"]), encoding="utf-8") as f:
            agent = json.load(f)
        parts = [agent.get("description", ""), agent.get("instructions", "")]
        for s in agent.get("conversation_starters") or []:
            parts += [s.get("title", ""), s.get("text", "")]
        for action in agent.get("actions") or []:
            with open(os.path.join(app, action["file"]), encoding="utf-8") as f:
                plugin = json.load(f)
            parts += [plugin.get("name_for_human", ""), plugin.get("description_for_human", ""), plugin.get("description_for_model", "")]
            for fn in plugin.get("functions") or []:
                parts.append(fn.get("description", ""))
        found.append((agent.get("name", ""), " ".join(p for p in parts if p)))
    return found


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("root")
    ap.add_argument("--gates", default=DEFAULT_GATES)
    args = ap.parse_args(argv)
    try:
        gates = load_gates(args.gates)
    except Exception as e:  # missing file or PyYAML: the gate cannot run
        print(f"microsoft-name-gate: cannot load {args.gates}: {e}")
        return 2

    try:
        return run(gates, args.root)
    except Exception as e:  # a crashing lint must never read as a pass
        print(f"microsoft-name-gate: the lint crashed: {type(e).__name__}: {e}", file=sys.stderr)
        return 2


def run(gates, root):
    findings = []

    def keep(where, results):
        findings.extend((where, rule, msg) for rule, msg in results if rule in KEPT_RULES)

    skills = os.path.join(root, "skills")
    for folder in sorted(os.listdir(skills)) if os.path.isdir(skills) else []:
        path = os.path.join(skills, folder)
        if os.path.isdir(path):
            keep(f"skills/{folder}", gates.lint_skill(path, []))

    for name, text in agent_texts(root):
        with tempfile.TemporaryDirectory() as tmp:
            folder = os.path.join(tmp, slug(name) or "agent")
            os.makedirs(folder)
            with open(os.path.join(folder, "SKILL.md"), "w", encoding="utf-8") as f:
                f.write(f"---\nname: {slug(name) or 'agent'}\ndescription: {json.dumps(text)}\n---\n")
            keep(f"agent '{name}'", gates.lint_skill(folder, []))

    for where, rule, msg in findings:
        print(f"FAIL {where}: [{rule}] {msg}")
    if findings:
        return 1
    print("microsoft-name-gate: no Microsoft skill name, trademark or handoff in the packaged skills and agent")
    return 0

if __name__ == "__main__":
    sys.exit(main())
