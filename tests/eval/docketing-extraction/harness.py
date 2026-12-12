"""Docketing extraction probe harness (task 013, D-DK-17).

Arms:
  jps-structured-outputs  Azure OpenAI chat completions with a strict JSON schema, the shape a
                          catalog JPS Action takes behind a PublicContracts facade.
  content-understanding   Azure AI Content Understanding custom analyzer. BLOCKED on U-02 (no
                          owner-approved resource); the analyzer definition is generated but never
                          deployed by this script.

Backends:
  live    calls the deployment named in probe-config.json. Endpoint from the environment
          variable in endpointEnv; Entra token from the signed-in Azure CLI, held in memory.
  replay  re-scores the saved recording (offline, no network).
  oracle  answers from the labels (offline self-check: every metric must be 1.0).

Data rules (ADR-013, ADR-015): synthetic corpus only (every item must say synthetic: true);
the console gets ids, counts, timings and outcome codes only; model outputs (which quote the
synthetic text) are written only to the recording and results files under this folder.

Usage, from the repository root:
  python -E -P tests/eval/docketing-extraction/harness.py run   --run jps-gpt41mini-interpret --backend live
  python -E -P tests/eval/docketing-extraction/harness.py score --run jps-gpt41mini-interpret
  python -E -P tests/eval/docketing-extraction/harness.py run   --run jps-gpt41mini-interpret --backend oracle
  python -E -P tests/eval/docketing-extraction/harness.py cu-analyzer
  python -E -P tests/eval/docketing-extraction/harness.py prompt-info --run jps-gpt41mini-interpret
"""

from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import json
import math
import os
import pathlib
import re
import shutil
import subprocess
import sys
import time
from typing import Any, Dict, List, Optional, Tuple

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import scoring  # noqa: E402

REPO = HERE.parents[2]
EXIT_BLOCKED = 3


class Blocked(Exception):
    pass


# ---------------------------------------------------------------------------
# Loading
# ---------------------------------------------------------------------------


def load_json(path: pathlib.Path) -> Any:
    return json.loads(path.read_text(encoding="utf-8"))


def load_config() -> Dict[str, Any]:
    return load_json(HERE / "probe-config.json")


def load_corpus(cfg: Dict[str, Any], root: Optional[pathlib.Path] = None) -> Tuple[List[Dict[str, Any]], str]:
    root = root or REPO / cfg["corpus"]
    items = []
    h = hashlib.sha256()
    for p in sorted(root.rglob("NTC-*.json")):
        raw = p.read_bytes()
        h.update(p.name.encode("ascii") + b"\0" + raw)
        item = json.loads(raw.decode("utf-8"))
        if item.get("synthetic") is not True:
            raise SystemExit(f"refusing non-synthetic item {item.get('id')} (ADR-015, spec A6)")
        items.append(item)
    if not items:
        raise SystemExit(f"no corpus items under {root}")
    return items, h.hexdigest()


# ---------------------------------------------------------------------------
# Prompt and schema rendering (mirrors PromptSchemaRenderer: instruction + $choices + schema)
# ---------------------------------------------------------------------------


def types_for(catalog: Dict[str, Any], mode: str, item: Optional[Dict[str, Any]]) -> List[Dict[str, Any]]:
    if mode == "given-type":
        code = item["label"]["actionTypeCode"]
        return [t for t in catalog["actionTypes"] if t["code"] == code]
    return list(catalog["actionTypes"])


def render_system(jps: Dict[str, Any], catalog: Dict[str, Any], types: List[Dict[str, Any]], mode: str) -> str:
    ins = jps["instruction"]
    lines = [ins["role"], "", "TASK: " + ins["task"], "", "CONTEXT: " + ins["context"], "", "RULES:"]
    lines += [f"- {c}" for c in ins["constraints"]]
    if mode == "given-type":
        lines += ["- The Action type is already known; set actionTypeCode to it and extract its facts."]
    lines += ["", "ALLOWED ACTION TYPES (code: meaning | base date kind | number kind | facts):"]
    for t in types:
        lines.append(f"- {t['code']}: {t['description']} | {t['baseDate']} | {t['number']} | {', '.join(t['facts'])}")
    if mode != "given-type":
        lines.append(f"- {scoring.NONE_CODE}: none of the above (see rules).")
    used = []
    for t in types:
        for f in t["facts"]:
            if f not in used:
                used.append(f)
    lines += ["", "FACTS (name [type]: meaning; vocabulary when a code):"]
    for name in used:
        spec = catalog["facts"][name]
        voc = f" Vocabulary: {', '.join(spec['vocabulary'])}." if "vocabulary" in spec else ""
        lines.append(f"- {name} [{spec['type']}]: {spec['description']}{voc}")
    lines += ["", "FACT TYPES:"] + [f"- {k}: {v}" for k, v in catalog["factTypes"].items()]
    lines += ["", "BASE DATE KINDS:"] + [f"- {k}: {v}" for k, v in catalog["baseDateKinds"].items()]
    lines += ["", "NUMBER KINDS:"] + [f"- {k}: {v}" for k, v in catalog["numberKinds"].items()]
    return "\n".join(lines)


def render_schema(catalog: Dict[str, Any], types: List[Dict[str, Any]], mode: str) -> Dict[str, Any]:
    codes = [t["code"] for t in types] + ([] if mode == "given-type" else [scoring.NONE_CODE])
    fact_names = []
    for t in types:
        for f in t["facts"]:
            if f not in fact_names:
                fact_names.append(f)
    s = {"type": "string"}
    return {
        "type": "object",
        "additionalProperties": False,
        "required": ["actionTypeCode", "confidence", "baseDate", "assetNumber", "facts"],
        "properties": {
            "actionTypeCode": {"type": "string", "enum": codes},
            "confidence": {"type": "number"},
            "baseDate": {
                "type": "object", "additionalProperties": False, "required": ["kind", "value", "quote"],
                "properties": {"kind": {"type": "string", "enum": list(catalog["baseDateKinds"]) + [scoring.NONE_CODE]}, "value": s, "quote": s},
            },
            "assetNumber": {
                "type": "object", "additionalProperties": False, "required": ["numberKind", "normalised", "quote"],
                "properties": {"numberKind": {"type": "string", "enum": list(catalog["numberKinds"]) + [scoring.NONE_CODE]}, "normalised": s, "quote": s},
            },
            "facts": {
                "type": "array",
                "items": {
                    "type": "object", "additionalProperties": False, "required": ["name", "values", "quote"],
                    "properties": {"name": {"type": "string", "enum": fact_names}, "values": {"type": "array", "items": s}, "quote": s},
                },
            },
        },
    }


def render_user(item: Dict[str, Any]) -> str:
    lines = [f"Item channel: {item['channel']}"]
    email = item.get("email")
    if email:
        lines += [f"From (metadata, not quotable): {email['from']}", f"Sent (metadata, not quotable): {email['sentAt']}"]
    for name, text in scoring.item_parts(item):
        title = name
        if name.startswith("attachment."):
            title += f" ({item['attachments'][int(name.split('.')[1])]['fileName']}, PDF text)"
        elif name == "document":
            title += f" ({item['document']['fileName']}, PDF text)"
        lines += ["", f"=== {title} ===", text]
    return "\n".join(lines)


def prompt_version(jps: Dict[str, Any], catalog: Dict[str, Any]) -> str:
    blob = json.dumps({"jps": jps, "catalog": catalog}, sort_keys=True).encode("utf-8")
    return "sha256:" + hashlib.sha256(blob).hexdigest()[:16]


# ---------------------------------------------------------------------------
# Backends
# ---------------------------------------------------------------------------


def oracle_answer(item: Dict[str, Any]) -> Dict[str, Any]:
    lab = item["label"]
    if lab["kind"] == "negative":
        an = lab.get("assetMatch")
        return {
            "actionTypeCode": scoring.NONE_CODE, "confidence": 1.0,
            "baseDate": {"kind": scoring.NONE_CODE, "value": "", "quote": ""},
            "assetNumber": {"numberKind": an["numberKind"], "normalised": an["normalised"], "quote": an["span"]["text"]} if an
            else {"numberKind": scoring.NONE_CODE, "normalised": "", "quote": ""},
            "facts": [],
        }
    return {
        "actionTypeCode": lab["actionTypeCode"], "confidence": 1.0,
        "baseDate": {"kind": lab["baseDate"]["kind"], "value": lab["baseDate"]["value"], "quote": lab["baseDate"]["span"]["text"]},
        "assetNumber": {"numberKind": lab["assetMatch"]["numberKind"], "normalised": lab["assetMatch"]["normalised"], "quote": lab["assetMatch"]["span"]["text"]},
        "facts": [{"name": f["name"], "values": [str(v) for v in scoring.label_values(f["value"])], "quote": f["span"]["text"]} for f in lab["fields"]],
    }


class LiveClient:
    """Azure OpenAI chat completions with an Entra bearer token from the Azure CLI."""

    def __init__(self, cfg: Dict[str, Any], run: Dict[str, Any]):
        import requests  # noqa: F401  (imported lazily so offline runs need no third-party package)

        endpoint = os.environ.get(cfg["endpointEnv"], "").strip().rstrip("/")
        if not endpoint.startswith("https://"):
            raise SystemExit(f"set {cfg['endpointEnv']} to the Azure OpenAI endpoint (https://...) before a live run")
        self.url = f"{endpoint}/openai/deployments/{run['deployment']}/chat/completions?api-version={cfg['apiVersion']}"
        self.req = cfg["request"]
        self.logprobs = bool(run.get("logprobs"))
        self._token: Optional[str] = None
        self._token_at = 0.0

    def _bearer(self) -> str:
        if self._token is None or time.time() - self._token_at > 1800:
            az = shutil.which("az") or shutil.which("az.cmd")
            if not az:
                raise SystemExit("Azure CLI not found; sign in with az login first")
            res = subprocess.run([az, "account", "get-access-token", "--resource", "https://cognitiveservices.azure.com",
                                  "--query", "accessToken", "-o", "tsv"], capture_output=True, text=True, timeout=90)
            if res.returncode != 0 or not res.stdout.strip():
                raise SystemExit("could not get an Entra token from the Azure CLI (outcome: token_failed)")
            self._token, self._token_at = res.stdout.strip(), time.time()
        return self._token

    def call(self, system: str, user: str, schema: Dict[str, Any]) -> Dict[str, Any]:
        import requests

        body: Dict[str, Any] = {
            "messages": [{"role": "system", "content": system}, {"role": "user", "content": user}],
            "temperature": self.req["temperature"],
            "seed": self.req["seed"],
            "max_tokens": self.req["maxTokens"],
            "response_format": {"type": "json_schema", "json_schema": {"name": "docket_extract", "strict": True, "schema": schema}},
        }
        if self.logprobs:
            body["logprobs"] = True
        attempt = 0
        while True:
            attempt += 1
            t0 = time.perf_counter()
            try:
                resp = requests.post(self.url, json=body, timeout=self.req["timeoutSeconds"],
                                     headers={"Authorization": f"Bearer {self._bearer()}"})
                status = resp.status_code
            except requests.RequestException as exc:
                status, resp = -1, None
                err = type(exc).__name__
            latency_ms = (time.perf_counter() - t0) * 1000.0
            if status == 200:
                return {"status": 200, "latencyMs": latency_ms, "json": resp.json(), "attempts": attempt}
            retryable = status in (-1, 408, 429, 500, 502, 503, 504)
            if not retryable or attempt > self.req["maxRetries"]:
                code = None
                if resp is not None:
                    try:
                        code = (resp.json().get("error") or {}).get("code")
                    except ValueError:
                        code = None
                return {"status": status, "latencyMs": latency_ms, "error": code or (err if status == -1 else f"http_{status}"), "attempts": attempt}
            wait = 2 ** attempt
            if resp is not None and resp.headers.get("retry-after"):
                try:
                    wait = float(resp.headers["retry-after"])
                except ValueError:
                    pass
            time.sleep(min(wait, self.req["maxRetryWaitSeconds"]))


def logprob_confidence(content: str, logprobs: Optional[Dict[str, Any]]) -> Optional[float]:
    """Probability of the emitted actionTypeCode value: product of its tokens' probabilities
    (including the closing quote, which ends the code)."""
    if not logprobs or not logprobs.get("content"):
        return None
    m = re.search(r'"actionTypeCode"\s*:\s*"([^"]*)"', content)
    if not m:
        return None
    start, end = m.start(1), m.end(1) + 1
    pos = 0
    total = 0.0
    used = 0
    for tok in logprobs["content"]:
        t = tok.get("token", "")
        t_start, t_end = pos, pos + len(t)
        pos = t_end
        if t_end > start and t_start < end:
            total += tok.get("logprob", 0.0)
            used += 1
        if t_start >= end:
            break
    if used == 0 or pos < end:
        return None
    # The service can return a logprob marginally above 0 (rounding); a probability is capped at 1.
    return round(min(1.0, math.exp(total)), 6)


# ---------------------------------------------------------------------------
# Run, record, score
# ---------------------------------------------------------------------------


def recording_path(run_name: str) -> pathlib.Path:
    return HERE / "recordings" / f"{run_name}.jsonl"


def results_path(run_name: str) -> pathlib.Path:
    return HERE / "results" / f"{run_name}.json"


def items_for(run: Dict[str, Any], items: List[Dict[str, Any]]) -> List[Dict[str, Any]]:
    if run["mode"] == "given-type":
        return [i for i in items if i["label"]["kind"] == "positive"]
    return items


def cmd_run(args: argparse.Namespace) -> int:
    cfg = load_config()
    run = cfg["runs"][args.run]
    if run.get("blocked") and args.backend != "oracle":
        print(f"BLOCKED: {args.run}: {run['blocked']}")
        return EXIT_BLOCKED
    catalog = load_json(REPO / cfg["catalog"])
    jps = load_json(REPO / run.get("prompt", cfg["prompt"]))
    items, corpus_hash = load_corpus(cfg)
    todo = items_for(run, items)
    if args.limit:
        todo = todo[: args.limit]

    if args.backend == "oracle":
        records = [{"id": i["id"], "output": oracle_answer(i), "latencyMs": 0.0, "usage": {}, "status": 200} for i in todo]
        rows_and_meta = (records, {"backend": "oracle", "modelReported": None})
        return finish(args.run, run, cfg, catalog, jps, items, corpus_hash, rows_and_meta, write=args.write_oracle)

    if args.backend != "live":
        raise SystemExit("run supports --backend live or oracle; use the score command to replay")

    client = LiveClient(cfg, run)
    rec_path = recording_path(args.run)
    rec_path.parent.mkdir(parents=True, exist_ok=True)
    done = set()
    if rec_path.exists() and args.resume:
        for line in rec_path.read_text(encoding="utf-8").splitlines():
            if line.strip():
                done.add(json.loads(line)["id"])
    elif rec_path.exists():
        rec_path.unlink()
    failures = 0
    with rec_path.open("a", encoding="utf-8", newline="\n") as fh:
        for n, item in enumerate(todo, 1):
            if item["id"] in done:
                continue
            types = types_for(catalog, run["mode"], item)
            res = client.call(render_system(jps, catalog, types, run["mode"]), render_user(item), render_schema(catalog, types, run["mode"]))
            rec: Dict[str, Any] = {"id": item["id"], "status": res["status"], "latencyMs": round(res["latencyMs"], 1), "attempts": res["attempts"]}
            if res["status"] == 200:
                body = res["json"]
                choice = body["choices"][0]
                content = choice["message"].get("content") or ""
                rec["model"] = body.get("model")
                rec["finishReason"] = choice.get("finish_reason")
                rec["usage"] = body.get("usage") or {}
                try:
                    rec["output"] = json.loads(content)
                except ValueError:
                    rec["output"] = None
                    rec["error"] = "unparseable_output"
                rec["logprobConfidence"] = logprob_confidence(content, choice.get("logprobs"))
            else:
                rec["output"] = None
                rec["error"] = res.get("error")
                failures += 1
            fh.write(json.dumps(rec, sort_keys=True) + "\n")
            fh.flush()
            # Console: ids, status, timings only (ADR-015).
            print(f"[{n}/{len(todo)}] {item['id']} status={rec['status']} ms={rec['latencyMs']}" + (f" error={rec.get('error')}" if rec.get("error") else ""), flush=True)
            if failures >= 10 and failures == n:
                print("stopping: the first 10 calls all failed (outcome: live_unavailable)")
                return 2
    return cmd_score(argparse.Namespace(run=args.run))


def cmd_score(args: argparse.Namespace) -> int:
    cfg = load_config()
    run = cfg["runs"][args.run]
    catalog = load_json(REPO / cfg["catalog"])
    jps = load_json(REPO / run.get("prompt", cfg["prompt"]))
    items, corpus_hash = load_corpus(cfg)
    rec_path = recording_path(args.run)
    if not rec_path.exists():
        raise SystemExit(f"no recording for {args.run}; run it live first")
    records = [json.loads(l) for l in rec_path.read_text(encoding="utf-8").splitlines() if l.strip()]
    models = sorted({r.get("model") for r in records if r.get("model")})
    return finish(args.run, run, cfg, catalog, jps, items, corpus_hash, (records, {"backend": "live (scored from recording)", "modelReported": models}), write=True)


def finish(run_name, run, cfg, catalog, jps, items, corpus_hash, records_meta, write: bool) -> int:
    records, meta = records_meta
    by_id = {i["id"]: i for i in items}
    rows = []
    latencies, costs, service = [], [], []
    tokens = {"prompt": 0, "cached": 0, "completion": 0}
    price = cfg["pricing"].get(run.get("pricing", ""), None)
    failed = 0
    for rec in records:
        item = by_id[rec["id"]]
        row = scoring.score_item(item, rec.get("output"), catalog)
        row["logprobConfidence"] = rec.get("logprobConfidence")
        row["latencyMs"] = rec.get("latencyMs")
        usage = rec.get("usage") or {}
        p = int(usage.get("prompt_tokens") or 0)
        c = int(usage.get("completion_tokens") or 0)
        cached = int(((usage.get("prompt_tokens_details") or {}).get("cached_tokens")) or 0)
        tokens["prompt"] += p
        tokens["completion"] += c
        tokens["cached"] += cached
        if price and usage:
            cost = ((p - cached) * price["inputPer1M"] + cached * price["cachedInputPer1M"] + c * price["outputPer1M"]) / 1e6
            row["costUsd"] = round(cost, 7)
            costs.append(cost)
        if rec.get("status") == 200 and rec.get("latencyMs") is not None and meta["backend"] != "oracle":
            latencies.append(rec["latencyMs"])
            svc = (usage.get("latency_checkpoint") or {}).get("service_ttlt_ms")
            if svc is not None:
                service.append(float(svc))
        failed += int(rec.get("output") is None)
        rows.append(row)

    fields = scoring.aggregate_fields(rows)
    fact_names = [k for k in fields if k not in ("baseDate", "assetNumber")]
    result: Dict[str, Any] = {
        "schemaVersion": "1.0",
        "task": "spaarke-rules-engine-r1/013",
        "decision": "D-DK-17",
        "run": run_name,
        "arm": run["arm"],
        "mode": run["mode"],
        "backend": meta["backend"],
        "deployment": run.get("deployment"),
        "modelReported": meta.get("modelReported"),
        "apiVersion": cfg["apiVersion"] if meta["backend"] != "oracle" else None,
        "request": cfg["request"] if meta["backend"] != "oracle" else None,
        "promptFile": run.get("prompt", cfg["prompt"]),
        "promptVersion": prompt_version(jps, catalog),
        "catalogVersion": catalog["catalogVersion"],
        "corpus": {"path": cfg["corpus"], "sha256": corpus_hash, "items": len(items),
                   "positives": sum(1 for i in items if i["label"]["kind"] == "positive"),
                   "negatives": sum(1 for i in items if i["label"]["kind"] == "negative"),
                   "scored": len(rows), "synthetic": True},
        "scoredAt": dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "failedCalls": failed,
        "summary": {
            "allFieldsMicro": scoring.micro(fields),
            "declaredFactsMicro": scoring.micro(fields, fact_names),
            "baseDate": {k: fields["baseDate"][k] for k in ("accuracy", "effectiveAccuracy", "groundingRate")} if "baseDate" in fields else None,
            "assetNumber": {k: fields["assetNumber"][k] for k in ("accuracy", "effectiveAccuracy", "groundingRate", "distractorPicked")} if "assetNumber" in fields else None,
            "spanGrounding": None,
            "costPerItemUsd": round(sum(costs) / len(costs), 6) if costs else None,
            "latencyMs": {"p50": scoring.percentile(latencies, 50), "p95": scoring.percentile(latencies, 95)} if latencies else None,
        },
        "fields": fields,
        "spanGrounding": scoring.grounding(rows),
        "located": {"returned": sum(len(r["returned"]) for r in rows),
                    "located": sum(1 for r in rows for x in r["returned"] if x["located"])},
        "spurious": {"items": sum(1 for r in rows if r["spurious"]), "byName": scoring.count_by(n for r in rows for n in r["spurious"])},
        "baseDateKindAccuracy": _rate_kind(rows),
        "cost": {"pricing": price, "tokens": tokens, "totalUsd": round(sum(costs), 6) if costs else None,
                 "perItemUsd": round(sum(costs) / len(costs), 6) if costs else None,
                 "per1000ItemsUsd": round(1000 * sum(costs) / len(costs), 4) if costs else None},
        "latencyMs": {"calls": len(latencies), "p50": scoring.percentile(latencies, 50), "p95": scoring.percentile(latencies, 95),
                      "max": max(latencies) if latencies else None,
                      "mean": round(sum(latencies) / len(latencies), 1) if latencies else None,
                      "serviceP50": scoring.percentile(service, 50), "serviceP95": scoring.percentile(service, 95),
                      "note": "p50/p95/max/mean: wall clock per call, sequential, from this workstation (includes network, TLS and token). serviceP50/P95: the service's own time to last token (usage.latency_checkpoint.service_ttlt_ms) when the API returns it."},
        "byChannel": _by(rows, "channel"),
        "byRecognition": _by([r for r in rows if r["kind"] == "positive"], "recognition"),
    }
    result["summary"]["spanGrounding"] = result["spanGrounding"]["groundingRate"]
    if run["mode"] == "interpret":
        result["classification"] = scoring.classification(rows)
        result["calibration"] = {
            "verbalised": scoring.threshold_sweep(rows, "confidence"),
            "logprob": scoring.threshold_sweep(rows, "logprobConfidence"),
        }
    result["sampleSize"] = sample_size_table()
    result["items"] = [{k: r.get(k) for k in ("id", "kind", "channel", "recognition", "expectedType", "predictedType", "typeCorrect",
                                              "confidence", "logprobConfidence", "latencyMs", "costUsd", "spurious", "callFailed")}
                       | {"fields": r["fields"]} for r in rows]

    s = result["summary"]
    print(f"run={run_name} backend={meta['backend']} scored={len(rows)} failed={failed}")
    print(f"  field accuracy (micro) {s['allFieldsMicro']['accuracy']} effective {s['allFieldsMicro']['effectiveAccuracy']}; "
          f"declared facts {s['declaredFactsMicro']['accuracy']}; grounding {s['spanGrounding']}")
    if "classification" in result:
        c = result["classification"]
        print(f"  classification: positives {c['positiveAccuracy']} negatives abstained {c['negativeAbstentionRate']}")
    print(f"  cost/item {s['costPerItemUsd']} latency p50/p95 {s['latencyMs']}")
    if write:
        out = results_path(run_name)
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(json.dumps(result, indent=2, sort_keys=False) + "\n", encoding="utf-8", newline="\n")
        print(f"  wrote {out.relative_to(REPO).as_posix()}")
    return 0


def _rate_kind(rows):
    pos = [r for r in rows if r["kind"] == "positive" and r["fields"]["baseDate"]["present"]]
    ok = sum(1 for r in pos if r["fields"]["baseDate"]["kindCorrect"])
    return {"present": len(pos), "kindCorrect": ok, "rate": round(ok / len(pos), 4) if pos else None}


def _by(rows, key):
    groups: Dict[str, List[Dict[str, Any]]] = {}
    for r in rows:
        groups.setdefault(str(r.get(key)), []).append(r)
    out = {}
    for k, rs in sorted(groups.items()):
        f = scoring.aggregate_fields(rs)
        entry = {"items": len(rs), "fieldsMicro": scoring.micro(f), "grounding": scoring.grounding(rs)["groundingRate"]}
        typed = [r for r in rs if r["predictedType"] is not None]
        entry["typeAccuracy"] = round(sum(r["typeCorrect"] for r in typed) / len(typed), 4) if typed else None
        lat = [r["latencyMs"] for r in rs if r.get("latencyMs")]
        entry["latencyP50"] = scoring.percentile(lat, 50)
        out[k] = entry
    return out


def sample_size_table() -> Dict[str, Any]:
    rows = []
    for target in (0.95, 0.99, 0.995):
        for errors in (0, 1, 2):
            rows.append({"precisionLowerBound": target, "errorsAllowed": errors, "confidence": 0.95,
                         "minItems": scoring.min_sample(target, errors, 0.95)})
    return {
        "method": "One-sided exact (Clopper-Pearson) 95% lower bound on precision at the high threshold.",
        "table": rows,
        "thisCorpusPerActionType": {"items": 8, "lowerBoundAtZeroErrors": round(scoring.precision_lower_bound(8, 0), 4)},
        "thisCorpusPooledPositives": {"items": 144, "lowerBoundAtZeroErrors": round(scoring.precision_lower_bound(144, 0), 4)},
    }


# ---------------------------------------------------------------------------
# Content Understanding arm (blocked: generate the analyzer definition only)
# ---------------------------------------------------------------------------

_CU_TYPES = {"date": "date", "duration": "string", "integer": "integer", "code": "string", "text": "string",
             "codeList": "array", "claimList": "array", "groupList": "array"}


def cmd_cu_analyzer(_: argparse.Namespace) -> int:
    cfg = load_config()
    catalog = load_json(REPO / cfg["catalog"])
    fields: Dict[str, Any] = {
        "ActionTypeCode": {
            "type": "string", "method": "classify",
            "description": "Which office event the item records, or NONE when it is not an office communication about one of these events.",
            "enum": [t["code"] for t in catalog["actionTypes"]] + [scoring.NONE_CODE],
            "enumDescriptions": {**{t["code"]: t["description"] for t in catalog["actionTypes"]},
                                 scoring.NONE_CODE: "Client instruction, associate report, marketing, court or other office notice, look-alike solicitation, or office administrative message."},
        },
        "BaseDate": {"type": "date", "method": "extract", "description": "The office communication's own date (mail, notification or document date), not the date an email was sent or received."},
        "BaseDateKind": {"type": "string", "method": "classify", "description": "Which date BaseDate is.", "enum": list(catalog["baseDateKinds"]),
                         "enumDescriptions": catalog["baseDateKinds"]},
        "AssetNumber": {"type": "string", "method": "extract", "description": "Office number of the right this communication is about (not a parent, related or earlier application), as printed."},
        "AssetNumberKind": {"type": "string", "method": "classify", "description": "Which kind of number AssetNumber is.", "enum": list(catalog["numberKinds"]),
                            "enumDescriptions": catalog["numberKinds"]},
    }
    for name, spec in catalog["facts"].items():
        cu_name = name[0].upper() + name[1:]
        ftype = _CU_TYPES[spec["type"]]
        desc = spec["description"] + " " + catalog["factTypes"][spec["type"]]
        if ftype == "array":
            item: Dict[str, Any] = {"type": "string"}
            if "vocabulary" in spec:
                item["enum"] = spec["vocabulary"]
            fields[cu_name] = {"type": "array", "method": "generate", "description": desc, "items": item}
        elif "vocabulary" in spec:
            fields[cu_name] = {"type": "string", "method": "classify", "description": desc, "enum": spec["vocabulary"]}
        else:
            fields[cu_name] = {"type": ftype, "method": "extract" if spec["type"] in ("date", "integer", "text") else "generate", "description": desc}
    analyzer = {
        "analyzerId": "sprk_docket_probe_v1",
        "description": "Spaarke docketing extraction PROBE (task 013, D-DK-17). Synthetic US office notices only. NOT DEPLOYED: deploying needs owner approval (U-02). Generated by harness.py cu-analyzer from field-catalog.json; verify the field schema keywords against the GA 2025-11-01 reference before deploying.",
        "baseAnalyzerId": "prebuilt-document",
        "config": {"returnDetails": True, "enableOcr": True, "enableLayout": True, "estimateFieldSourceAndConfidence": True,
                   "omitContent": False},
        "models": {"completion": "gpt-4.1-mini"},
        "tags": {"project": "spaarke-rules-engine-r1", "task": "013", "catalogVersion": catalog["catalogVersion"], "apiVersion": "2025-11-01"},
        "fieldSchema": {"name": "SprkDocketProbeV1", "description": "One US patent or trademark office notice (or a look-alike), with the facts its Action type declares.",
                        "fields": fields},
    }
    out = HERE / "cu-analyzer.sprk-docket-probe-v1.json"
    out.write_text(json.dumps(analyzer, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(f"wrote {out.relative_to(REPO).as_posix()} (not deployed; U-02)")
    return 0


def cmd_prompt_info(args: argparse.Namespace) -> int:
    cfg = load_config()
    run = cfg["runs"][args.run]
    catalog = load_json(REPO / cfg["catalog"])
    jps = load_json(REPO / run.get("prompt", cfg["prompt"]))
    items, _ = load_corpus(cfg)
    todo = items_for(run, items)
    sys_chars = [len(render_system(jps, catalog, types_for(catalog, run["mode"], i), run["mode"])) for i in todo]
    user_chars = [len(render_user(i)) for i in todo]
    print(f"run={args.run} items={len(todo)} system chars mean={sum(sys_chars) // len(sys_chars)} user chars mean={sum(user_chars) // len(user_chars)} max={max(user_chars)} promptVersion={prompt_version(jps, catalog)}")
    return 0


def main(argv: Optional[List[str]] = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    r = sub.add_parser("run")
    r.add_argument("--run", required=True)
    r.add_argument("--backend", choices=["live", "oracle"], required=True)
    r.add_argument("--limit", type=int, default=0)
    r.add_argument("--resume", action="store_true", help="keep an existing recording and skip ids already in it")
    r.add_argument("--write-oracle", action="store_true", help="write the oracle results file (default: print only)")
    s = sub.add_parser("score")
    s.add_argument("--run", required=True)
    sub.add_parser("cu-analyzer")
    p = sub.add_parser("prompt-info")
    p.add_argument("--run", required=True)
    args = ap.parse_args(argv)
    return {"run": cmd_run, "score": cmd_score, "cu-analyzer": cmd_cu_analyzer, "prompt-info": cmd_prompt_info}[args.cmd](args)


if __name__ == "__main__":
    sys.exit(main())
