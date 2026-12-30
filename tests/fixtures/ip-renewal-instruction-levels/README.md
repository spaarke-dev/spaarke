# Renewal instruction levels: the shared cases

`cases.json` is the one table of how a standing renewal instruction resolves for a period, and what it decides. Two projects' tests read the same file: the IP module (fact contract 1.13.0, `projects/spaarke-ip-module-r1/notes/ip-fact-contract-v1.md` section 1.12) and the rules engine. **A change to the file needs both projects' tests to pass.** Data only; no test code lives here. Tests load it by path from the repository root.

The file holds contract codes and ISO dates only: no stored option numbers, no type names, no record ids.

## A case

| Field | Meaning |
|---|---|
| `id` | Stable, kebab-case, unique, at most 50 characters (a test runner cuts a longer one). Never reused for another case; a test failure names it |
| `name`, `why` | What the case is, and the rule it shows, one line each |
| `right`, `parent`, `family` | The stored levels: `code` (the instruction, or null for none), `fromPeriod` (or null), `serviceStartDate` (or null). `parent` is the right's procedural parent |
| `expectedDocument` | `renewalInstruction` exactly as the fact document gives it: `code`, `source`, `fromPeriod`, `serviceStartDate`, `belowFromPeriod` (nested, the same five members, or null) and, on the top object only and only when the look-up can end there, `endedBy` (`PARENT` or `FAMILY`; 1.13.0) |
| `periods` | At least one, below |

A stored `code` is `PAY_AUTO`, `ASK`, `DO_NOT_RENEW`, `PAID_OTHER_CHANNEL`, or `UNKNOWN`: a stored value that is none of the four. The document gives an unknown value as `UNKNOWN` (1.7.0), from the level that holds it, with that level's `fromPeriod` and `serviceStartDate`. It is never `ASK`: the two are told apart. A level that holds no instruction (`code` null) is passed over; an unknown value is not.

The provider scope is not part of the table: every case is engine-managed.

## A period

| Field | Meaning |
|---|---|
| `period` | The period number |
| `dueDate` | The due date on the period's renewal row, or null. It is the rolled date (moved to a working day), the one both sides compare with the service start |
| `expected.code`, `expected.source`, `expected.serviceStartDate` | The instruction that covers the period, the level it comes from (`RIGHT`, `PARENT`, `FAMILY`, `DEFAULT`) and that level's service start date |
| `expected.standing` | The decision the standing instruction records: `PAY_AUTO`, `DO_NOT_RENEW`, or `UNDECIDED` (nothing is recorded; a person decides) |
| `expected.reason` | Required when `standing` is `UNDECIDED`, absent otherwise (below) |
| `planner` | Optional; belongs to the rules engine. The IP tests ignore it |

| `reason` | Cause |
|---|---|
| `NO_INSTRUCTION` | No level covers the period, or a parent or family level ends the look-up for it |
| `ASK` | The covering instruction is `ASK` |
| `PAID_OTHER_CHANNEL` | The covering instruction is `PAID_OTHER_CHANNEL` |
| `UNKNOWN_CODE` | The covering level holds a value that is none of the four |
| `BEFORE_SERVICE_START` | The covering instruction is `PAY_AUTO` and the period is due before that level's service start date |
| `NO_DUE_DATE` | The covering instruction is `PAY_AUTO`, that level has a service start date, and the row has no due date |

The reason belongs to the table: the writer records no reason code, so the IP tests check that each reason agrees with its case's data.

## The rule the cases show

1. For period N, the first of right, parent, family that holds an instruction with no `fromPeriod`, or a `fromPeriod` of at most N, covers it. None: `ASK` from `DEFAULT`. A parent or family level with a `fromPeriod` above 1, once the look-up reaches it, ends it for that period, whatever N is: `ASK` from `DEFAULT`, no service start date, and no level behind it is asked. A level with a `fromPeriod` below 1 (a value no screen stores) ends it in the same way, and the document then has no `endedBy`. `belowFromPeriod` still gives every level as stored. A level with an unknown value holds an instruction, and decides nothing for the periods it covers.
2. The service start date is the covering level's own. It limits `PAY_AUTO` only: due before it, or no due date, is undecided; due on or after it is decided. A covering level with no service start date has no such limit.

A period that a decision covers always has a due date in this table, because the writer records no decision on a row without one.
