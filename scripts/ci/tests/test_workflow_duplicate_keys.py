"""No duplicate mapping key in any YAML file under .github (ci-self-hosting-r1 task 021).

Run: python -m unittest discover -s scripts/ci/tests -p test_workflow_duplicate_keys.py

PyYAML's safe_load keeps the last of two equal keys without a word; GitHub rejects the whole file. A duplicate in
ci-router.yml would therefore leave every pull request without its required check.

PyYAML comes from the runner's system python3. A missing module errors the run; nothing is skipped.
"""
import os
import subprocess
import unittest

import yaml

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))))


def duplicate_keys(text):
    """["line N: duplicate key 'k'"] for every key written twice in one mapping, at any depth."""
    found, visited, todo = [], set(), list(yaml.compose_all(text, Loader=yaml.SafeLoader))
    while todo:
        node = todo.pop()
        if id(node) in visited:  # an alias points at a node already read
            continue
        visited.add(id(node))
        if isinstance(node, yaml.MappingNode):
            keys = set()
            for key, value in node.value:
                if isinstance(key, yaml.ScalarNode):
                    if key.value in keys:
                        found.append(f"line {key.start_mark.line + 1}: duplicate key '{key.value}'")
                    keys.add(key.value)
                todo.append(value)
        elif isinstance(node, yaml.SequenceNode):
            todo.extend(node.value)
    return sorted(found)


def git(root, *args):
    return subprocess.run(("git", "-C", root, *args), capture_output=True, check=True).stdout.decode("utf-8")


def github_yaml(root):
    """{relative path: text} for every .yml and .yaml under .github.

    A file on disk is read from disk. One that is not checked out is read from the index: the CI job that runs this
    folder has a sparse checkout without .github.
    """
    indexed = {}
    for entry in git(root, "ls-files", "-s", "-z", "--", ".github").split("\0"):
        if entry:
            meta, path = entry.split("\t", 1)
            indexed[path] = meta.split()[1]
    on_disk = [os.path.relpath(os.path.join(folder, name), root).replace(os.sep, "/")
               for folder, _, names in os.walk(os.path.join(root, ".github")) for name in names]
    texts = {}
    for path in sorted(set(indexed) | set(on_disk)):
        if not path.lower().endswith((".yml", ".yaml")):
            continue
        full = os.path.join(root, path)
        if os.path.isfile(full):
            with open(full, encoding="utf-8-sig") as f:
                texts[path] = f.read()
        else:
            texts[path] = git(root, "cat-file", "blob", indexed[path])
    return texts


class DuplicateKeys(unittest.TestCase):
    def test_must_fire(self):
        text = ("jobs:\n  build:\n    runs-on: a\n    steps:\n      - name: x\n        run: a\n        run: b\n"
                "  build:\n    runs-on: b\n")
        self.assertEqual(duplicate_keys(text), ["line 7: duplicate key 'run'", "line 8: duplicate key 'build'"])
        self.assertEqual(duplicate_keys("env: { A: 1, A: 2 }\n"), ["line 1: duplicate key 'A'"])

    def test_must_not_fire(self):
        text = ("on: push\njobs:\n  a:\n    env: &env\n      name: x\n    steps:\n      - name: one\n        run: |\n"
                "          run: not a key\n          run: not a key\n      - name: two\n        env: *env\n"
                "  b:\n    env: *env\n")
        self.assertEqual(duplicate_keys(text), [])

    def test_live_files_under_github(self):
        texts = github_yaml(ROOT)
        self.assertIn(".github/workflows/ci-router.yml", texts)
        problems = [f"{path} {problem}" for path, text in texts.items() for problem in duplicate_keys(text)]
        self.assertEqual(problems, [])


if __name__ == "__main__":
    unittest.main()
