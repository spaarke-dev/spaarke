# 021b — release shape required by uac-r2 (access gate), 2026-12-02

The owner decided that this project builds the release writer and uac-r2 reviews it (notes/decisions.md). uac-r2's required shape for lifting the harness's Restricted narrowing at Return:

1. **Marker.**
   - The harness narrowing gets its own marker: a new `AccessInheritance` value such as `OwnNarrowingUntilReturn` (Restricted). The precedent is round 122's `OwnNarrowingUntilEmailIdentified`.
   - `RestrictUntilReturn` is its ONE setter. A single-setter ArchTest guards it, like `AccessInheritanceProvisionalMarkerGuardTests`.
   - The release lifts the narrowing only while that marker is still on the row. A narrowing a user set by hand (no marker) stays (round 87: values set on the child stay).
2. **One decision.**
   - The new stored value = `InheritedAccessPermission.DecideDocument` on the record with the own narrowing removed. This lives in `CoreAncestorResolver` beside `DecideDocumentAsync`, as a typed plan the writer executes.
   - The result is the parents' floor (most restrictive across parents) and never lower.
   - If the parent walk is not Found, hold the run (fail closed).
3. **Scope.**
   - Only the ReturnRoles outputs (external and clean) of an approved run, by deterministic id, with the harness's provenance check. Never the internal redline.
   - No grant, share or SPE permission. The requester sees an output only through their existing grant on the core record.
   - A secure parent keeps its rule.
4. **Authority.**
   - The Return approval authorizes the release. At approval, check AS THE USER that the approver may approve the run (G5: check as the user, write as the app), and record who approved.
   - Write down why round 87's F3 rule (lifting extra strictness needs Full Access or the creator) does not apply: the harness narrowing is a system hold, not one a user chose. If that is not clear-cut once written, it goes to the owner via uac-r2.
5. **Writes.**
   - All or nothing: `ExecuteTransaction` with If-Match on each document's row version (the reconciler can write at the same time).
   - A conflict or any failure holds the run.
   - A re-run counts rows already released as done.
6. **Tests uac-r2 will look for:**
   - (a) After the release, the reconciler's own decision on the released row gives the same stored value (no flip-flop).
   - (b) Non-Return outputs and the redline are untouched.
   - (c) A document narrowed by hand stays Restricted.
   - (d) A Restricted parent keeps the output Restricted.
   - (e) An undetermined parent walk holds the run and writes nothing.
   - (f) A failure partway through writes nothing.
   - (g) Before Return, the requester's documents list excludes every output; after Return it shows exactly the ReturnRoles outputs.
   - Each guard (`DocumentAccessPermissionWriterGuardTests`, the new marker guard, `ExternalDocumentNarrowingGuardTests` if touched) gets its approved entry with a reason, plus must-fire and must-not-fire controls.
7. **Live gate on dev** (owner's go in uac-r2's session): a contact requester sees nothing before Return and exactly the ReturnRoles outputs after, never the redline.

When 021b is ready, send uac-r2 the access diff against its merge base. 021a does not need their review: its create columns are request columns only (intake stage, channel, send-email-updates), with no document access column.
