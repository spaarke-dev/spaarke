# Standards protocol: which positions apply

Look for standards **before** reading the agreement in detail, and say what you used.

## Order of precedence

1. **A playbook the user names or attaches in this conversation.**
2. **The user's saved playbook** for this agreement type and side. Look in the user's OneDrive,
   in this order, and list what you find:
   - `Documents/Cowork/Playbooks/<Type>/Playbook master/` (for example `Documents/Cowork/Playbooks/NDA/Playbook master/`; the Type folders are `NDA` and `Legal Hold Notice`);
   - the folder named in the attorney profile (`Documents/Cowork/Profile/legal-profile.md`,
     line `Playbook folder:`). It may be a SharePoint team-site library (the firm's governed
     playbooks) rather than OneDrive. If you cannot open it, say so in one line, name the path you
     tried, and continue with the next source; never pretend you read it.
   A playbook file is Markdown in our format (`references/playbook-format.md`) or a `.docx` Word
   playbook. Prefer Markdown: it carries topic ids.
3. **The Spaarke baseline** shipped in `references/` (for the NDA: `baseline-mutual.md`).

More than one candidate at the same level: ask which one (one question card). None at levels 1–2:
use the baseline and say so.

## Validate before use

Run `python scripts/playbook_parse.py <playbook.md> --topics references/topics.json --side <side>`,
adding `--profile <the attorney profile>` when the profile exists (it applies the house positions below).
Run it with `--profile` on every path, so house positions never depend on which standard you use:
with the baseline, parse `references/baseline-mutual.md`; with a `.docx` playbook, parse
`references/baseline-mutual.md` too, only to read `house_positions`, `unmapped_house_positions` and
`house_suffix`.

- Exit 3 (format violation): show the listed errors, do not guess. Offer to use the baseline instead.
- `silent_topics`: for each, apply the baseline position and mark the topic "playbook silent;
  baseline applied" in the review result.
- A `.docx` playbook cannot be validated by script in this version: read it, map each position to
  a topic id from `references/topics.json`, and say "Word playbook mapped by the model; not
  validated".

## House positions (the attorney's overrides)

The profile's `## House positions` are positions the attorney always holds. They apply on top of
whichever standard you chose above, the baseline included, and win where they differ:

- `house_positions`: for each `{topic, position}`, that position replaces the playbook's Preferred
  position on the topic. A clause that meets the playbook (or its fallback) but not the house position
  is a deviation, not compliant or fallback. The playbook's other lines on the topic (model language,
  priority) still apply where they do not contradict it. In the review result, `basis` starts
  `House position:` with the attorney's words. This wins over "playbook silent": on a silent topic
  with a house position, the basis is `House position: <words> (playbook silent)`.
- `unmapped_house_positions`: positions with no topic id. Apply each where it fits by judgment, name
  the topic you applied it to, and say "house position placed by the model" in its `basis`.
- `house_position_warnings`: show them in one line; they never stop the review (an unreadable
  profile is one of them: review without house positions and say so).
- A house position never adds a topic: it only changes the position on a topic you already review.

## Provenance line (mandatory)

Every deliverable states, on page 1 and in chat, exactly one of:

- `Standards: <standards_line>`, copying `standards_line` from the `playbook_parse.py` output word
  for word (it already names the version once, for example `Spaarke NDA – Mutual v1.2 (customer
  playbook)`; never add the version again). For a `.docx` playbook: `<playbook title> (customer
  playbook)`, adding ` v<version>` only if the title does not already end with it
- `Standards: Spaarke baseline positions (not tailored) v<version>` (with no customer playbook, even though
  `references/baseline-mutual.md` also parses with a `standards_line` that calls it a "customer playbook":
  never copy that one; `<version>` is the baseline's `meta.version`)
- `Standards: Spaarke baseline positions (not tailored) v<version>, applied to a <side> review` when
  the baseline's side differs from the review side

then, when the parse returned a non-empty `house_suffix`, that text word for word (for example
` + 2 house positions (nda.residuals, nda.governing-law-venue)`), followed by `· Skill: <name> v<version>`.
