# Task 115: signal-map resolver (pure)

Code: `src/server/shared/Spaarke.Rules/SignalMap/` (the placeholder `Namespace.cs` is deleted). Tests: `tests/unit/Spaarke.Rules.Tests/SignalMap/`. Spec FR-29, D-DK-29, design 9.0.

## What was built

| Type | Role |
|---|---|
| `SignalMapResolver` | Built once from loaded `SignalMapDocument`s (plus optional `SignalPatternRule`s); `Resolve(SignalInput)` is a read-only lookup, thread-safe. `BuildDiagnostics` lists entries left out (`ENTRY-INVALID`, `PATTERN-INVALID`) |
| `SignalInput` | One signal: office, `AsOf` date, optional source, IP type, filing type, code (+ optional code kind), form number, title, template fingerprint |
| `SignalResolution` | Small, stable result shared with task 508: `Status`, `Entry` (the matched `SignalMapEntry`: Action type code, base date, fiction, facts, scope), `Confidence` (`Exact` / `Pattern`), `Trust`, `IsAmbiguous`, `AlternativeEntryIds`, `Diagnostics` |
| `SignalPatternRule` | A regular-expression match supplied by the host for an entry (the schema has none, see "Deviations") |
| `SignalPhrase` (internal) | Title folding |

## Precedence and tie-break (CM-2)

Every entry that matches and applies is a candidate; the winner is the best by this order, each step deciding only what the earlier ones left tied:

1. precedence tier (`SignalMapPrecedence`, lower wins): structured code, then document code / form number, then title phrase / fingerprint;
2. confidence: exact before pattern;
3. longer code prefix;
4. an entry that names the signal's office before an `ANY` entry;
5. an entry restricted to the signal's filing type before an unrestricted one;
6. the entry in force since the later date (newer edition of the office's list);
7. lower entry id, ordinal text (`US-PAT-10000` < `US-PAT-9999`);
8. earlier position in the input.

Steps 1-6 are the rule; 7-8 only make the pick repeatable regardless of the order of entries or maps. When entries still tied after step 6 **differ in any effect** the result is `IsAmbiguous`, `Trust = Red`, the lowest id is returned and the other ids are in `AlternativeEntryIds` (diagnostic `AMBIGUOUS`, which names what differs). The effect is: Action type code, base date, fiction, extracted facts (compared as a set of name and source) and the trust cap (after the title clamp to yellow). Tied entries with the **same** effect are interchangeable and not ambiguous. A lower tier that disagrees with the winner is not reported (code beats title).

**One implementation, shared with the release check (review of wave 3a).** The match key, the ordering and the effect comparison live in three internal pieces that both `SignalMapResolver` and `ContentReleaseValidator` (task 105: RV112, RV114) use, so the content check cannot drift from runtime:

| Piece | Role |
|---|---|
| `SignalEntryRules` | Field an entry reads (`SignalField`), whether the resolver can index it (`Problem`), the value key (`ValueKey`: code and form number trimmed ordinal; title and fingerprint `SignalPhrase.Fold`; the match mode is not part of it, so an `exact` and a `phrase` title are one lookup), the office rule (`NamesOffice`), the trust cap, and `EffectDifferences` / `SameEffect` |
| `SignalRank` | Steps 1-6 as one comparer; returns the deciding step (1-6, 0 = tie) |
| `SignalOverlap` | For two entries: can one signal match both (same field and value key, or a prefix that starts the other's value; windows meet; restricted filing types share one) and, over every office the two can share (each named office plus one "other" office only an `ANY` entry fits), what the resolver does: not at all, decided by tier or confidence (steps 1-2), interchangeable, settled by steps 3-6, or ambiguous. Worst case wins |

A signal that names no source, IP type or code kind matches every one (`SignalInput`), so those three never keep two entries apart in the overlap analysis; office, filing type and the effective dates do.

## Matching

- Code and form number: whole value, ordinal, **case-sensitive**, input trimmed; prefix entries by `StartsWith` ordinal (confidence `Pattern`).
- Title phrase and fingerprint: **whole phrase after folding**, for both the `exact` and the `phrase` mode (project constraint "title matching is a normalised phrase match"). Folding (`SignalPhrase`): Unicode white space to one space and trimmed, zero-width characters and soft hyphen dropped, typographic apostrophes / quotes / dashes to ASCII, `char.ToLowerInvariant` per character. No containment, no accent stripping, no edit distance.
- Scope: office (ordinal, ignore case; `ANY` fits all), source, IP type (null input fits all), filing type (a restricted entry needs a signal naming one of its filing types; unknown filing type fails closed). Effective window: `From..To` inclusive of `AsOf`.
- Trust: the entry cap, held to yellow for title / fingerprint kinds or the title tier even for a hand-built entry; red when ambiguous or unresolved. The resolver never raises trust; the channel (authenticated feed vs email) lowers it further (hand-off to 501, 505, 507).
- Fiction: the entry is passed through. A hand-built entry whose fiction does not fit its base date (notification-fiction without fiction, or a fiction with another base date) is left out with `ENTRY-INVALID`.

## Regular expressions and timeouts

Only `SignalPatternRule`s use a regex: `RegexOptions.CultureInvariant`, a match timeout (default 250 ms, host may set 1 ms to 1 minute; outside that range the constructor throws `ArgumentOutOfRangeException`). A timeout returns an **unresolved** result with `PATTERN-TIMEOUT` and the entry id, **even when another entry also matches** (a rule that could not be evaluated might have outranked it; fail closed, goes to the red queue). A pattern that does not compile is left out with `PATTERN-INVALID` in `BuildDiagnostics`. Code and phrase matching use no regex at all (no ReDoS surface).

## Deviations and observations

1. **The signal-map schema has no regular expressions** ("no regular expressions, by design"), while this POML's steps and acceptance criteria require a number-pattern matcher and a catastrophic-regex test. Resolved without touching the schema: pattern rules are a resolver-level input (`SignalPatternRule`) the host supplies next to the loaded maps; nothing in the current content feeds them. Prefix entries are the only "pattern" in the content (confidence `Pattern`). If the owner wants regex in content, the schema needs a `matchMode: pattern` (schema v1.x, tasks 001/102/105).
2. **`exact` and `phrase` behave the same for titles** (both folded). The draft US map (task 004) has 104 `exact` and 1 `phrase` title entries; with strict exact matching almost every title would miss on a case difference. Task 209 should author title entries as `phrase`.
3. **Draft US map has 10 duplicate signals with different Actions** (US-0010/0011 `3P.TRANS.FOR`, 0012/0013, 0023/0024 `ACPA`, 0034/0035, 0050/0051 `APDS` (IP types differ: PATENT vs PATENT+DESIGN, so ambiguous only for a patent), 0062/0063, 0256/0257, and the trademark titles 0328/0329, 0336/0337, 0372/0373). All of them resolve ambiguous (red), and the release check reports each as RV112. Task 209 / 105 should decide each (CM-2): the resolver does not hide them.
4. `AsOf` is the date entries are tested against (the document, mail or event date). The caller chooses it; an entry with a future `From` does not match a signal dated before it.
5. The channel "origin" (feed vs email) is not an input. The `structuredCode` / `documentCode` tier is a property of the entry; a code read from a document matches a `structuredCode` entry (the draft map labels all IFW codes `structuredCode`). Origin-based lowering of trust is the caller's.

## Open owner questions (legal-semantic, decided provisionally in code)

| Id | Question | Provisional choice (reversible in `SignalMapResolver.CompareRank`) |
|---|---|---|
| Q-115-1 | An overlap (CM-2) that ties on every rule and differs in any effect (not only the Action): pick one or return `Unresolved`? | Pick the lowest id, flag ambiguous, trust red, list the alternatives, so the red queue shows the choices. Returning `Unresolved` is a one-line change |
| Q-115-2 | Among overlapping entries should the later `Effective.From` win (newer edition of the code list)? | Yes (step 6), after office and filing-type specificity |
| Q-115-3 | Should a title phrase match when it only *contains* the entry phrase ("Re: Notice of Allowance...")? | No: whole phrase only. Extracting the title line from an email or PDF is the detector's job (505) or the AI layer's |
| Q-115-4 | Are IFW and feed codes case-sensitive? | Yes, strict ordinal. A feed that lower-cases a code would be unmapped (fail closed), not mis-mapped |
| Q-115-5 | A signal with no filing type against an entry restricted to filing types | Does not match (fail closed). Only matters once the IP module (filing type) is wired before the map runs |
| Q-115-6 | Should a lower-tier disagreement (code says A, title says B) be surfaced? | Not in the result (kept small). Task 507/508 can run the resolver on the title alone to compare |

## Hand-offs

- **209** (US signal map curation): resolve the CM-2 duplicates above; make title entries `phrase`; add ADVS, ABN5, FLRCPT.O, maintenance-fee, missing-parts and the TM titles; `UsDraftSignalMapTests` (corpus test) gives the resolved/unlisted counts to ratchet. The 40 corpus negatives carry no code or title in the map (they are emails); run them through the detector, then the resolver.
- **105** (validation): done through the shared pieces above: RV112 (error) = the resolver would return ambiguous; RV114 (warning) = it settles the overlap by steps 3-6 (deliberate precedence content may rely on) or the two are interchangeable. The resolver tie-break is the runtime fallback, not a substitute.
- **501 / 505 / 507** (pollers, email detector, gate): build `SignalInput` per channel; lower `Trust` by channel (email never green); show `IsAmbiguous` and `AlternativeEntryIds` on the review card; `Unresolved` goes to the red queue and the unmapped-signals list.
- **508** (AI interpreter facade): `SignalResolution.Unresolved` is the AI's entry condition; `Entry.Scope` is the closed candidate set. Keep `SignalResolution` small; add members only with a reason.
- **500** (or whoever builds the host): construct one `SignalMapResolver` per release (it holds the index; thread-safe) and pass `SignalPatternRule`s only if content needs them.

## Not done

- No new schema or content change, no edit to `Model/`, `Assemble/`, `Dates/`, `Canonical/` (other agents' files).
- `dotnet format` not run.
