"""Test helpers of the contract agents' engine operations (specialist-legal-agents-contracts-r2 task 014). Our own module: it depends
on intake's `fakes.py` (unchanged) and the entrypoint, never on the internals of intake's test files."""
import io
import json
import os
import sys
from types import SimpleNamespace

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from entrypoint import azure_io, engines, main  # noqa: E402
from entrypoint.envelope import parse_request  # noqa: E402
from tests import fakes  # noqa: E402


class ContractContainer(fakes.FakeContainer):
    """FakeContainer plus the SDK's listing (name + size), with two knobs a test turns to make the listing lie."""

    def __init__(self):
        super().__init__()
        self.listed_sizes = {}  # blob name -> the size the listing reports instead of the real one
        self.unfiltered = False  # True: the listing ignores the prefix (a misbehaving listing), so the engine's own guard is exercised
        self.listed = 0  # how many listing entries were produced (read lazily)

    def list_blobs(self, name_starts_with=""):
        names = sorted(self.blobs) if self.unfiltered else self.names(name_starts_with)
        for n in names:
            self.listed += 1
            yield SimpleNamespace(name=n, size=self.listed_sizes.get(n, len(self.blobs[n][0])))


def config():
    return main.Config(
        client_id="cid", servicebus_fqdn="ns.servicebus.windows.net", request_queue="intake-engine-requests",
        completion_queue="intake-engine-completions", staging_account_url="https://acct.blob.core.windows.net",
        staging_container="intake-staging",
        engine_settings=engines.EngineSettings(engines_dir=fakes.ENGINES_DIR, summary_intro=fakes.SUMMARY_INTRO))


class Harness:
    """Container + queue fakes wired to the real staging/queue classes (what a run of the job sees)."""

    def __init__(self):
        self.container = ContractContainer()
        self.staging = azure_io.BlobStaging(self.container)
        self.receiver = fakes.FakeReceiver()
        self.request_sender, self.completion_sender = fakes.FakeSender(), fakes.FakeSender()
        self.queue = azure_io.EngineQueue(self.receiver, self.request_sender, self.completion_sender)
        self.logs = io.StringIO()
        main.setup_logging(self.logs)


def completion(h):
    """The one completion message sent, and its parsed body."""
    (msg,) = h.completion_sender.sent
    return msg, json.loads(fakes.message_body(msg))


def golden_plan():
    with open(fakes.GOLDEN_PLAN, encoding="utf-8") as f:
        plan = json.load(f)
    plan["agreement"]["file_name"] = "nda-01-bluefin-harbor-mutual.docx"
    return plan


def run_redline_message(plan, cfg=None):
    """Stage the synthetic nda-01 and `plan` for a redline and run it for real: (harness, request, result)."""
    h = Harness()
    body, _ = fakes.envelope(operation="redline")
    req = parse_request(body)
    with open(os.path.join(fakes.CORPUS, "nda-01-bluefin-harbor-mutual.docx"), "rb") as f:
        h.container.put(req.paths.source, f.read())
    h.container.put(req.paths.plan, json.dumps(plan).encode())
    return h, req, main.process_message(fakes.received(body), h.queue, h.staging, cfg or config())
