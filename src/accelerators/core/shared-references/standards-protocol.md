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
   A playbook file is Markdown in the Spaarke playbook format (`playbook_parse.py` checks it and
   names each problem; the setup skill explains the format) or a `.docx` Word playbook. Prefer
   Markdown: it carries topic ids.
   The Spaarke package also puts its own playbooks in `Playbook master/`. When `playbook_parse.py`
   reports `"baseline": true` for a file found there (its text is a shipped `references/baseline-*.md`),
   it is the Spaarke baseline, not a customer playbook: use it as level 3 and copy the line it writes.
3. **The Spaarke baseline** shipped in `references/`, for the side the user represents. For the NDA:
   mutual → `references/baseline-mutual.md`, receiving → `references/baseline-receiving.md`,
   disclosing → `references/baseline-disclosing.md`.

The side is the one the user states, else the attorney profile's. Side not stated and none in the
profile: use mutual (the mutual baseline at level 3) and say so.
More than one candidate at the same level: ask which one (one question card). None at levels 1–2:
use the baseline for the user's side and say so. "The baseline" below means that file.

## Validate before use

Run `python scripts/playbook_parse.py <playbook.md> --topics references/topics.json --side <side>`,
adding `--profile <the attorney profile>` when the profile exists (it applies the house positions below).
Run it with `--profile` on every path, so house positions never depend on which standard you use:
with the baseline, parse the baseline for the user's side; with a `.docx` playbook, parse that
baseline too, only to read `house_positions`, `unmapped_house_positions` and `house_suffix`.

- Exit 3 (format violation): show the listed errors, do not guess. Offer to use the baseline instead.
- `silent_topics`: for each, apply the position of the baseline for the user's side and mark the
  topic "playbook silent; baseline applied" in the review result.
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
  for word; never write it yourself and never add the version again. The parser writes the right line
  for each standard: a customer playbook gets its title and version once, for example `Acme NDA –
  Mutual v1.2 (customer playbook)`; a baseline (output
  `"baseline": true`) gets `Spaarke baseline positions (not tailored) v<version>` for the mutual one
  and names the side for a one-sided one (`Spaarke baseline positions, receiving (not tailored)
  v<version>`), with `, applied to a <side> review` when the review side differs from the
  baseline's side (pass the review side with `--side`)
- for a `.docx` playbook only (it is not parsed): `Standards: <playbook title> (customer playbook)`,
  adding ` v<version>` only if the title does not already end with it

then, when the parse returned a non-empty `house_suffix`, that text word for word (for example
` + 2 house positions (nda.residuals, nda.governing-law-venue)`), followed by `· Skill: <name> v<version>`.
