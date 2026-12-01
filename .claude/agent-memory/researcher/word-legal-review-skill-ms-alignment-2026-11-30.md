---
name: word-legal-review-skill-ms-alignment-2026-11-30
description: Alignment check of a Spaarke Word redline/review skill (fixed Office.js) vs Microsoft Copilot for legal; coexistence/routing docs; which internal assumptions are stale
metadata:
  type: reference
---

## 2026-11-30: Spaarke Word review skill vs Microsoft legal offering

**Question**: Is a per-practice Spaarke Word review skill (fixed Office.js applier) additive to Microsoft's legal offering, or does it overlap or conflict? What is documented about coexistence?

**Findings**:
- No change to Microsoft's legal offering since 10-29. Ignite (11-17) only repeats "20+ legal skills in Word and Cowork". MC1509799 was updated 11-09 (GA rollout completes mid-Dec 2026). RM571884 targets Desktop only. Blog roadmap: a Word defined-terms navigation preview, "later this month" (Oct), status unverified. Generic Word Copilot has had word-level Track Changes and comments since GA June–July 2026 (MC1384426, Win+Mac).
- Learn plugin docs still name only Chat, Cowork and DAs as skill hosts. **Word is undocumented as a plugin-skill host**, but plugins/administrator-guide (2026-11-16) says "Skills used in Word, Excel, and PowerPoint are stored in OneDrive today" and "You can't block an individual skill inside a package today". The Oct What's-New blog says the legal plugin brings "partner-built plugins directly into Word". Copilot running skill-carried Office.js is documented **nowhere**.
- Coexistence docs, Cowork only: cowork-plugins (2026-11-25) says that when a plugin skill has the same name as a built-in, "the agent determines which skill to use" (not "cannot override"). The use-cowork skill-evaluation "Conflict scan" says to resolve a conflict with an explicit handoff. In Chat, users control automatic invocation per skill. Store validation (Must fix) requires "differentiated Enterprise value beyond native Copilot Cowork capabilities". There is **no Word routing/precedence guidance**.
- Internal assumptions that are now stale: "Word never runs our plugin" (superseded by the accelerator's WP-2/WP-6); specialist §3.10 "plugin skills cannot override a built-in"; "users cannot switch built-ins off" (a Word user can toggle the Legal plugin off; admins cannot block individual skills).

**Sources**: learn manage-copilot-for-legal (10-13); support get-started-with-copilot-for-legal; support Copilot for Legal transparency doc; techcommunity 4564246 (10-15, raw-HTML extract), 4568528 (Oct what's new); mc.merill MC1509799, RM571884, MC1384426; learn plugins/plugin-type-skills (11-11), build-copilot-chat-skills (11-19), administrator-guide (11-16), cowork-plugins + use-cowork (11-25); Teams review-copilot-validation-guidelines (10-23); microsoft.com Copilot Ignite blog 2026-11-17.

**Open questions**: Will Microsoft support or block skill-supplied Office.js in Word? What is the routing precedence in Word between the Legal plugin's Review/Edit contract and a third-party skill? Does Word honour per-skill auto-invocation? What is the Word skill OneDrive path? Related: [[ms-copilot-for-legal-cowork-registry-2026-10-29]], [[copilot-legal-enablement-kit-deployment-paths-2026-10-29]], [[legal-word-ai-mcp-landscape-2026-09-01]].
