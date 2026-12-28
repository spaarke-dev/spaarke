"""Tests for Build-CloudInit.py --check (ci-self-hosting-r1 task 031): any difference from the sources is stale.

    python3 scripts/ci-runners/tests/test_build_cloud_init.py
"""
import contextlib
import gzip
import base64
import importlib.util
import io
import re
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "Build-CloudInit.py"
spec = importlib.util.spec_from_file_location("build_cloud_init", SCRIPT)
builder = importlib.util.module_from_spec(spec)
spec.loader.exec_module(builder)


class CheckTests(unittest.TestCase):
    def check(self, document):
        """Runs --check on a document; returns the exit code and the output."""
        with tempfile.TemporaryDirectory() as folder:
            target = Path(folder) / "cloud-init.yaml"
            target.write_bytes(document.encode())
            original, builder.TARGET = builder.TARGET, target
            output = io.StringIO()
            try:
                with contextlib.redirect_stdout(output):
                    return builder.main(["--check"]), output.getvalue()
            finally:
                builder.TARGET = original

    def assert_stale(self, document):
        self.assertNotEqual(document, builder.render(), "the edit under test changed nothing")
        code, output = self.check(document)
        self.assertEqual(code, 1)
        self.assertIn("stale", output)

    def test_current_document_passes(self):
        self.assertEqual(self.check(builder.render())[0], 0)

    def test_windows_line_endings_pass(self):
        self.assertEqual(self.check(builder.render().replace("\n", "\r\n"))[0], 0)

    def test_other_compression_of_the_same_content_passes(self):
        def recompress(match):
            return match[1] + base64.b64encode(gzip.compress(gzip.decompress(base64.b64decode(match[2])), 1)).decode()

        document = re.sub(r"(encoding: gz\+b64\n    content: )(\S+)", recompress, builder.render())
        self.assertNotEqual(document, builder.render())
        self.assertEqual(self.check(document)[0], 0)

    def test_slot_count_is_compared(self):
        self.assert_stale(builder.render().replace("HEAVY_SLOTS=6", "HEAVY_SLOTS=7"))

    def test_missing_runcmd_is_stale(self):
        self.assert_stale(builder.render().split("runcmd:")[0])

    def test_extra_entry_is_stale(self):
        self.assert_stale(builder.render() + "  - [touch, /tmp/x]\n")

    def test_file_mode_is_compared(self):
        self.assert_stale(builder.render().replace("permissions: '0755'", "permissions: '0777'", 1))

    def test_changed_script_is_stale(self):
        changed = base64.b64encode(gzip.compress(b"#!/bin/sh\n")).decode()
        self.assert_stale(re.sub(r"(encoding: gz\+b64\n    content: )(\S+)", lambda m: m[1] + changed, builder.render(), count=1))

    def test_undecodable_blob_is_stale(self):
        self.assert_stale(re.sub(r"(encoding: gz\+b64\n    content: )(\S+)", r"\1!!!", builder.render(), count=1))


if __name__ == "__main__":
    unittest.main()
