---
name: cowork-output-display-and-workspaces-2026-12-02
description: Findings (2026-12-02) on Cowork output preview/HTML/links/open-in-Word, Copilot Workspaces (renamed Notebooks, Frontier) vs Cowork Projects
metadata:
  type: reference
---

## 2026-12-02: Cowork output display, file links, Workspaces vs Projects
**Question**: How does Cowork show HTML/charts/links/Word handoff, and what are Copilot Workspaces vs Cowork Projects (and can a skill drive them)?
**Findings**:
- Cowork preview pane renders HTML (Learn use-cowork, 2026-11-25) but no page says it auto-opens a file or that a skill can trigger it; user selects the file in session or side-panel Output folder. In-chat visuals are only: Adaptive Cards built-in skill (Learn, no detail), MCP Apps widgets (iframe, width 200-720 px, height <=640, `ui://` resource, needs MCP server), App skill (Frontier, hosted app via Copilot Managed Runtime, needs usage billing).
- Preview toolbar has "Open in native app" (documented). For an edited existing Office file Learn says open in Cowork side-by-side or directly in Word/Excel/PowerPoint. "Office in Copilot" (Frontier, 2026-10-09 blog) opens a created Word doc side by side with the conversation. No tracked-changes statement for Cowork anywhere.
- Workspaces = renamed Copilot Notebooks (support.microsoft.com; MC1535647 updated 2026-11-20): Frontier first (Nov 2026), standard release Dec 2026, deferred by Jan 2027; features vary by licence. RM579889 (roadmap, 2026-11-19): Preview Nov, GA Dec 2026. MC1559638 (2026-11-18): activity feed, suggested workspaces, team presence, group ownership, add a Project as a reference. Projects (Cowork, Learn cowork-projects 2026-10-27) are private to the creator, hold tasks/instructions/outputs, store nothing themselves (files stay in OneDrive). No API/Graph/skill action to create a Workspace or add files found. No documented member-to-member messaging; Autopilot @mention in Teams only.
- Beware: web search returns Anthropic "Claude Cowork" bug reports (claudeissues.com) that are NOT Microsoft Copilot Cowork.
**Sources**:
- https://learn.microsoft.com/en-us/copilot/cowork/use-cowork (2026-11-25)
- https://learn.microsoft.com/en-us/copilot/cowork/cowork-projects (2026-10-27)
- https://learn.microsoft.com/en-us/copilot/cowork/mcp-apps-support (2026-09-08)
- https://learn.microsoft.com/en-us/copilot/cowork/cowork-build-apps (2026-11-19)
- https://learn.microsoft.com/en-us/copilot/cowork/cowork-faq (updated 2026-12-02)
- https://mc.merill.net/message/MC1535647 ; https://mc.merill.net/message/RM579889 ; https://mc.merill.net/message/MC1559638
- https://support.microsoft.com/en-us/microsoft-365-copilot/copilot-notebooks-to-copilot-workspaces (undated)
- https://www.microsoft.com/en-us/copilot/blog/2026/11/17/copilot-at-microsoft-ignite-expanding-whats-possible-with-intelligence-built-for-work/
- https://techcommunity.microsoft.com/blog/microsoft-copilot-blog/introducing-office-in-the-new-microsoft-copilot-app/4561230
- https://microsoft.github.io/mwkorea/copilot/CoworkHTML/ (MS Korea, 2026-06-07; HTML via Cowork saved to OneDrive-synced session output folder)
**Open questions**: whether a skill's script-written file outside the Cowork folder appears in Output panel (untested; owner test needed); whether Cowork file reply carries a clickable webUrl; whether Workspaces get a Graph API.
