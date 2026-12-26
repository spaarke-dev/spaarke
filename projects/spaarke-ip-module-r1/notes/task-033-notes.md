# Task 033 — Inbound office-mail rung (FR-18)

Branch `ip-r1/task-033` (from 49da173069). Sonnet 5.5 @ high, FULL rigor.

## What was built

An email that prints an office number ("US 17/123,456", "EP23123456.7", "PCT/US2025/000100", or a labelled number from an office's own sender domain) now proposes ONE `sprk_ipright` through the Association Engine.

| Piece | File | Role |
|---|---|---|
| Matcher (the ONE number matcher) | `Services/Ip/IpRightNumberMatcher.cs` | `MatchAsync(office?, printed, kind?)` returns Matched / Ambiguous / None with a code. Office-bounded equality query on the `*norm` columns of active rights. The rules engine's FR-31 detector calls the same class. |
| Normaliser (the ONE normaliser) | `Services/Ip/IpNumberNormalizer.cs` | New overload `NormaliseForOffice(office, printed)`: the plain form plus the other printed form (EP prefix on or off; WO also the PCT/ form). Existing members unchanged. |
| Extractor | `Services/Ip/IpOfficeNumberExtractor.cs` | Pulls (office, printed number, kind) candidates from subject, body and attachment text; no I/O. Capped (8 candidates, 200 000 characters, 1 s regex timeouts). |
| Rung | `Services/Communication/Engine/Rungs/IpOfficeNumberRung.cs` | Thin adapter. `RungKind.IpOfficeNumber`, order 1, 0.90 for one right, 1.0 for several (see "Ambiguity"). |
| Ladder | `AssociationStatusMapper`, `IncomingAssociationResolver` | `IpOfficeNumber` is auto-file and deterministic-write eligible (unconditional, like `RecipientAlias`). |
| Config | `AutoFileOptions.CoreWritableEntities` | `sprk_ipright` added to the default list. |
| DI | `CommunicationModule.cs` | Two singleton registrations (ADR-010). |

## Decisions (each answers a brief point)

1. **Office-aware comparison (criterion 7).** An overload on the one normaliser, not a second normaliser. The stored norm columns can hold either printed form, so the matcher queries `In (all forms)`.
2. **Ambiguity under a high threshold.** The ladder counts two distinct targets as Ambiguous only when both reach the auto-file threshold. A single 0.90 candidate each would fall below a tenant threshold above 0.90 and look like two weak suggestions. So when two or more rights match (an EP application and its Unitary Patent share office, type and number; several numbers in one mail), every candidate is proposed at 1.0. The ladder then reports Ambiguous, writes nothing, and keeps the candidates in provenance with code `ip_number_ambiguous`.
3. **Secure families.** Task 032c refuses storage for a secure family or right with `container_ip_secure_family_not_supported`, which the inbound processor treats as a permanent skip (the mail would be lost). So the rung proposes nothing for a secure right or family (outcome `ip_number_secure_family_not_supported` logged). The mail then falls to the other rungs and is filed normally. A read failure of the right or family propagates (fails closed).
4. **Kind narrowing.** The words around a number pick the column: international/PCT/IR → international number; application/serial → application; patent/registration → registration; none → all three. A "Patent No." does not match an application number.
5. **Office.** From the printed text (2-letter upper-case ST.3 office or "U.S."), checked against the real office table; else, for a labelled number, from the sender's domain (static list in the extractor). An unknown office means no right query.
6. **Resolver fields.** The five resolver fields (`sprk_regardingrecordid/name/number/url/type`) are filled for the IP right from a resolver-local supplement (`IncomingAssociationResolver.IpRegardingEntries`), because task 032b (DEF-21) is not built. The list is deleted when 032b adds the entries to `RegardingFieldMap`.
7. **ADR-015 fix found on the way.** `PopulateResolverFieldsAsync` logged the target's NAME at Debug (for a right, the invention title). It now logs entity, record id and type. Test `ThePairPopulationLogsNoRecordName_ForAnyTarget` fails on the old code.
8. **Office list unreadable.** If the office table or its `sprk_st3code` column cannot be read (a BFF deployed ahead of task 011's schema, or Dataverse failing) the matcher logs a Warning with `ip_number_offices_unreadable`, matches nothing, and does not retry for 2 minutes. Without this every inbound email would have run a failing query.

9. **Cited third-party documents (adversarial review F1).** An unlabelled number used to query the application column too, so "the examiner cited US 12,345,678 B2" could file to the firm's application with the same digits. The extractor now reads the kind code after the number: a `B` code makes it a registration number, an `A` code (a publication number, stored by no right) drops it, and an unlabelled US number printed `NN/NNN,NNN` is an application. A bare `A`/`B` after a space is a word, not a code (needs a digit, or must touch the number).
10. **Absent secure flag (adversarial review F1).** A masked `sprk_issecure` reads as absent. The storage resolver refuses that (`secure_flag_unreadable`), so the rung now treats anything but an explicit `false` as secure, on the right and on its family.

## Owner / email-owner decision (adversarial review item 3)

A reply in a MATTER thread that also names two of the firm's rights (say the US and EP counterparts) used to be Resolved on the matter. The criterion-3 rule (two matches: not auto-associated, ambiguous outcome recorded) now makes the ladder report status Ambiguous with `AutoFiled=false`; the matter is still written. This follows from the stated contract, but it will be common in IP mail. If the communication owners want the matter to stay auto-filed when only the IP rights are ambiguous, that is a mapper change (per-field ambiguity), not part of this task.

## ADR / hygiene

- Logs and provenance carry identifiers and outcome codes only: provenance is `ip-office-number:{outcome}:{office}`, never the number, title or email text.
- Placement (§10): the matcher, extractor and rung are small and stay with their callers (Ip/ and Engine/Rungs/). No new package, no background work, no endpoint.
- §11: existing = `IdentifierReverseLookupRung` (looks up well-formed identifiers across 7 core types, not office numbers; the number normaliser and office table are IP-specific), extension = a new rung inside the existing pattern, cost of nothing = FR-18 (mail about a patent never files to the right).
- Publish size (BFF hygiene §10 + NFR-01): `dotnet publish -c Release -r linux-x64 --self-contained false`, `Compress-Archive -CompressionLevel Optimal`, PDBs included, each from a fresh short-path worktree. Branch 42.33 MB; fresh `origin/master` (ede929d09a) 42.24 MB; delta +0.09 MB (against the branch's own merge-base 49da173069, 42.32 MB: +0.01 MB). Under the 5 MB justification line and the 60 MB ceiling. Baseline worktrees removed with `Remove-WorktreeSafe.ps1`.
- CVEs: no package reference added or changed; the NU1902/NU1903 audit warnings on `Microsoft.Identity.Web` / `Microsoft.Bcl.Cryptography` are on master too (builds here ran with `-p:NuGetAudit=false`).

## Tests

| File | Count | Covers |
|---|---|---|
| `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/IpOfficeNumberRungTests.cs` | 29 cases | criteria 1-4, 8; office list unreadable; secure (incl. absent flag); cited third-party documents; high-threshold ambiguity; engine-level resolve; ADR-015 log over resolver, rung and matcher |
| `tests/unit/domain/Ip/IpNumberNormalizerTests.cs` | +8 cases | criterion 7, both printed forms |
| `tests/Spaarke.ArchTests/ExternalDocumentNarrowingGuardTests.cs`, `AccessTableReaderScanTests.cs` | ratchet entries | the new `IpRegardingEntries` list and the two IP tables the rung reads |

The fake store answers the matcher's REAL query (it evaluates the conditions), so the columns and forms it asks for are what is tested.

## For the communication / email owners to review

- A new rung kind `RungKind.IpOfficeNumber = 11` and its two mapper eligibility sets.
- `IncomingAssociationResolver`: `IsDeterministic` includes the new kind; `PrimaryRegarding` reads `PrimaryRegardingEntries` (RegardingFieldMap.All plus the IP supplement); the ADR-015 log change.
- `CoreWritableEntities` default now includes `sprk_ipright`. If an environment sets `Communication:AutoFile:CoreWritableEntities` in App Settings it REPLACES the default, so that environment must add `sprk_ipright` or IP mail stays Suggested.
- Files NOT touched: `CommunicationService.cs`, `EmailDraftToolHandler.cs` (open PRs #3999, #4010). #4010 also edits `CommunicationModule.cs` (a different line); expect a trivial merge.
- Doc: `docs/architecture/communication-intelligence-architecture.md` §4.1 gets the rung row.

## Deferred (no issues filed; owners named)

| # | Item | Failure scenario | Owner |
|---|---|---|---|
| 1 | DEF-21 / 032b remainder | A caller-supplied IP regarding is skipped by `ExplicitReferenceRung` (`FieldFor` null); an email filed only under an IP record still counts as unfiled (`IsFiledToRecord`); replies and routes do not know IP | communication owners + uac-r2 (existing DEF-21, #4023) |
| 2 | Review UI label for `IpOfficeNumber` | The review surface shows the raw rung name (`provenance.ts` has no phrase for it) | communication owners |
| 3 | Environment override of `CoreWritableEntities` | See above: an App Settings list without `sprk_ipright` leaves IP mail Suggested | deployment owner |
| 4 | Long-form office names ("European Patent Office EP...") and numbers with spaces ("EP 23 123 456.7") | Not extracted; the mail falls through to the other rungs | IP module owner (extend extractor when real mail shows the need) |
| 5 | Query cost | The office-bounded equality query is unmeasured at production scale; the `*norm` columns' indexing is not set by this task | IP module owner (task 011 schema) |
| 6 | Sender-domain list is content in code | A new office domain needs a code change | IP module owner |
| 7 | Regex timeout in the extractor is silent | A pathological text near the 200 000-character cap drops later candidates with no log (the extractor is static, no logger) | IP module owner |
