"""Classify the call-level changes between two RefuseAppOnlyWrite characterization golden files.

Usage: python tests/integration/data-mutation/ChildAccessPermission/refuse_app_only_write_golden_diff.py OLD_GOLDEN NEW_GOLDEN
   or: python tests/integration/data-mutation/ChildAccessPermission/refuse_app_only_write_golden_diff.py --git-old REV PATH NEW_GOLDEN   (reads the old file with `git show REV:PATH`)

Both files are expanded to one answer per call (table x column x identity, then each multi-column payload x identity;
a single-column call whose column a line does not list was answered null). Each call present in both is classified:
unchanged, null->refused (by new code), refused->null, refused->other code, wording-only (same code, other reason).
Calls only in the new file are "new calls" (by answer code); calls only in the old file are "missing calls".

Forbidden kinds (exit 1 when any is non-zero): refused->null, refused->other code, wording-only, missing calls, and a header
change other than columns appended at the end of the column list. EVERY refused->other code change is forbidden unless it is on
ALLOWED_REFUSED_TO_OTHER below, keyed by (table, exact key, identity, old code, new code); the script prints the allow-list and
each allowed hit. The allow-list holds the two key changes of slice 4b commit 3 (dcc138e435), each signed off as a deliberate
refused->refused code change: a key with a space before the @ ("sprk_threadtype @odata.bind", "sprk_accessinheritance
@odata.bind") that an earlier arm now refuses.
"""

import re
import subprocess
import sys
from collections import Counter, OrderedDict

ODATA_BIND = "@odata.bind"
IDENT = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")


ACCESS_COLUMN = "sdap.access.access_column_server_only"
BFF_COMMUNICATION = "sdap.access.communication_bff_column_server_only"
NARROWING = "sdap.access.document_access_server_only"
WRITER_ONLY = "record_update.changed_only_by_its_writer.column"

# (table, exact key, identity, old code, new code) of every refused->other code change that is allowed. Single-column calls only.
ALLOWED_REFUSED_TO_OTHER = [
    ("sprk_communicationthread", "sprk_threadtype @odata.bind", identity, BFF_COMMUNICATION, ACCESS_COLUMN)
    for identity in ("AppOnly", "Playbook")
] + [
    ("sprk_communication", "sprk_accessinheritance @odata.bind", identity, WRITER_ONLY, NARROWING)
    for identity in ("AppOnly", "Caller", "Playbook")
]


def well_formed(key):
    """The C# ServerOwnedColumnRule.TryNormalizeWellFormedColumn, in Python (ASCII identifier check)."""
    if key is None:
        return False
    name = key[: -len(ODATA_BIND)] if key.lower().endswith(ODATA_BIND) else key
    if not IDENT.match(name) or not name.isascii():
        return False
    n = key.strip()
    if "@" in n:
        n = n[: n.index("@")]
    if len(n) > len("_value") and n.startswith("_") and n.lower().endswith("_value"):
        n = n[1:-len("_value")]
    n = n.lower()
    return len(n) > 0 and n != "_value"


def tokens(text):
    """Quoted strings and null, in order: "..." with \\ \\| \\" \\r \\n escapes."""
    out, i = [], 0
    while i < len(text):
        if text.startswith("null", i) and (i == 0 or text[i - 1] in " [,("):
            out.append(None)
            i += 4
        elif text[i] == '"':
            i += 1
            buf = []
            while text[i] != '"':
                if text[i] == "\\":
                    nxt = text[i + 1]
                    buf.append({"r": "\r", "n": "\n"}.get(nxt, nxt))
                    i += 2
                else:
                    buf.append(text[i])
                    i += 1
            out.append("".join(buf))
            i += 1
        else:
            i += 1
    return out


def unescape(value):
    return re.sub(r"\\(.)", lambda m: {"r": "\r", "n": "\n"}.get(m.group(1), m.group(1)), value)


def code_of(answer):
    if answer is None:
        return None
    parts = re.split(r"(?<!\\) \| ", answer)
    return parts[1] if len(parts) > 1 else answer


def parse(text):
    lines = text.replace("\r\n", "\n").split("\n")
    assert lines[0].startswith("# RefuseAppOnlyWrite characterization"), lines[0]
    tables = tokens(lines[1].split(": ", 1)[1])
    columns = tokens(lines[2].split(": ", 1)[1])
    identities = lines[3].split(": ", 1)[1].split(" ")
    assert lines[4].startswith("reasons (")
    reasons, i = {}, 5
    while not lines[i].startswith("single-column calls:"):
        m = re.match(r"^#(\d+) = (.*)$", lines[i])
        reasons[int(m.group(1))] = m.group(2)
        i += 1
    i += 1
    calls = OrderedDict()
    seen_rows = 0
    while not lines[i].startswith("multi-column calls:"):
        line = lines[i]
        head, ident, rest = re.match(r'^(null|"(?:[^"\\]|\\.)*") \| (\w+) \|(.*)$', line).groups()
        table = tokens(head)[0]
        refused = {}
        for m in re.finditer(r' ("(?:[^"\\]|\\.)*")=#(\d+)', rest):
            refused[tokens(m.group(1))[0]] = reasons[int(m.group(2))]
        for column in columns:
            calls[("single", table, (column,), ident)] = refused.pop(column, None)
        assert not refused, f"line names a column outside the header: {refused}"
        seen_rows += 1
        i += 1
    assert seen_rows == len(tables) * len(identities), (seen_rows, len(tables), len(identities))
    i += 1
    while i < len(lines) and lines[i]:
        m = re.match(r'^(null|"(?:[^"\\]|\\.)*") \| \[(.*)\] \| (\w+) => (null|#\d+)$', lines[i])
        assert m, lines[i]
        table = tokens(m.group(1))[0]
        cols = tuple(tokens(m.group(2)))
        answer = None if m.group(4) == "null" else reasons[int(m.group(4)[1:])]
        calls[("multi", table, cols, m.group(3))] = answer
        i += 1
    return {"tables": tables, "columns": columns, "identities": identities, "reasons": reasons, "calls": calls}


def show(key):
    kind, table, cols, ident = key
    q = lambda v: "null" if v is None else '"' + v.encode("unicode_escape").decode("ascii") + '"'
    return f"{kind:6} {q(table)} | [{', '.join(q(c) for c in cols)}] | {ident}"


def main(argv):
    sys.stdout.reconfigure(encoding="utf-8", errors="backslashreplace")
    if argv[0] == "--git-old":
        rev, path, new_path = argv[1], argv[2], argv[3]
        old_text = subprocess.run(["git", "show", f"{rev}:{path}"], capture_output=True, check=True).stdout.decode("utf-8")
        old_label = f"{rev}:{path}"
    else:
        old_text = open(argv[0], encoding="utf-8").read()
        new_path = argv[1]
        old_label = argv[0]
    new_text = open(new_path, encoding="utf-8").read()
    old, new = parse(old_text), parse(new_text)

    forbidden = Counter()
    print(f"old: {old_label}")
    print(f"new: {new_path}")

    # Header.
    header_ok = True
    if old["tables"] != new["tables"]:
        header_ok = False
        print("HEADER: the table list changed")
    if old["identities"] != new["identities"]:
        header_ok = False
        print("HEADER: the identity list changed")
    if new["columns"][: len(old["columns"])] != old["columns"]:
        header_ok = False
        print("HEADER: the old column list is not an unchanged prefix of the new one")
    appended = new["columns"][len(old["columns"]):]
    print(f"header: tables {len(old['tables'])} -> {len(new['tables'])}, identities {len(old['identities'])} -> "
          f"{len(new['identities'])}, columns {len(old['columns'])} -> {len(new['columns'])} "
          f"({'unchanged prefix' if header_ok else 'CHANGED'}; appended: "
          f"{', '.join(ascii(c) for c in appended) or 'none'})")
    for c in appended:
        if well_formed(c):
            header_ok = False
            print(f"HEADER: appended column {ascii(c)} is well-formed (only malformed forms may be appended)")
    if not header_ok:
        forbidden["header change"] += 1

    old_texts, new_texts = set(old["reasons"].values()), set(new["reasons"].values())
    print(f"reason dictionary: {len(old_texts)} -> {len(new_texts)} entries; added {len(new_texts - old_texts)} "
          f"(codes: {dict(Counter(code_of(t) for t in new_texts - old_texts))}), removed {len(old_texts - new_texts)}")

    kinds = Counter()
    null_to_refused = Counter()
    new_calls = Counter()
    listed = {"refused->null": [], "refused->other code": [], "wording-only": [], "missing call": []}
    allowed_hits = []

    for key, before in old["calls"].items():
        if key not in new["calls"]:
            kinds["missing call"] += 1
            listed["missing call"].append(show(key))
            continue
        after = new["calls"][key]
        if before == after:
            kinds["unchanged"] += 1
        elif before is None:
            kinds["null->refused"] += 1
            null_to_refused[(key[0], code_of(after))] += 1
        elif after is None:
            kinds["refused->null"] += 1
            listed["refused->null"].append(f"{show(key)}  was {before}")
        elif code_of(before) == code_of(after):
            kinds["wording-only"] += 1
            listed["wording-only"].append(f"{show(key)}\n      was {before}\n      now {after}")
        else:
            entry = (key[1], key[2][0], key[3], code_of(before), code_of(after)) if key[0] == "single" else None
            if entry in ALLOWED_REFUSED_TO_OTHER:
                kinds["refused->other code (allow-listed)"] += 1
                allowed_hits.append((entry, f"{show(key)}\n      was {before}\n      now {after}"))
            else:
                kinds["refused->other code"] += 1
                listed["refused->other code"].append(f"{show(key)}\n      was {before}\n      now {after}")

    for key, after in new["calls"].items():
        if key not in old["calls"]:
            kinds["new call"] += 1
            new_calls[(key[0], code_of(after) or "null")] += 1
            if key[0] == "single" and key[2][0] not in appended:
                kinds["new call outside the appended columns"] += 1

    forbidden["refused->null"] = kinds["refused->null"]
    forbidden["refused->other code"] = kinds["refused->other code"]
    forbidden["wording-only"] = kinds["wording-only"]
    forbidden["missing call"] = kinds["missing call"]
    forbidden["new call outside the appended columns"] = kinds["new call outside the appended columns"]

    total_old = len(old["calls"])
    print(f"calls: old {total_old}, new {len(new['calls'])}")
    print("call-level changes (calls present in both files):")
    for kind in ["unchanged", "null->refused", "refused->null", "refused->other code",
                 "refused->other code (allow-listed)", "wording-only", "missing call"]:
        print(f"  {kind:48} {kinds[kind]}")
    print("  null->refused by kind and new code:")
    for (kind, code), n in sorted(null_to_refused.items()):
        print(f"    {kind:6} {code:55} {n}")
    print(f"new calls (appended columns and their identities): {kinds['new call']}")
    for (kind, code), n in sorted(new_calls.items()):
        print(f"    {kind:6} {code:55} {n}")

    print(f"allow-list for refused->other code ({len(ALLOWED_REFUSED_TO_OTHER)} entries: table | key | identity | old code -> new code):")
    for entry in ALLOWED_REFUSED_TO_OTHER:
        table, key, ident, old_code, new_code = entry
        hits = sum(1 for e, _ in allowed_hits if e == entry)
        print(f"  {table!r} | {key!r} | {ident} | {old_code} -> {new_code}   [hit {hits}x]")
    for entry, text in allowed_hits:
        print(f"allowed hit: {text}")

    for name, items in listed.items():
        if items:
            print(f"--- {name} ({len(items)}):")
            for item in items:
                print(f"  {item}")

    bad = {k: v for k, v in forbidden.items() if v}
    print("forbidden kinds: " + (", ".join(f"{k}={v}" for k, v in bad.items()) if bad else "none"))
    print("RESULT: " + ("FAIL" if bad else "PASS"))
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
