# Decisions — accelerator-claude-r2

Full rationale for decisions summarized in `CLAUDE.md` §3. Newest first. Earlier decisions (2026-11-07 to 2026-12-06)
are recorded in `research.md` §7–§10.

## 2026-12-12 — spec interview (design-to-spec)
- **Plugin name `spaarke-legal`, permanent.** The zip carries several practices (nda, legal-hold), so r1's
  `plugin.package` (`spaarke-nda`) would mislead, and a Claude plugin's name can't change after users install it.
- **r2 builds the shared changes; accelerator-r1 reviews them.** A notice goes first under the consolidation process.
- **Phase 0 spike first.** L1 decides whether a `{{script_dir}}` token is needed, so it runs before the token work.
- **Section-only `commercial-legal` seed.** It is generated purely from the standard: no copy of Anthropic's template
  (so no drift and no Apache-2.0 notice), and it doesn't overwrite a user's existing profile.

## 2026-12-12 — §8.6 answers (owner: "Use your defaults")
See `research.md` §8.6.
