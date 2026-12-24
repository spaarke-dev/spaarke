#!/usr/bin/env bash
# Usage: run.sh InProcess|Emulator [extra filter]. Prints results and measurements without the engine's own log lines.
out=$(mktemp); cd "$(dirname "$0")"
dotnet test --filter "Backend=$1${2:+&$2}" --logger "trx;LogFileName=$1.trx" --results-directory results > "$out" 2>&1; code=$?
python - "results/$1.trx" <<'P' || tail -40 "$out"
import sys,xml.etree.ElementTree as E
n={'t':'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}
for r in E.parse(sys.argv[1]).getroot().iterfind('.//t:UnitTestResult',n):
    print(r.get('outcome'), r.get('duration')[:11], r.get('testName').split('.')[-1] if '(' not in r.get('testName') else r.get('testName').split('Tests.')[-1])
    o=r.find('.//t:StdOut',n); m=r.find('.//t:Message',n); s=r.find('.//t:StackTrace',n)
    if o is not None: print('   ', '\n    '.join(l for l in o.text.splitlines() if l.startswith(('TIME','ACTIONS','KILLS'))))
    if m is not None: print('   ', m.text[:900], '\n', (s.text if s is not None else '')[:500])
P
exit $code
