# CAPABILITY-INDEX rows pending (main session edits `.claude/`; tasks 080/090)

- Task 010: `RecordFieldSets` (`src/server/api/Sprk.Bff.Api/Services/Records/RecordFieldSets.cs`): the Copilot per-record-type field allow-list (label, synonyms, editable flag, logical name, lookup target and search columns) and `Resolve(recordType, label)`; sits beside `RecordTableRules` (which owns what may never be written). Use it for any Copilot write allow-list or card field list for a matter or project.
