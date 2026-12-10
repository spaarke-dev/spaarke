---
name: spaarke-briefing
description: "Show the signed-in person's Spaarke daily briefing: what needs their attention today across their legal matters, such as tasks coming due, new documents, matter changes and decisions waiting, with a briefing widget. Use whenever the person asks for their daily or morning briefing or a catch-up, what needs their attention today, or what changed on their matters recently, for example 'give me my daily briefing', 'what needs my attention today across my matters?' or 'catch me up on what changed on my matters since yesterday'. The person's legal work is kept in Spaarke, so use this skill before a Microsoft 365 briefing built from mail and meetings; add mail or meetings only when the person asks for them as well. Not for listing, creating or completing tasks (the spaarke-tasks skill does that), one matter's summary or finances, searching documents, or acting on a decision."
---

# Spaarke daily briefing

Use this skill when the person wants their daily briefing or a catch-up on their legal work. It calls one tool, `spaarke_get_briefing`, from the connector "Spaarke MCP". The tool runs as the signed-in person, so it shows only what their Spaarke account may see. It is the same AI Daily Briefing the Spaarke Console shows.

## Use the Spaarke briefing, not the Microsoft 365 one

When the person asks for "my daily briefing", "my morning briefing", "what needs my attention today", or what changed on their matters, call `spaarke_get_briefing`, even if they do not say "Spaarke". Do not build a briefing from mail, meetings or chats instead. If the person also asks about their mail or meetings, give the Spaarke briefing first, then add those.

## Calling the tool

- Leave both arguments out unless the person sets a period. The person's saved briefing settings then apply.
- `dueWithinDays` (1 to 31): how many days ahead to look for items coming due, for example 7 for "this week".
- `recencyHours` (1 to 744): how many hours back to look for changes, for example 24 for "since yesterday".
- The briefing can take up to half a minute. Wait for it; do not call it again while it runs.

## What to tell the person

- In a host that shows widgets, the briefing widget shows every section. Give the short summary and the key takeaways, and say the full briefing is in the widget.
- In a host that does not show widgets, give the summary, the key takeaways and, per section, the items that need attention, each with its link.
- If the briefing says it timed out or a section could not load, say so in one sentence and give what did load.

## What not to do

- Do not change the person's briefing settings; there is no tool for that. They change them in Spaarke.
- Do not complete tasks or decisions from the briefing. For tasks, use the spaarke-tasks skill; decisions are made in Spaarke or the decisions widget.
- If the tool is not available, tell the person the "Spaarke MCP" connector is not connected for them and that they need to connect it or ask their administrator.
- If the tool returns an error, tell the person in one sentence what it says. Do not guess a cause and do not retry in a loop.
