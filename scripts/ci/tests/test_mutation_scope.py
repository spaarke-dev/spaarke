"""Controls for scripts/ci/mutation-scope.py (#1821): what mutation-nightly runs, defers and carries over, and when
its alert may close.

One throwaway git repo per class; each test drives the real command line, in-process. `night()` plays one night: plan, then the results the
matrix jobs would have uploaded, then combine. Run: python -m unittest discover -s scripts/ci/tests -v
"""
import contextlib
import importlib.util
import io
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

SCRIPT = Path(__file__).resolve().parents[1] / "mutation-scope.py"
spec = importlib.util.spec_from_file_location("mutation_scope", SCRIPT)
scope = importlib.util.module_from_spec(spec)
spec.loader.exec_module(scope)

DIR = "src/server/api/Sprk.Bff.Api/Services/Access/"


def source(name, members, lines=4, tag=""):
    """A class with `members` methods of `lines` code lines each (plus the signature), CRLF like the repository."""
    body = "".join(
        f"\n    /// <summary>Member {i}.</summary>\n    public int M{i}(int x)\n    {{\n"
        + "".join(f"        x += {n}; // {tag}\n" for n in range(lines)) + "        return x;\n    }\n"
        for i in range(members))
    return f"namespace N;\n\npublic sealed class {name}\n{{\n    private const int Zero = 0;\n{body}}}\n".replace("\n", "\r\n")


class Repo(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self._tmp.cleanup)
        self.root = Path(self._tmp.name)
        self.repo = self.root / "repo"
        (self.repo / DIR).mkdir(parents=True)
        self.git("init", "-q")
        for k, v in (("user.email", "ci@example.invalid"), ("user.name", "ci"), ("core.autocrlf", "false")):
            self.git("config", k, v)
        self.first = self.commit({"README.md": "x"})
        self.state = None
        self.nights = 0

    def git(self, *args):
        return subprocess.run(["git", "-C", str(self.repo), *args], check=True, capture_output=True, text=True).stdout.strip()

    def commit(self, files):
        for path, text in files.items():
            (self.repo / path).write_bytes(text.encode("utf8"))
        self.git("add", ".")
        self.git("commit", "-q", "-m", "c")
        return self.git("rev-parse", "HEAD")

    def cli(self, *args, code=0):
        # In-process (a Python start per call made this suite three times slower), through the real argument parser.
        out = io.StringIO()
        with mock.patch.object(sys, "argv", [str(SCRIPT), *args]), contextlib.redirect_stdout(out):
            try:
                got = scope.main()
            except SystemExit as e:
                got = 1 if isinstance(e.code, str) else e.code
        self.assertEqual(got, code, out.getvalue())

    def plan(self, max_files=6, max_code_lines=250, since="", code=0):
        out = self.root / "plan.json"
        args = ["plan", "--repo-root", str(self.repo), "--initial-since", self.first, f"--since={since}",
                "--max-files", str(max_files), "--max-code-lines", str(max_code_lines),
                "--today", f"2026-12-{23 + self.nights}", "--out", str(out), "--github-output", str(self.root / "gh.txt")]
        if self.state is not None:
            (self.root / "state-in.json").write_text(json.dumps(self.state), encoding="utf8")
            args += ["--state", str(self.root / "state-in.json")]
        (self.root / "gh.txt").write_text("", encoding="utf8")
        self.cli(*args, code=code)
        return None if code else json.loads(out.read_text(encoding="utf8"))

    def combine(self, plan, results, mutate=None, scope_result="success"):
        """results: {path: result dict}; a path left out is a job that was cancelled, timed out or crashed."""
        self.nights += 1
        night = self.root / f"night{self.nights}"
        night.mkdir()
        if plan is not None:
            (night / "plan.json").write_text(json.dumps(plan), encoding="utf8")
        run = plan["run"] if plan else []
        for f in run:
            if f["path"] in results:
                # One flat folder, as `merge-multiple` leaves it.
                (night / f"result-{f['index']}.json").write_text(json.dumps(results[f["path"]]), encoding="utf8")
        if mutate is None:
            mutate = "skipped" if not run else "success" if all(f["path"] in results for f in run) else "cancelled"
        self.cli("combine", "--plan", str(night / "plan.json"), "--results", str(night), "--scope-result", scope_result,
                 "--mutate-result", mutate, "--out-status", str(night / "s"), "--out-alert", str(night / "a"),
                 "--out-state", str(night / "state.json"))
        if (night / "state.json").exists():
            self.state = json.loads((night / "state.json").read_text(encoding="utf8"))
        return (night / "s").read_text(encoding="utf8"), (night / "a").read_text(encoding="utf8")

    @staticmethod
    def clean(f, findings=(), left_out=()):
        return {"path": f["path"], "since": f["since"], "spans": f["spans"], "findings": list(findings), "left_out": [list(x) for x in left_out], "table": "| t |"}

    def night(self, broken=(), **kw):
        plan = self.plan(**kw)
        return plan, *self.combine(plan, {f["path"]: self.clean(f) for f in plan["run"] if f["path"] not in broken})

    def pending(self):
        return sorted(Path(p["path"]).name for p in self.state["pending"])


class Nights(Repo):
    def test_normal_night_runs_every_changed_file_and_is_ok(self):
        head = self.commit({DIR + "A.cs": source("A", 2), DIR + "B.cs": source("B", 2), "src/Other.cs": source("O", 1)})
        plan, status, _ = self.night()
        self.assertEqual([f["path"] for f in plan["run"]], [DIR + "A.cs", DIR + "B.cs"], "only allowlisted files")
        self.assertEqual(status, "ok")
        self.assertEqual(self.state, {"version": 1, "head": head, "pending": []})

    def test_the_matrix_output_has_one_job_per_file(self):
        self.commit({DIR + "A.cs": source("A", 1), DIR + "B.cs": source("B", 1)})
        self.plan()
        out = dict(x.split("=", 1) for x in (self.root / "gh.txt").read_text(encoding="utf8").splitlines())
        self.assertEqual(out["count"], "2")
        job = json.loads(out["matrix"])["include"][0]
        self.assertEqual((job["index"], job["path"], job["label"], job["project"]), (0, DIR + "A.cs", "bff", "Sprk.Bff.Api.csproj"))
        self.assertRegex(job["spans"], r"^(\{\d+\.\.\d+\})+$")

    def test_night_with_nothing_to_test_is_ok(self):
        self.commit({"README.md": "y"})
        plan, status, text = self.night()
        self.assertEqual((plan["run"], status), ([], "ok"))
        self.assertIn("No changed security file is waiting", text)

    def test_mutants_that_do_not_compile_are_shown(self):
        self.commit({DIR + "A.cs": source("A", 1)})
        plan = self.plan()
        f = plan["run"][0]
        status, text = self.combine(plan, {f["path"]: self.clean(f) | {"uncompiled": 8}})
        self.assertEqual(status, "ok")
        self.assertIn("8 mutant(s) Stryker could not compile were not tested", text)

    def test_a_surviving_mutant_is_failing(self):
        self.commit({DIR + "A.cs": source("A", 1)})
        plan = self.plan()
        f = plan["run"][0]
        status, text = self.combine(plan, {f["path"]: self.clean(f, [{"line": 11, "text": "`A.cs:11` SURVIVED"}])})
        self.assertEqual(status, "failing")
        self.assertIn("`A.cs:11` SURVIVED", text)

    # ---- cap
    def test_capped_file_is_partly_tested_then_finishes(self):
        self.commit({DIR + "A.cs": source("A", 5)})
        seen = []
        for expected in ("failing", "failing", "ok"):
            plan, status, text = self.night(max_code_lines=12)
            seen += [c["hash"] for c in plan["run"][0]["selected"]]
            self.assertEqual(status, expected, text)
            if expected == "failing":
                self.assertIn("partly tested", text)
                self.assertEqual(self.pending(), ["A.cs"])
        self.assertEqual(len(seen), len(set(seen)), "no member is tested twice")
        self.assertEqual(set(seen), {c["hash"] for c in plan["run"][0]["touched"]}, "every member is tested")

    def test_one_member_over_the_cap_still_runs(self):
        self.commit({DIR + "A.cs": source("A", 1, lines=30)})
        for _ in range(4):
            _, status, _ = self.night(max_code_lines=1)
            if status == "ok":
                return
        self.fail("a member larger than the cap never got through")

    def test_a_survivor_of_an_earlier_part_is_still_reported_when_the_file_finishes(self):
        self.commit({DIR + "A.cs": source("A", 2)})
        plan = self.plan(max_code_lines=8)
        f = plan["run"][0]
        line = f["selected"][-1]["start"]
        self.combine(plan, {f["path"]: self.clean(f, [{"line": line, "text": "EARLIER"}])})
        _, status, text = self.night(max_code_lines=100)
        self.assertEqual((status, self.pending()), ("failing", ["A.cs"]))
        self.assertIn("EARLIER", text)

    def test_a_survivor_keeps_the_alert_open_on_quiet_nights_until_a_test_kills_it(self):
        self.commit({DIR + "A.cs": source("A", 3)})
        plan = self.plan()
        f = plan["run"][0]
        hit = f["selected"][1]
        self.combine(plan, {f["path"]: self.clean(f, [{"line": hit["start"], "text": "SURVIVOR"}])})
        self.commit({DIR + "B.cs": source("B", 5)})
        plan, status, text = self.night(max_files=1)
        self.assertEqual(plan["run"][0]["path"], DIR + "B.cs", "untested code goes first")
        self.assertEqual((status, self.pending()), ("failing", ["A.cs"]))
        self.assertIn("SURVIVOR", text)
        plan, status, _ = self.night()  # nothing new, and the mutant is killed now
        self.assertEqual([c["hash"] for c in plan["run"][0]["selected"]], [hit["hash"]], "only the part with the survivor")
        self.assertEqual((status, self.pending()), ("ok", []))

    def test_survivors_over_the_cap_take_turns(self):
        self.commit({DIR + "A.cs": source("A", 2)})
        def survive(f):
            return {f["path"]: self.clean(f, [{"line": c["start"], "text": c["hash"]} for c in f["selected"]])}
        plan = self.plan()
        self.combine(plan, survive(plan["run"][0]))
        seen = set()
        for _ in range(len(plan["run"][0]["selected"])):
            p = self.plan(max_code_lines=1)
            seen |= {c["hash"] for c in p["run"][0]["selected"]}
            self.assertEqual(self.combine(p, survive(p["run"][0]))[0], "failing")
        self.assertEqual(seen, {c["hash"] for c in plan["run"][0]["selected"]})

    def test_a_tested_member_that_changes_again_is_tested_again(self):
        self.commit({DIR + "A.cs": source("A", 3)})
        plan, _, _ = self.night(max_code_lines=8)
        done = plan["run"][0]["selected"]
        self.commit({DIR + "A.cs": source("A", 3).replace("M0(int x)", "M0(int  x)")})
        again = self.plan(max_code_lines=100)["run"][0]
        self.assertIn("M0", "".join(self.text(again, c) for c in again["selected"]))
        self.assertLess(len(set(c["hash"] for c in done) - {c["hash"] for c in again["touched"]}), len(done))

    def text(self, f, c):
        return scope.read_source(self.repo / f["path"]).encode("utf-16-le")[2 * c["a"]:2 * c["b"]].decode("utf-16-le")

    # ---- file limit and carry-over
    def test_deferred_file_keeps_the_alert_open_and_runs_first_next_night(self):
        self.commit({DIR + n + ".cs": source(n, m) for n, m in (("A", 1), ("B", 2), ("C", 3))})
        _, status, text = self.night(max_files=2)
        self.assertEqual((status, self.pending()), ("failing", ["C.cs"]))
        self.assertIn("deferred", text)
        self.commit({DIR + "D.cs": source("D", 1)})  # smaller, but C has waited longer
        plan, _, _ = self.night(max_files=1)
        self.assertEqual([f["path"] for f in plan["run"]], [DIR + "C.cs"])
        self.assertEqual(self.pending(), ["D.cs"])
        _, status, _ = self.night(max_files=1)
        self.assertEqual((status, self.pending()), ("ok", []))

    # ---- jobs without a result
    def test_cancelled_job_is_a_failure_and_is_retried_with_half_the_cap_and_twice_the_time(self):
        self.commit({DIR + "A.cs": source("A", 6), DIR + "B.cs": source("B", 1)})
        plan, status, text = self.night(broken=[DIR + "A.cs"], max_code_lines=24)
        self.assertEqual((status, self.pending()), ("failing", ["A.cs"]))
        self.assertIn("no result", text)
        before = next(f for f in plan["run"] if f["path"].endswith("A.cs"))["selected_weight"]
        retry = self.plan(max_code_lines=24)["run"][0]
        self.assertEqual((retry["failures"], retry["minutes"], plan["run"][0]["minutes"]), (1, 200, 100))
        self.assertLessEqual(retry["selected_weight"], 12)
        self.assertGreater(before, 12)

    def test_a_file_that_keeps_failing_does_not_block_the_others(self):
        self.commit({DIR + "A.cs": source("A", 1)})
        self.night(broken=[DIR + "A.cs"])
        self.commit({DIR + "B.cs": source("B", 3)})
        self.assertEqual(self.plan(max_files=1)["run"][0]["path"], DIR + "B.cs")

    def test_matrix_failure_with_every_result_present_is_not_ok(self):
        self.commit({DIR + "A.cs": source("A", 1)})
        for bad in ("failure", "cancelled", "skipped", ""):
            plan = self.plan()
            status, _ = self.combine(plan, {f["path"]: self.clean(f) for f in plan["run"]}, mutate=bad)
            self.assertEqual(status, "failing", bad)
            self.state = None

    def test_a_result_of_an_earlier_attempt_for_other_parts_is_no_result(self):
        self.commit({DIR + "A.cs": source("A", 3)})
        plan = self.plan()
        f = plan["run"][0]
        for stale in ({"spans": "{0..1}"}, {"since": "0" * 40}, {"path": "B.cs"}):
            status, text = self.combine(plan, {f["path"]: self.clean(f) | stale}, mutate="failure")
            self.assertEqual((status, self.state["pending"][0]["done"]), ("failing", {}), stale)
            self.assertIn("no result", text)

    def test_a_failed_or_cancelled_scope_job_is_failing_and_saves_no_state(self):
        self.commit({DIR + "A.cs": source("A", 1)})
        for result in ("failure", "cancelled"):
            status, _ = self.combine(None, {}, mutate="skipped", scope_result=result)
            self.assertEqual((status, self.state), ("failing", None))

    def test_a_night_that_never_ran_is_covered_by_the_next(self):
        self.commit({DIR + "A.cs": source("A", 1)})
        self.night()
        self.commit({DIR + "B.cs": source("B", 1)})  # this night's run is lost: no state is written
        self.commit({"README.md": "z"})
        self.assertEqual([f["path"] for f in self.plan()["run"]], [DIR + "B.cs"])

    # ---- the report says a changed line was not tested
    def test_untested_mutants_outside_the_planned_parts_make_the_whole_file_run_next(self):
        self.commit({DIR + "A.cs": source("A", 3)})
        plan = self.plan()
        f = plan["run"][0]
        status, text = self.combine(plan, {f["path"]: self.clean(f, left_out=[(9, 20)])})
        self.assertEqual((status, self.pending()), ("failing", ["A.cs"]))
        self.assertIn("partly tested", text)
        again = self.plan(max_code_lines=1)["run"][0]
        self.assertEqual((again["spans"], again["remaining"]), ("", []))
        self.night(broken=[DIR + "A.cs"])  # too large as a whole: back to parts, so it cannot get stuck
        self.assertTrue(self.plan(max_code_lines=1)["run"][0]["remaining"])

    def test_mutants_left_for_a_later_part_are_expected(self):
        self.commit({DIR + "A.cs": source("A", 3)})
        plan = self.plan(max_code_lines=8)
        f = plan["run"][0]
        rest = next(c for c in f["touched"] if c["hash"] in f["remaining"])
        self.combine(plan, {f["path"]: self.clean(f, left_out=[(rest["start"], rest["end"])])})
        self.assertFalse(self.state["pending"][0]["whole"])

    # ---- inputs
    def test_since_widens_the_window_and_keeps_what_is_owed(self):
        old = self.commit({"README.md": "1"})
        self.commit({DIR + "A.cs": source("A", 1)})
        self.commit({DIR + "B.cs": source("B", 2)})
        self.night(max_files=1)
        self.assertEqual(self.pending(), ["B.cs"])
        self.assertEqual(len(self.plan(since=old)["run"]), 2, "A again, and B is still owed")
        self.assertEqual([f["path"] for f in self.plan(since="HEAD")["run"]], [DIR + "B.cs"])

    def test_a_wider_window_tests_finished_parts_again(self):
        text = source("A", 3)
        old = self.commit({DIR + "A.cs": text})
        first = text.replace("x += 1;", "x += 7;")
        self.commit({DIR + "A.cs": first})
        self.first = self.git("rev-parse", "HEAD")
        self.commit({DIR + "A.cs": first.replace("x += 0;", "x += 9;")})
        self.night(max_code_lines=1)
        self.assertTrue(self.state["pending"][0]["done"])
        f = self.plan(since=old)["run"][0]
        self.assertEqual((f["done"], len(f["selected"])), ({}, 3))

    def test_bad_inputs_are_errors(self):
        self.commit({DIR + "A.cs": source("A", 1)})
        self.plan(since="no-such-ref", code=1)
        self.plan(since="--output=x", code=1)
        self.plan(max_files=0, code=1)
        self.state = {"version": 2}
        self.plan(code=1)

    def test_deleted_file_is_dropped(self):
        self.commit({DIR + "A.cs": source("A", 1), DIR + "B.cs": source("B", 2)})
        self.night(max_files=1)
        self.git("rm", "-q", DIR + "B.cs")
        self.git("commit", "-q", "-m", "rm")
        _, status, _ = self.night()
        self.assertEqual((status, self.pending()), ("ok", []))

    def test_a_part_still_owed_that_is_reverted_does_not_stay_pending(self):
        base = source("A", 4)
        self.commit({DIR + "A.cs": base})
        self.night()
        parts = base.split("    /// <summary>Member ")
        both = "    /// <summary>Member ".join([parts[0], *(p.replace("x += 0;", "x += 9;") for p in parts[1:3]), *parts[3:]])
        one = "    /// <summary>Member ".join([parts[0], parts[1].replace("x += 0;", "x += 9;"), *parts[2:]])
        self.commit({DIR + "A.cs": both})
        self.night(max_code_lines=1)
        self.assertEqual(self.pending(), ["A.cs"])
        self.commit({DIR + "A.cs": one})
        _, status, _ = self.night(max_code_lines=1)
        self.assertEqual((status, self.pending()), ("ok", []))


class Chunks(unittest.TestCase):
    def test_chunks_tile_the_file_and_spans_count_crlf_and_surrogates(self):
        text = source("A", 3, tag="😀 é")
        cs = scope.chunks(text)
        raw = text.encode("utf-16-le")
        self.assertEqual("".join(raw[2 * c["a"]:2 * c["b"]].decode("utf-16-le") for c in cs), text)
        self.assertEqual([c["start"] for c in cs[1:]], [c["end"] + 1 for c in cs[:-1]])
        for i in range(3):
            owner = [c for c in cs if f"M{i}(int x)" in raw[2 * c["a"]:2 * c["b"]].decode("utf-16-le")]
            self.assertEqual(len(owner), 1)
            body = raw[2 * owner[0]["a"]:2 * owner[0]["b"]].decode("utf-16-le")
            self.assertTrue(body.strip().startswith("///") and body.strip().endswith("}"), body)

    def test_multi_line_members_and_block_namespaces_are_not_cut(self):
        text = ("namespace N\n{\n    public class A\n    {\n        private static readonly int[] X =\n        {\n            1,\n"
                "        };\n\n        public bool B(int x) =>\n            x > 1\n            && x < 5;\n\n        public int C()\n"
                "        {\n            if (B(1))\n            {\n                return 1;\n            }\n\n            return 2;\n        }\n    }\n}\n")
        parts = ["".join(text.splitlines(True)[c["start"] - 1:c["end"]]) for c in scope.chunks(text)]
        self.assertTrue(any("=>" in p and "x < 5;" in p for p in parts))
        self.assertTrue(any("public int C()" in p and "return 2;" in p for p in parts))
        self.assertTrue(any("int[] X" in p and "};" in p for p in parts))

    def test_a_nested_type_is_cut_at_its_own_members(self):
        inner = "".join("    " + x if x.strip() else x for x in source("Pass", 4).split("namespace N;\r\n\r\n")[1].splitlines(True))
        text = "namespace N;\r\n\r\npublic sealed class A\r\n{\r\n    int _a;\r\n\r\n" + inner + "\r\n    int _b;\r\n}\r\n"
        parts = ["".join(text.splitlines(True)[c["start"] - 1:c["end"]]) for c in scope.chunks(text)]
        self.assertEqual([sum(f"M{i}(int x)" in p for i in range(4)) for p in parts if "(int x)" in p], [1, 1, 1, 1])

    def test_identical_members_get_different_hashes(self):
        cs = scope.chunks("class A\n{\n    int x;\n    int x;\n    int x;\n}\n")
        self.assertEqual(len({c["hash"] for c in cs}), len(cs))


if __name__ == "__main__":
    unittest.main()
