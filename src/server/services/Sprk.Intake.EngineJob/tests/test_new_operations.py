"""The contract agents' operations on the engine job (specialist-legal-agents-contracts-r2 task 014 part A and 014-C): review-segment,
markup, library-grid and export-playbook. The envelope accepts each and still refuses an unknown operation; each runs its REAL engine (a child process,
synthetic documents only) and writes its outputs at the deterministic staging paths; library-grid's bounds are enforced before
anything is downloaded or run, as are export-playbook's; the exit codes map to outcomes as for segment and redline (ADR-004 A2; ADR-015)."""
import json
import os
import sys
import unittest
import zipfile
from unittest import mock

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from entrypoint import engines, main  # noqa: E402
from entrypoint.envelope import CONTRACT_OPERATIONS, INTAKE_OPERATIONS, InvalidEnvelope, OPERATIONS, parse_request  # noqa: E402
from tests import fakes  # noqa: E402
from tests.contract_fakes import Harness, completion, config, golden_plan, run_redline_message  # noqa: E402

CORPUS_DOC = "nda-01-bluefin-harbor-mutual.docx"
TOPICS = {"practice": "nda", "version": "t", "topics": [
    {"id": "nda.term", "title": "Term", "sides": ["mutual"]},
    {"id": "nda.residuals", "title": "Residuals", "sides": ["mutual"]},
    {"id": "nda.remedies", "title": "Remedies", "sides": ["mutual"]},
]}


def review(file_name="a.docx"):
    """A synthetic per-document review (the shape library_grid.py validates); no real agreement text."""
    return {"practice": "nda", "document": {"file_name": file_name},
            "review_basis": {"side": "mutual", "posture": "balanced"},
            "topics": [
                {"topic": "nda.term", "rating": "YELLOW", "status": "deviation", "clause": "5", "quote": "five (5) years",
                 "action": "edit", "priority": "Medium"},
                {"topic": "nda.residuals", "rating": "RED", "status": "deviation", "clause": "8",
                 "quote": "retained in the unaided memory", "action": "escalate", "priority": "High"},
                {"topic": "nda.remedies", "rating": "GREEN", "status": "compliant", "action": "none"}],
            "provenance": {"skill": "spaarke-nda-review", "skill_version": "t", "standards": "Test v1"}}


CLAUSES = {"sections": [{"text": "5. Term. This lasts five (5) years."},
                        {"text": "8. Residuals. Information retained in the unaided memory of staff."}]}


# A small synthetic playbook and catalogue (the shapes render_word_playbook.py reads); no real agreement text.
PLAYBOOK = {"title": "Synthetic Test Playbook", "meta": {"version": "1", "side": "mutual", "status": "draft"},
            "intro": "A synthetic playbook for tests.",
            "topics": [{"id": "t.term", "priority": "Medium", "preferred": "Keep the term to two years.",
                        "fallback": "Three years at most.", "escalate": "A perpetual term.", "model_language": "The term is two years."},
                       {"id": "t.residuals", "priority": "High", "preferred": "Residuals clauses are excluded."}],
            "silent_topics": ["t.remedies"]}
CATALOGUE = {"topics": [{"id": "t.term", "title": "Term"}, {"id": "t.residuals", "title": "Residuals"},
                        {"id": "t.remedies", "title": "Remedies"}]}
PREFACE = [["h", "Review method"], ["para", "Review topic by topic."], ["bullet", "One comment per change."]]


def dumps(obj):
    return json.dumps(obj).encode("utf-8")


def stage_source(h, req, docx=CORPUS_DOC):
    with open(os.path.join(fakes.CORPUS, docx), "rb") as f:
        h.container.put(req.paths.source, f.read())


def stage_grid(h, req, reviews=2, clauses=True):
    """Stage a library-grid dispatch's inputs under in/library-grid/{attempt}/ (what the BFF does before it dispatches)."""
    prefix = req.paths.input_prefix
    h.container.put(prefix + "topics.json", dumps(TOPICS))
    for i in range(reviews):
        h.container.put(f"{prefix}reviews/d{i}.review.json", dumps(review(f"d{i}.docx")))
        if clauses:
            h.container.put(f"{prefix}clauses/d{i}.clauses.json", dumps(CLAUSES))


def run_message(h, operation, cfg=None, run_id=None):
    body, _ = fakes.envelope(operation=operation, run_id=run_id)
    req = parse_request(body)
    return body, req


def process(h, body, cfg=None):
    return main.process_message(fakes.received(body), h.queue, h.staging, cfg or config())


class EnvelopeTests(unittest.TestCase):
    def test_the_operation_set_is_intakes_two_plus_the_four_contract_operations(self):
        self.assertEqual(INTAKE_OPERATIONS, ("segment", "redline"))
        self.assertEqual(CONTRACT_OPERATIONS, ("review-segment", "markup", "library-grid", "export-playbook"))
        self.assertEqual(set(OPERATIONS), {"segment", "redline", "review-segment", "markup", "library-grid", "export-playbook"})

    def test_each_new_operation_is_accepted_and_keeps_the_closed_payload(self):
        for op in CONTRACT_OPERATIONS:
            with self.subTest(operation=op):
                body, sent = fakes.envelope(operation=op, dispatch_attempt=3)
                req = parse_request(body)
                self.assertEqual((req.operation, req.run_id, req.dispatch_attempt), (op, sent["subjectId"], 3))
                self.assertEqual(req.idempotency_key, f"IntakeEngine:{req.run_id}:{op}:3")
                self.assertEqual(set(sent["payload"]), {"operation", "runId", "dispatchAttempt"})

    def test_a_payload_with_paths_or_text_is_still_refused_for_a_new_operation(self):
        for op in ("library-grid", "export-playbook"):
            for extra in ({"blob": "x/y"}, {"text": "clause text"}):
                with self.subTest(operation=op, extra=extra):
                    body, _ = fakes.envelope(operation=op, payload_extra=extra)
                    with self.assertRaises(InvalidEnvelope) as ctx:
                        parse_request(body)
                    self.assertEqual(ctx.exception.code, "payload_unknown_field")

    def test_an_unknown_operation_is_still_refused_with_a_code(self):
        for op in ("doc-checks", "summarise", "Markup", "library_grid", "export_playbook", "Export-Playbook", "export-playbook ", ""):
            with self.subTest(operation=op):
                body, _ = fakes.envelope(operation=op)
                with self.assertRaises(InvalidEnvelope) as ctx:
                    parse_request(body)
                self.assertEqual(ctx.exception.code, "unknown_operation")

    def test_staging_paths(self):
        req = parse_request(fakes.envelope(operation="library-grid", dispatch_attempt=2)[0])
        rid = req.run_id
        self.assertEqual(req.paths.input_prefix, f"{rid}/in/library-grid/2/")
        self.assertEqual(req.paths.out_prefix, f"{rid}/out/library-grid/2/")
        self.assertEqual(req.paths.marker, f"{rid}/markers/library-grid/2.json")
        export = parse_request(fakes.envelope(operation="export-playbook", dispatch_attempt=5)[0])
        self.assertEqual(export.paths.input_prefix, f"{export.run_id}/in/export-playbook/5/")
        self.assertEqual(export.paths.out_prefix, f"{export.run_id}/out/export-playbook/5/")
        self.assertEqual(export.paths.output("playbook.docx"), f"{export.run_id}/out/export-playbook/5/playbook.docx")
        self.assertEqual(export.paths.marker, f"{export.run_id}/markers/export-playbook/5.json")
        markup = parse_request(fakes.envelope(operation="markup", dispatch_attempt=4)[0])
        self.assertEqual(markup.paths.clause_topics, f"{markup.run_id}/in/markup/4/clause-topics.json")
        self.assertEqual(markup.paths.source, f"{markup.run_id}/in/source.docx")
        redline = parse_request(fakes.envelope(operation="redline", dispatch_attempt=1)[0])
        self.assertEqual(redline.paths.plan, redline.paths.input_prefix + "plan.json")  # redline's own layout is unchanged


class ReviewSegmentTests(unittest.TestCase):
    def test_runs_segment_clauses_exactly_as_segment_and_writes_under_review_segment(self):
        h = Harness()
        results = {}
        for op in ("segment", "review-segment"):
            body, req = run_message(h, op)
            stage_source(h, req)
            self.assertEqual(process(h, body), engines.OUTCOME_COMPLETED)
            results[op] = h.container.blobs[req.paths.output("clauses.json")][0]
            self.assertEqual(h.container.names(req.paths.out_prefix), [req.paths.output("clauses.json")])
        self.assertEqual(results["segment"], results["review-segment"])
        self.assertIn("sections", json.loads(results["review-segment"]))

    def test_the_completion_names_the_operation_and_carries_ids_and_codes_only(self):
        h = Harness()
        body, req = run_message(h, "review-segment")
        stage_source(h, req)
        process(h, body)
        _, doc = completion(h)
        self.assertEqual(doc["payload"], {
            "operation": "review-segment", "runId": req.run_id, "dispatchAttempt": 1, "outcome": "completed",
            "checkOutcome": None, "refusedEdits": [], "refusedBookmarks": []})

    def test_a_file_that_is_not_a_docx_is_input_invalid(self):
        h = Harness()
        body, req = run_message(h, "review-segment")
        h.container.put(req.paths.source, b"not a docx")
        self.assertEqual(process(h, body), engines.OUTCOME_INPUT_INVALID)
        self.assertEqual(h.container.names(req.paths.out_prefix), [])


class MarkupTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        # A real document with tracked changes, made by the redline engine from the synthetic nda-01 and its golden plan.
        h, req, result = run_redline_message(golden_plan())
        assert result == engines.OUTCOME_COMPLETED
        cls.marked_up = h.container.blobs[req.paths.output(engines.INTERNAL)][0]

    def stage(self, h, req):
        h.container.put(req.paths.source, self.marked_up)

    def test_runs_markup_reader_and_stores_its_stdout_as_markup_json(self):
        h = Harness()
        body, req = run_message(h, "markup")
        self.stage(h, req)
        self.assertEqual(process(h, body), engines.OUTCOME_COMPLETED)
        self.assertEqual(h.container.names(req.paths.out_prefix), [req.paths.output("markup.json")])
        changes = json.loads(h.container.blobs[req.paths.output("markup.json")][0])
        self.assertTrue(changes["changes"], "the redline's tracked changes are listed")
        _, doc = completion(h)
        self.assertEqual((doc["payload"]["outcome"], doc["payload"]["checkOutcome"], doc["payload"]["refusedEdits"]),
                         ("completed", None, []))

    def test_the_optional_clause_topics_file_is_passed_when_staged(self):
        h = Harness()
        body, req = run_message(h, "markup")
        self.stage(h, req)
        h.container.put(req.paths.clause_topics, dumps({"1": ["nda.term"]}))
        with mock.patch.object(engines, "_run", wraps=engines._run) as run:
            self.assertEqual(process(h, body), engines.OUTCOME_COMPLETED)
        (_, script, args, _), _ = run.call_args
        self.assertEqual(script, "markup_reader.py")
        self.assertEqual(args[1], "--clause-topics")
        self.assertTrue(args[2].endswith("clause-topics.json"))

    def test_without_the_optional_file_the_engine_gets_the_source_only(self):
        h = Harness()
        body, req = run_message(h, "markup")
        self.stage(h, req)
        with mock.patch.object(engines, "_run", wraps=engines._run) as run:
            process(h, body)
        (_, _, args, _), _ = run.call_args
        self.assertEqual(len(args), 1)

    def test_an_oversized_clause_topics_file_is_input_invalid_and_nothing_runs(self):
        h = Harness()
        body, req = run_message(h, "markup")
        self.stage(h, req)
        h.container.put(req.paths.clause_topics, b"x" * (engines.MARKUP_MAX_CLAUSE_TOPICS_BYTES + 1))
        with mock.patch.object(engines, "_run") as run:
            self.assertEqual(process(h, body), engines.OUTCOME_INPUT_INVALID)
        run.assert_not_called()

    def test_a_clause_topics_file_larger_than_its_listing_said_is_input_invalid_after_download_and_nothing_runs(self):
        h = Harness()
        body, req = run_message(h, "markup")
        self.stage(h, req)
        h.container.put(req.paths.clause_topics, b"x" * (engines.MARKUP_MAX_CLAUSE_TOPICS_BYTES + 1))
        # the listing is advisory: it reports a size under the cap, the bytes received are over it
        with mock.patch.object(h.staging, "list_blobs", return_value=[(req.paths.clause_topics, 10)]), \
                mock.patch.object(engines, "_run") as run:
            self.assertEqual(process(h, body), engines.OUTCOME_INPUT_INVALID)
        run.assert_not_called()
        self.assertEqual(h.container.names(req.paths.out_prefix), [])

    def test_a_file_that_is_not_a_docx_is_input_invalid(self):
        h = Harness()
        body, req = run_message(h, "markup")
        h.container.put(req.paths.source, b"PK\x03\x04 but not a package")
        self.assertEqual(process(h, body), engines.OUTCOME_INPUT_INVALID)
        self.assertEqual(h.container.names(req.paths.out_prefix), [])

    def test_exit_codes_map_to_outcomes(self):
        settings = config().engine_settings
        for rc, out, expected in ((0, b'{"changes":[]}', engines.OUTCOME_COMPLETED),
                                  (2, b"", engines.OUTCOME_INPUT_INVALID),
                                  (1, b"", engines.OUTCOME_CONTRACT_ERROR),
                                  (3, b"", engines.OUTCOME_CONTRACT_ERROR),
                                  (0, b"not json", engines.OUTCOME_CONTRACT_ERROR),
                                  (0, b"[]", engines.OUTCOME_CONTRACT_ERROR)):
            with self.subTest(rc=rc, out=out), mock.patch.object(engines, "_run", return_value=(rc, out, b"")):
                import tempfile
                with tempfile.TemporaryDirectory() as d:
                    result = engines.run_markup(settings, "src.docx", None, d, 10**12)
                self.assertEqual(result.outcome, expected)
                if expected != engines.OUTCOME_COMPLETED:
                    self.assertEqual(result.outputs, {})


class LibraryGridTests(unittest.TestCase):
    def test_runs_library_grid_over_its_own_input_prefix_and_writes_the_grid(self):
        h = Harness()
        body, req = run_message(h, "library-grid")
        stage_grid(h, req, reviews=3)
        with mock.patch.object(h.staging, "download_to", wraps=h.staging.download_to) as download:
            self.assertEqual(process(h, body), engines.OUTCOME_COMPLETED)
        # no source document: only this dispatch's own inputs are downloaded
        self.assertTrue(all(c.args[0].startswith(req.paths.input_prefix) for c in download.call_args_list))
        self.assertNotIn(req.paths.source, [c.args[0] for c in download.call_args_list])
        self.assertEqual(h.container.names(req.paths.out_prefix),
                         sorted([req.paths.output("grid.html"), req.paths.output("grid.xlsx")]))
        xlsx = h.container.blobs[req.paths.output("grid.xlsx")][0]
        self.assertEqual(xlsx[:2], b"PK")
        with zipfile.ZipFile(__import__("io").BytesIO(xlsx)) as z:
            self.assertIn("[Content_Types].xml", z.namelist())
        html = h.container.blobs[req.paths.output("grid.html")][0].decode("utf-8")
        self.assertIn("3 documents", html)
        self.assertNotIn("<script", html)
        _, doc = completion(h)
        self.assertEqual((doc["payload"]["outcome"], doc["payload"]["checkOutcome"], doc["payload"]["refusedEdits"]),
                         ("completed", None, []))

    def test_clauses_are_optional(self):
        h = Harness()
        body, req = run_message(h, "library-grid")
        stage_grid(h, req, reviews=1, clauses=False)
        self.assertEqual(process(h, body), engines.OUTCOME_COMPLETED)

    def test_other_runs_inputs_are_never_read(self):
        h = Harness()
        body, req = run_message(h, "library-grid")
        stage_grid(h, req, reviews=1)
        other = parse_request(fakes.envelope(operation="library-grid")[0])
        stage_grid(h, other, reviews=1)
        other_attempt = parse_request(fakes.envelope(operation="library-grid", run_id=req.run_id, dispatch_attempt=2)[0])
        stage_grid(h, other_attempt, reviews=20)
        self.assertEqual(process(h, body), engines.OUTCOME_COMPLETED)
        self.assertIn("1 documents", h.container.blobs[req.paths.output("grid.html")][0].decode("utf-8"))

    def breach(self, stage, expected_outcome=engines.OUTCOME_INPUT_INVALID):
        h = Harness()
        body, req = run_message(h, "library-grid")
        stage(h, req)
        with mock.patch.object(h.staging, "download_to") as download, mock.patch.object(engines, "_run") as run:
            self.assertEqual(process(h, body), expected_outcome)
        download.assert_not_called()  # the bounds are checked on the listing, before any download
        run.assert_not_called()  # and before the engine runs
        self.assertEqual(h.container.names(req.paths.out_prefix), [])
        _, doc = completion(h)
        self.assertEqual(doc["payload"]["outcome"], "input_invalid")

    def test_the_limits_mirror_the_bffs(self):
        self.assertEqual((engines.LIBRARY_GRID_MAX_REVIEW_FILES, engines.LIBRARY_GRID_MAX_CLAUSES_FILES,
                          engines.LIBRARY_GRID_MAX_TOTAL_BYTES, engines.LIBRARY_GRID_MAX_FILE_BYTES),
                         (25, 25, 10 * 1024 * 1024, 2 * 1024 * 1024))

    def test_twenty_five_reviews_are_accepted_and_twenty_six_are_not(self):
        prefix = "r/in/library-grid/1/"
        ok = [(prefix + "topics.json", 10)] + [(f"{prefix}reviews/d{i}.review.json", 10) for i in range(25)]
        self.assertIsNotNone(engines.library_grid_inputs(prefix, ok))
        self.assertIsNone(engines.library_grid_inputs(prefix, ok + [(f"{prefix}reviews/d25.review.json", 10)]))

    def test_too_many_review_files_is_input_invalid(self):
        self.breach(lambda h, req: stage_grid(h, req, reviews=26, clauses=False))

    def test_too_many_clauses_files_is_input_invalid(self):
        def stage(h, req):
            stage_grid(h, req, reviews=1, clauses=False)
            for i in range(26):
                h.container.put(f"{req.paths.input_prefix}clauses/c{i}.clauses.json", dumps(CLAUSES))
        self.breach(stage)

    def test_a_file_over_two_megabytes_is_input_invalid(self):
        def stage(h, req):
            stage_grid(h, req, reviews=1)
            h.container.put(f"{req.paths.input_prefix}reviews/big.review.json", b"x" * (2 * 1024 * 1024 + 1))
        self.breach(stage)

    def test_a_file_of_exactly_two_megabytes_is_within_the_bound(self):
        prefix = "r/in/library-grid/1/"
        listing = [(prefix + "topics.json", 2 * 1024 * 1024), (prefix + "reviews/a.review.json", 10)]
        self.assertIsNotNone(engines.library_grid_inputs(prefix, listing))

    def test_inputs_over_ten_megabytes_in_total_are_input_invalid(self):
        def stage(h, req):
            stage_grid(h, req, reviews=1, clauses=False)
            for i in range(6):  # 6 x 1.9 MB: each file within its bound, the total is not
                h.container.put(f"{req.paths.input_prefix}reviews/f{i}.review.json", b"x" * int(1.9 * 1024 * 1024))
        self.breach(stage)

    def test_exactly_ten_megabytes_is_within_the_bound(self):
        prefix = "r/in/library-grid/1/"
        listing = [(prefix + "topics.json", 2 * 1024 * 1024)] + [
            (f"{prefix}reviews/f{i}.review.json", 2 * 1024 * 1024) for i in range(4)]
        self.assertIsNotNone(engines.library_grid_inputs(prefix, listing))
        listing.append((prefix + "clauses/x.clauses.json", 1))
        self.assertIsNone(engines.library_grid_inputs(prefix, listing))

    def test_a_missing_topics_file_or_no_review_is_input_invalid(self):
        def no_topics(h, req):
            h.container.put(f"{req.paths.input_prefix}reviews/a.review.json", dumps(review()))
        self.breach(no_topics)

        def no_review(h, req):
            h.container.put(req.paths.input_prefix + "topics.json", dumps(TOPICS))
        self.breach(no_review)

    def test_a_name_with_a_dot_dot_segment_is_input_invalid_and_nothing_is_downloaded(self):
        def stage(h, req):
            stage_grid(h, req, reviews=1)
            h.container.put(req.paths.input_prefix + "reviews/../x.review.json", dumps(review()))
        self.breach(stage)

    def test_a_blob_under_another_runs_prefix_is_input_invalid_and_nothing_is_downloaded(self):
        # The listing is made to return it (a real prefix listing would not), so the startswith guard itself is what refuses.
        def stage(h, req):
            stage_grid(h, req, reviews=1)
            other = parse_request(fakes.envelope(operation="library-grid")[0])
            h.container.put(other.paths.input_prefix + "reviews/z.review.json", dumps(review()))
            h.container.unfiltered = True
        self.breach(stage)

    def test_a_blob_larger_than_its_listed_size_is_input_invalid_and_the_engine_does_not_run(self):
        h = Harness()
        body, req = run_message(h, "library-grid")
        stage_grid(h, req, reviews=1)
        big = f"{req.paths.input_prefix}reviews/big.review.json"
        h.container.put(big, b"x" * (engines.LIBRARY_GRID_MAX_FILE_BYTES + 1))
        h.container.listed_sizes[big] = 10  # the listing claims 10 bytes
        with mock.patch.object(engines, "_run") as run:
            self.assertEqual(process(h, body), engines.OUTCOME_INPUT_INVALID)
        run.assert_not_called()
        self.assertEqual(h.container.names(req.paths.out_prefix), [])
        _, doc = completion(h)
        self.assertEqual(doc["payload"]["outcome"], "input_invalid")

    def test_downloads_that_exceed_the_total_bound_despite_small_listed_sizes_are_input_invalid(self):
        h = Harness()
        body, req = run_message(h, "library-grid")
        stage_grid(h, req, reviews=1, clauses=False)
        for i in range(6):  # 6 x 1.9 MB real bytes, each listed as 10 bytes
            name = f"{req.paths.input_prefix}reviews/f{i}.review.json"
            h.container.put(name, b"x" * int(1.9 * 1024 * 1024))
            h.container.listed_sizes[name] = 10
        with mock.patch.object(engines, "_run") as run:
            self.assertEqual(process(h, body), engines.OUTCOME_INPUT_INVALID)
        run.assert_not_called()

    def test_the_listing_is_abandoned_as_soon_as_a_count_bound_is_exceeded(self):
        prefix = "r/in/library-grid/1/"
        seen = []

        def listing():
            for i in range(1000):
                seen.append(i)
                yield f"{prefix}reviews/d{i}.review.json", 10
        self.assertIsNone(engines.library_grid_inputs(prefix, listing()))
        self.assertEqual(len(seen), engines.LIBRARY_GRID_MAX_REVIEW_FILES + 1)
        seen.clear()

        def clause_listing():
            for i in range(1000):
                seen.append(i)
                yield f"{prefix}clauses/d{i}.clauses.json", 10
        self.assertIsNone(engines.library_grid_inputs(prefix, clause_listing()))
        self.assertEqual(len(seen), engines.LIBRARY_GRID_MAX_CLAUSES_FILES + 1)

    def test_the_staging_listing_is_lazy_so_an_early_exit_reads_no_further(self):
        h = Harness()
        body, req = run_message(h, "library-grid")
        stage_grid(h, req, reviews=40, clauses=False)
        self.assertIsNone(engines.library_grid_inputs(req.paths.input_prefix, h.staging.list_blobs(req.paths.input_prefix)))
        self.assertLess(h.container.listed, 40)

    def test_anything_outside_the_closed_layout_is_input_invalid(self):
        for stray in ("reviews/sub/a.review.json", "reviews/a.json", "clauses/a.json", "other/a.json", "reviews/.hidden.review.json",
                      "reviews/..\\x.review.json", "notes.txt"):
            with self.subTest(stray=stray):
                def stage(h, req, stray=stray):
                    stage_grid(h, req, reviews=1)
                    h.container.put(req.paths.input_prefix + stray, b"{}")
                self.breach(stage)

    def test_an_invalid_review_is_input_invalid_from_the_engine_and_writes_nothing(self):
        h = Harness()
        body, req = run_message(h, "library-grid")
        stage_grid(h, req, reviews=1)
        bad = review("bad.docx")
        bad["topics"] = [{"topic": "nda.term", "rating": "PURPLE", "status": "fallback"}]
        h.container.put(f"{req.paths.input_prefix}reviews/bad.review.json", dumps(bad))
        self.assertEqual(process(h, body), engines.OUTCOME_INPUT_INVALID)
        self.assertEqual(h.container.names(req.paths.out_prefix), [])

    def test_exit_codes_map_to_outcomes(self):
        import tempfile
        settings = config().engine_settings
        for rc, make_outputs, expected in ((0, True, engines.OUTCOME_COMPLETED),
                                           (0, False, engines.OUTCOME_CONTRACT_ERROR),
                                           (2, False, engines.OUTCOME_INPUT_INVALID),
                                           (1, False, engines.OUTCOME_CONTRACT_ERROR),
                                           (3, False, engines.OUTCOME_CONTRACT_ERROR)):
            with self.subTest(rc=rc, make_outputs=make_outputs), tempfile.TemporaryDirectory() as d:
                out = os.path.join(d, "out")
                os.makedirs(out)

                def fake_run(settings_, script, args, deadline, rc=rc, make_outputs=make_outputs, out=out):
                    self.assertEqual(script, "library_grid.py")
                    if make_outputs:
                        for name in ("grid.xlsx", "grid.html"):
                            with open(os.path.join(out, name), "wb") as f:
                                f.write(b"x")
                    return rc, b"", b""
                with mock.patch.object(engines, "_run", side_effect=fake_run):
                    result = engines.run_library_grid(settings, os.path.join(d, "in"), out, 10**12)
                self.assertEqual(result.outcome, expected)
                self.assertEqual(sorted(result.outputs) if expected == engines.OUTCOME_COMPLETED else result.outputs,
                                 ["grid.html", "grid.xlsx"] if expected == engines.OUTCOME_COMPLETED else {})


class ExportPlaybookTests(unittest.TestCase):
    def stage(self, h, req, preface=False, playbook=PLAYBOOK, catalogue=CATALOGUE):
        """Stage an export-playbook dispatch's inputs under in/export-playbook/{attempt}/ (what the BFF does before it dispatches)."""
        prefix = req.paths.input_prefix
        h.container.put(prefix + "playbook.json", dumps(playbook))
        h.container.put(prefix + "catalogue.json", dumps(catalogue))
        if preface:
            h.container.put(prefix + "preface.json", dumps(PREFACE))

    def test_runs_the_real_renderer_over_its_own_input_prefix_and_returns_playbook_docx(self):
        import docx
        import io
        h = Harness()
        body, req = run_message(h, "export-playbook")
        self.stage(h, req, preface=True)
        with mock.patch.object(h.staging, "download_to", wraps=h.staging.download_to) as download:
            self.assertEqual(process(h, body), engines.OUTCOME_COMPLETED)
        # no source document: only this dispatch's own inputs are downloaded
        self.assertTrue(all(c.args[0].startswith(req.paths.input_prefix) for c in download.call_args_list))
        self.assertNotIn(req.paths.source, [c.args[0] for c in download.call_args_list])
        self.assertEqual(h.container.names(req.paths.out_prefix), [req.paths.output("playbook.docx")])
        data = h.container.blobs[req.paths.output("playbook.docx")][0]
        self.assertEqual(data[:2], b"PK")
        document = docx.Document(io.BytesIO(data))
        self.assertEqual(len(document.tables), 1)
        self.assertEqual([c.text for c in document.tables[0].rows[0].cells], ["Topic", "Instructions", "Example Text", "Compromise Positions"])
        self.assertEqual(len(document.tables[0].rows), 1 + 3)  # two topics and one silent topic
        self.assertIn("Review topic by topic.", [p.text for p in document.paragraphs])  # the staged preface is rendered
        _, doc = completion(h)
        self.assertEqual(doc["payload"], {
            "operation": "export-playbook", "runId": req.run_id, "dispatchAttempt": 1, "outcome": "completed",
            "checkOutcome": None, "refusedEdits": [], "refusedBookmarks": []})

    def test_the_preface_is_optional(self):
        import docx
        import io
        h = Harness()
        body, req = run_message(h, "export-playbook")
        self.stage(h, req)
        self.assertEqual(process(h, body), engines.OUTCOME_COMPLETED)
        document = docx.Document(io.BytesIO(h.container.blobs[req.paths.output("playbook.docx")][0]))
        self.assertNotIn("Review topic by topic.", [p.text for p in document.paragraphs])

    def test_the_command_always_checks_and_never_picks_topic_ids_and_passes_the_preface_only_when_staged(self):
        for preface in (False, True):
            with self.subTest(preface=preface):
                h = Harness()
                body, req = run_message(h, "export-playbook")
                self.stage(h, req, preface=preface)
                with mock.patch.object(engines, "_run", wraps=engines._run) as run:
                    self.assertEqual(process(h, body), engines.OUTCOME_COMPLETED)
                (_, script, args, _), _ = run.call_args
                self.assertEqual(script, "render_word_playbook.py")
                self.assertTrue(args[0].endswith("playbook.json") and args[1].endswith("catalogue.json"))
                self.assertEqual(args[2], "--out")
                self.assertTrue(args[3].endswith("playbook.docx"))
                self.assertEqual(args[4], "--check")
                self.assertNotIn("--topic-ids", args)
                self.assertEqual(len(args), 7 if preface else 5)
                if preface:
                    self.assertEqual(args[5], "--preface")
                    self.assertTrue(args[6].endswith("preface.json"))

    def test_other_runs_inputs_are_never_read(self):
        h = Harness()
        body, req = run_message(h, "export-playbook")
        self.stage(h, req)
        other = parse_request(fakes.envelope(operation="export-playbook")[0])
        self.stage(h, other, preface=True)
        other_attempt = parse_request(fakes.envelope(operation="export-playbook", run_id=req.run_id, dispatch_attempt=2)[0])
        self.stage(h, other_attempt, preface=True)
        with mock.patch.object(engines, "_run", wraps=engines._run) as run:
            self.assertEqual(process(h, body), engines.OUTCOME_COMPLETED)
        (_, _, args, _), _ = run.call_args
        self.assertNotIn("--preface", args)

    def breach(self, stage):
        h = Harness()
        body, req = run_message(h, "export-playbook")
        stage(h, req)
        with mock.patch.object(h.staging, "download_to") as download, mock.patch.object(engines, "_run") as run:
            self.assertEqual(process(h, body), engines.OUTCOME_INPUT_INVALID)
        download.assert_not_called()  # the bounds and the layout are checked on the listing, before any download
        run.assert_not_called()  # and before the engine runs
        self.assertEqual(h.container.names(req.paths.out_prefix), [])
        _, doc = completion(h)
        self.assertEqual(doc["payload"]["outcome"], "input_invalid")

    def test_the_limits_mirror_the_bffs(self):
        self.assertEqual((engines.EXPORT_PLAYBOOK_MAX_FILE_BYTES, engines.EXPORT_PLAYBOOK_MAX_TOTAL_BYTES),
                         (2 * 1024 * 1024, 4 * 1024 * 1024))

    def test_a_missing_playbook_or_catalogue_is_input_invalid(self):
        def no_playbook(h, req):
            h.container.put(req.paths.input_prefix + "catalogue.json", dumps(CATALOGUE))
        self.breach(no_playbook)

        def no_catalogue(h, req):
            h.container.put(req.paths.input_prefix + "playbook.json", dumps(PLAYBOOK))
        self.breach(no_catalogue)

        def only_preface(h, req):
            h.container.put(req.paths.input_prefix + "preface.json", dumps(PREFACE))
        self.breach(only_preface)
        self.breach(lambda h, req: None)

    def test_anything_outside_the_closed_layout_is_input_invalid(self):
        for stray in ("notes.txt", "playbook.JSON", "topics.json", "sub/preface.json", "reviews/a.review.json", ".hidden", "playbook.json/x",
                      "..\\catalogue.json", "preface.json.bak"):
            with self.subTest(stray=stray):
                def stage(h, req, stray=stray):
                    self.stage(h, req)
                    h.container.put(req.paths.input_prefix + stray, b"{}")
                self.breach(stage)

    def test_a_blob_under_another_runs_prefix_is_input_invalid_and_nothing_is_downloaded(self):
        # The listing is made to return it (a real prefix listing would not), so the startswith guard itself is what refuses.
        def stage(h, req):
            self.stage(h, req)
            other = parse_request(fakes.envelope(operation="export-playbook")[0])
            h.container.put(other.paths.input_prefix + "preface.json", dumps(PREFACE))
            h.container.unfiltered = True
        self.breach(stage)

    def test_a_file_over_two_megabytes_is_input_invalid(self):
        for name in ("playbook.json", "catalogue.json", "preface.json"):
            with self.subTest(name=name):
                def stage(h, req, name=name):
                    self.stage(h, req)
                    h.container.put(req.paths.input_prefix + name, b"x" * (2 * 1024 * 1024 + 1))
                self.breach(stage)

    def test_a_file_of_exactly_two_megabytes_and_exactly_four_in_total_are_within_the_bounds(self):
        prefix = "r/in/export-playbook/1/"
        two = 2 * 1024 * 1024
        listing = [(prefix + "playbook.json", two), (prefix + "catalogue.json", two)]
        self.assertEqual(engines.export_playbook_inputs(prefix, listing),
                         [(prefix + "playbook.json", "playbook.json"), (prefix + "catalogue.json", "catalogue.json")])
        self.assertIsNone(engines.export_playbook_inputs(prefix, [*listing, (prefix + "preface.json", 1)]))  # 4 MB + 1 byte

    def test_inputs_over_four_megabytes_in_total_are_input_invalid(self):
        def stage(h, req):
            prefix = req.paths.input_prefix
            for name in ("playbook.json", "catalogue.json"):  # each within its bound, together at the total bound
                h.container.put(prefix + name, b"x" * (2 * 1024 * 1024))
            h.container.put(prefix + "preface.json", b"x")
        self.breach(stage)

    def test_a_blob_larger_than_its_listed_size_is_input_invalid_and_the_engine_does_not_run(self):
        h = Harness()
        body, req = run_message(h, "export-playbook")
        self.stage(h, req)
        big = req.paths.input_prefix + "preface.json"
        h.container.put(big, b"x" * (engines.EXPORT_PLAYBOOK_MAX_FILE_BYTES + 1))
        h.container.listed_sizes[big] = 10  # the listing claims 10 bytes
        with mock.patch.object(engines, "_run") as run:
            self.assertEqual(process(h, body), engines.OUTCOME_INPUT_INVALID)
        run.assert_not_called()
        self.assertEqual(h.container.names(req.paths.out_prefix), [])
        _, doc = completion(h)
        self.assertEqual(doc["payload"]["outcome"], "input_invalid")

    def test_downloads_that_exceed_the_total_bound_despite_small_listed_sizes_are_input_invalid(self):
        h = Harness()
        body, req = run_message(h, "export-playbook")
        for name in ("playbook.json", "catalogue.json", "preface.json"):  # 3 x 1.9 MB real bytes (5.7 MB), each listed as 10 bytes
            blob = req.paths.input_prefix + name
            h.container.put(blob, b"x" * int(1.9 * 1024 * 1024))
            h.container.listed_sizes[blob] = 10
        with mock.patch.object(engines, "_run") as run:
            self.assertEqual(process(h, body), engines.OUTCOME_INPUT_INVALID)
        run.assert_not_called()
        self.assertEqual(h.container.names(req.paths.out_prefix), [])

    def test_the_listing_is_abandoned_at_the_first_breach(self):
        prefix = "r/in/export-playbook/1/"
        seen = []

        def listing():
            yield prefix + "stray.txt", 10
            for i in range(1000):
                seen.append(i)
                yield prefix + "playbook.json", 10
        self.assertIsNone(engines.export_playbook_inputs(prefix, listing()))
        self.assertEqual(seen, [])

    def test_an_invalid_playbook_catalogue_or_preface_is_input_invalid_from_the_engine_and_writes_nothing(self):
        bad_playbook = {k: v for k, v in PLAYBOOK.items() if k != "topics"}
        for label, kwargs, preface in (("playbook", {"playbook": bad_playbook}, None),
                                       ("catalogue", {"catalogue": {"nothing": []}}, None),
                                       ("preface kind", {}, [["unknown-kind", "text"]]),
                                       ("preface shape", {}, {"not": "a list"})):
            with self.subTest(label=label):
                h = Harness()
                body, req = run_message(h, "export-playbook")
                self.stage(h, req, **kwargs)
                if preface is not None:
                    h.container.put(req.paths.input_prefix + "preface.json", dumps(preface))
                self.assertEqual(process(h, body), engines.OUTCOME_INPUT_INVALID)
                self.assertEqual(h.container.names(req.paths.out_prefix), [])
                _, doc = completion(h)
                self.assertEqual(doc["payload"]["outcome"], "input_invalid")

    def test_exit_codes_and_stdout_map_to_outcomes(self):
        import tempfile
        settings = config().engine_settings
        good = b'{"out": "x.docx", "rows": 3, "checked": true}\n'
        cases = (
            (0, good, True, engines.OUTCOME_COMPLETED),
            (0, good, False, engines.OUTCOME_CONTRACT_ERROR),  # exit 0 but no playbook.docx
            (0, b"", True, engines.OUTCOME_CONTRACT_ERROR),
            (0, b"not json", True, engines.OUTCOME_CONTRACT_ERROR),
            (0, b"\xff\xfe", True, engines.OUTCOME_CONTRACT_ERROR),
            (0, b"[]", True, engines.OUTCOME_CONTRACT_ERROR),
            (0, b'{"out": "x.docx", "rows": 3, "checked": false}', True, engines.OUTCOME_CONTRACT_ERROR),
            (0, b'{"out": "x.docx", "rows": 3, "checked": "true"}', True, engines.OUTCOME_CONTRACT_ERROR),
            (0, b'{"out": "x.docx", "rows": 3, "checked": 1}', True, engines.OUTCOME_CONTRACT_ERROR),
            (0, b'{"out": "x.docx", "rows": 3}', True, engines.OUTCOME_CONTRACT_ERROR),
            (0, b'{"rows": 3, "checked": true}', True, engines.OUTCOME_CONTRACT_ERROR),
            (0, b'{"out": "x.docx", "checked": true}', True, engines.OUTCOME_CONTRACT_ERROR),
            (0, b'{"out": "x.docx", "rows": "3", "checked": true}', True, engines.OUTCOME_CONTRACT_ERROR),
            (0, b'{"out": "x.docx", "rows": 3, "checked": true, "extra": 1}', True, engines.OUTCOME_CONTRACT_ERROR),
            (2, b"", False, engines.OUTCOME_INPUT_INVALID),
            (2, good, True, engines.OUTCOME_INPUT_INVALID),
            (3, b"", False, engines.OUTCOME_CONTRACT_ERROR),  # the renderer's own check of the file it wrote failed
            (3, good, True, engines.OUTCOME_CONTRACT_ERROR),
            (1, b"", False, engines.OUTCOME_CONTRACT_ERROR),
            (4, good, True, engines.OUTCOME_CONTRACT_ERROR),
        )
        for rc, stdout, make_docx, expected in cases:
            with self.subTest(rc=rc, stdout=stdout, make_docx=make_docx), tempfile.TemporaryDirectory() as d:
                out = os.path.join(d, "out")
                os.makedirs(out)

                def fake_run(settings_, script, args, deadline, make_docx=make_docx, rc=rc, stdout=stdout, out=out):
                    self.assertEqual(script, "render_word_playbook.py")
                    if make_docx:
                        with open(os.path.join(out, "playbook.docx"), "wb") as f:
                            f.write(b"x")
                    return rc, stdout, b""
                with mock.patch.object(engines, "_run", side_effect=fake_run):
                    result = engines.run_export_playbook(settings, os.path.join(d, "in"), out, 10**12)
                self.assertEqual(result.outcome, expected)
                self.assertEqual(sorted(result.outputs) if expected == engines.OUTCOME_COMPLETED else result.outputs,
                                 ["playbook.docx"] if expected == engines.OUTCOME_COMPLETED else {})

    def test_a_timeout_is_retryable_as_for_the_other_engines(self):
        import tempfile
        settings = config().engine_settings
        with tempfile.TemporaryDirectory() as d, self.assertRaises(engines.EngineRetryable) as ctx:
            engines.run_export_playbook(settings, d, d, 0)  # the deadline has passed: _run raises before it starts a child
        self.assertEqual(ctx.exception.code, "engine_timeout")
        h = Harness()
        body, req = run_message(h, "export-playbook")
        self.stage(h, req)
        with mock.patch.object(engines, "_run", side_effect=engines.EngineRetryable("engine_timeout")):
            self.assertEqual(process(h, body), "retry_scheduled")
        self.assertEqual(h.container.names(req.paths.out_prefix), [])
        self.assertEqual(h.completion_sender.sent, [])

    def test_a_contract_error_is_dead_lettered_poisoned_and_writes_nothing(self):
        h = Harness()
        body, req = run_message(h, "export-playbook")
        self.stage(h, req)
        with mock.patch.object(engines, "_run", return_value=(3, b"", b"stderr text that must not leave the job")):
            self.assertEqual(process(h, body), engines.OUTCOME_CONTRACT_ERROR)
        self.assertEqual([(r, d) for _, r, d in h.receiver.dead_lettered], [("Poisoned", "contract_error")])
        self.assertNotIn("stderr text", h.logs.getvalue())
        self.assertEqual(h.container.names(req.paths.out_prefix), [])


def docx_imports(source):
    """The top-level module names `source` imports that are python-docx's (`docx`): import statements only, so a comment or a
    string that mentions it is not one."""
    import ast
    found = []
    for node in ast.walk(ast.parse(source)):
        if isinstance(node, ast.Import):
            found += [a.name for a in node.names if a.name.split(".")[0] == "docx"]
        elif isinstance(node, ast.ImportFrom) and node.level == 0 and (node.module or "").split(".")[0] == "docx":
            found.append(node.module)
    return found


class EntrypointNeverImportsDocxTests(unittest.TestCase):
    """python-docx is imported ONLY by the renderer's child process (render_word_playbook.py). The entrypoint package stays
    free of it, so the job's own process never parses a document with it."""

    def test_the_scan_fires_on_an_import_of_docx(self):  # the must-fire control
        for source in ("import docx\n", "import docx.shared\n", "from docx import Document\n", "from docx.shared import Pt\n",
                       "import os, docx\n", "def f():\n    import docx\n", "import docx as d\n"):
            with self.subTest(source=source):
                self.assertTrue(docx_imports(source))

    def test_the_scan_does_not_fire_on_text_that_only_mentions_it(self):  # the must-not-fire control
        for source in ("# import docx\n", "x = 'import docx'\n", '"""import docx"""\n', "import os\nfrom . import engines\n",
                       "import docxtpl_not_it\n", "from mydocx import docx\n"):
            with self.subTest(source=source):
                self.assertEqual(docx_imports(source), [])

    def test_no_module_of_the_entrypoint_imports_it(self):
        import glob
        here = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
        modules = sorted(glob.glob(os.path.join(here, "entrypoint", "*.py")))
        self.assertIn("engines.py", [os.path.basename(m) for m in modules])  # the scan sees the package
        for path in modules:
            with self.subTest(module=os.path.basename(path)), open(path, encoding="utf-8") as f:
                self.assertEqual(docx_imports(f.read()), [])


class ContractErrorTests(unittest.TestCase):
    def test_a_contract_error_of_a_new_operation_is_dead_lettered_poisoned_like_the_intake_ones(self):
        h = Harness()
        body, req = run_message(h, "markup")
        stage_source(h, req)
        with mock.patch.object(engines, "_run", return_value=(1, b"", b"stderr text that must not leave the job")):
            self.assertEqual(process(h, body), engines.OUTCOME_CONTRACT_ERROR)
        self.assertEqual([(r, d) for _, r, d in h.receiver.dead_lettered], [("Poisoned", "contract_error")])
        self.assertNotIn("stderr text", h.logs.getvalue())
        self.assertEqual(h.container.names(req.paths.out_prefix), [])


class UnexpectedOperationTests(unittest.TestCase):
    def test_an_operation_no_branch_handles_is_contract_error_and_runs_no_engine(self):
        import dataclasses
        import tempfile
        h = Harness()
        body, req = run_message(h, "redline")
        stage_source(h, req)
        h.container.put(req.paths.plan, dumps(golden_plan()))
        odd = dataclasses.replace(req, operation="summarise")  # past the envelope check: only a coding error gets here
        with tempfile.TemporaryDirectory() as workdir, mock.patch.object(engines, "_run") as run, \
                mock.patch.object(engines, "run_redline") as redline:
            result = main._run_engines(odd, h.staging, config(), workdir, 10**12)
        self.assertEqual(result.outcome, engines.OUTCOME_CONTRACT_ERROR)
        self.assertEqual(result.outputs, {})
        run.assert_not_called()
        redline.assert_not_called()

    def test_redline_still_runs_as_a_redline(self):
        import tempfile
        h = Harness()
        body, req = run_message(h, "redline")
        stage_source(h, req)
        h.container.put(req.paths.plan, dumps(golden_plan()))
        with tempfile.TemporaryDirectory() as workdir, mock.patch.object(engines, "run_redline") as redline:
            main._run_engines(req, h.staging, config(), workdir, 10**12)
        redline.assert_called_once()


if __name__ == "__main__":
    unittest.main()
