# Renewal provider scope: the shared cases

`cases.json` is the one table of how a right's provider scope resolves (fact contract 1.8.0, `projects/spaarke-ip-module-r1/notes/ip-fact-contract-v1.md` section 1.12). The IP module's tests read it. The rules engine's tests read the same file from its task 405x on. **A change to the file needs both projects' tests to pass.** Data only; tests load it by path from the repository root.

| Field | Meaning |
|---|---|
| `id` | Stable, kebab-case, unique, at most 50 characters. Never reused for another case |
| `right`, `family` | The stored value of the level: `ENGINE_MANAGED`, `MONITOR_ONLY`, `OFF`, null for none, or `UNKNOWN`: a stored value that is none of the three |
| `expected` | `renewalScope` exactly as the fact document gives it |

The right's own value decides, else its family's, else engine-managed. An unknown value at the level that decides is `UNKNOWN` and never falls through; one at a level that does not decide is not reported. `OFF` always means that somebody chose Off.
