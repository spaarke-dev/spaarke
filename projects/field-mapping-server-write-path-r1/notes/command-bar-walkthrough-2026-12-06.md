# Command-bar walk-through — 8 NativeCreate tables (dev, 2026-12-06)

> Read live on dev (Matter Management app) after theme r3's decision 11 and ThemeSwitch PrimaryControl imports and the owner's Regenerate (~18:05Z). Order is left to right; "overflow" is the ⋮ menu in order. Read as text from the DOM at a 1440×900 viewport (button text, not screenshots). The owner fills in "Wanted".

| Table | Surface | Live order (visible) | Overflow | Wanted (owner) |
|---|---|---|---|---|
| Matter | Form (MAT-000032) | Save, New Matter, Delete, Refresh, Create, Upload Documents, Push Updates, Access | Word Templates, Run Report, Dark Mode | Save, Delete, Refresh, New Matter, Create, Upload Documents, Push Updates, Access, Word Templates, Reports, Dark Mode (owner, via theme r3) |
| Matter | List | New Matter, Delete, Show Chart, Refresh, Run Report, Excel Templates, Export to Excel, Import from Excel | Dark Mode | |
| Project | Form (PRJ-000048) | Save, New Project, Delete, Refresh, Upload Documents, Create, Push Updates, Access | Word Templates, Run Report, Dark Mode | Same as Matter (owner, via theme r3); Upload should follow Create |
| Project | List | New Project, Delete, Show Chart, Refresh, Run Report, Excel Templates, Export to Excel, Import from Excel | Dark Mode | |
| Work Assignment | Form | Save, New Work Assignment, Save & Close, Deactivate, Delete, Refresh, Create To Do, Access | Run Flow, Word Templates, Run Report, Dark Mode | |
| Work Assignment | List | Assign Work, Delete, Show Chart, Refresh, Run Report, Excel Templates, Export to Excel | Import from Excel, Dark Mode | |
| Event | Form ("Event Assign Work main form") | Save, New Event, Save & Close, Deactivate, Delete, Refresh, Navigator | Create, Add Memo, Upload Documents, Run Flow, Word Templates, Run Report, Dark Mode | |
| Event | List | New Event, Delete, Show Chart, Refresh, Navigator, Run Report, Excel Templates | Export to Excel, Import from Excel, Dark Mode | |
| Document | Form (.eml document) | Save, New Document, Check Out, Save & Close, Deactivate, Delete, Refresh, Download | Send to Search Index, Refresh (2nd), Navigator, Create To Do, Open in Compose, Run Flow, Word Templates, Run Report, Dark Mode | |
| Document | List | New Document, Delete, Show Chart, Refresh, Navigator, Run Report, Excel Templates, Export to Excel | (not read) | |
| To Do | Form | Save, New To Do, Save & Close, Deactivate, Delete, Refresh, Navigator, Flow | Word Templates, Run Report, Dark Mode | |
| To Do | List | New To Do, Delete, Show Chart, Refresh, Navigator, Run Report, Excel Templates, Export to Excel | Import from Excel, Dark Mode | |
| Communication (Email) | Form | Save, New Email, Save & Close, Deactivate, Delete, Refresh, Navigator, Create To Do, Flow | Word Templates, Run Report, Dark Mode | |
| Communication (Email) | List | New Email, Delete, Show Chart, Refresh, Navigator, Run Report, Excel Templates, Export to Excel | Import from Excel, Dark Mode | |
| Report Card | Form | Save, New Report Card, Save & Close, Deactivate, Delete, Refresh, Flow, Word Templates | Run Report, Dark Mode | |
| Report Card | List | Delete, Refresh, Show Chart, Run Report, Excel Templates, Export to Excel, Import from Excel, Dark Mode (no New: gridButton none by design) | — | |

## Observations to follow up

- **Test Matter MCP-R2-049-TEST** (a95d1835-…) shows a different form bar: Save, Delete, Refresh, Create Event, Create Project, Create To Do, Find Similar, Playbook Library; no New Matter, Push Updates or Access. The ordinary Matter is as expected. Cause unknown (record state or enable rules); check before judging.
- **Project form**: Upload Documents is before Create; theme r3's decision 11 meant to put it after Create. Cause (theme r3): the generated Create menu button had no Sequence of its own, so the bar fell back to file order. Fixed on theme r3's branch (every generated menu and the Dark Mode switch carry their Sequence); it needs one more ThemeSwitch import and a Regenerate, on the owner's go. It touches no NativeCreate node.
- **Navigator** is still on Event, Document, To Do and Communication (removed only from Matter and Project by decision 11). Not in decision 11, so it is the owner's call.
- **Document form** shows Refresh twice (bar and overflow). Theme r3 is looking at it.
- **Report Card list** has Refresh before Show Chart, unlike the other lists.

## After the New move (read 2026-12-07 03:17–03:22Z)

Read after the owner's Regenerate (02:58Z) and a cache clear in the browser pane, at 1440×900, as DOM text. Theme r3's ts8 (Project Create/Upload order) and #3820 (New after Refresh) are both on dev. `-Verify` passed on all 23 tables at 03:11Z.

| Table | Form bar (visible) | Overflow |
|---|---|---|
| Matter (MAT-000032) | Save, Delete, Refresh, **New Matter**, Create, Upload Documents, Push Updates | Access, Word Templates, Run Report, Dark Mode |
| Matter (MCP-R2-049-TEST) | Same as MAT-000032 | Same |
| Project | Save, Delete, Refresh, **New Project**, Create, Upload Documents, Push Updates | Access, Word Templates, Run Report, Dark Mode |
| Work Assignment | Save, Save & Close, Deactivate, Delete, Refresh, **New Work Assignment**, Create To Do | Access, Run Flow, Word Templates, Run Report, Dark Mode |
| Event | Save, Save & Close, Deactivate, Delete, Refresh, **New Event**, Create | Navigator, Add Memo, Upload Documents, Run Flow, Word Templates, Run Report, Dark Mode |
| Document (.eml) | Save, Check Out Document, Save & Close, Deactivate, Delete Document, Delete, Refresh Document | Download Document, Send to Search Index, Refresh, **New Document**, Navigator, Create To Do, Open in Compose, Run Flow, Word Templates, Run Report, Dark Mode |
| To Do | Save, Save & Close, Deactivate, Delete, Refresh, **New To Do**, Navigator | Run Flow, Word Templates, Run Report, Dark Mode |
| Communication (Email) | Save, Save & Close, Deactivate, Delete, Refresh, **New Email**, Navigator | Create To Do, Run Flow, Word Templates, Run Report, Dark Mode |
| Report Card | Save, Save & Close, Deactivate, Delete, Refresh, **New Report Card**, Run Flow | Word Templates, Run Report, Dark Mode |

- New sits directly after the platform Refresh on all 8 forms. On Document, the platform Refresh and New Document fall into the overflow, together and in that order, because of the document buttons that come before them.
- Matter and Project now match the owner's order (Save, Delete, Refresh, New, Create, Upload, Push Updates, then Access, Word Templates, Reports and Dark Mode). Project's Upload/Create order is fixed by theme r3's ts8.
- **MCP-R2-049-TEST resolved:** after the cache clear its bar equals the ordinary Matter's, so the earlier reading was a stale cached bar, not a record rule.
- Open, and theme r3's to raise: Navigator on Event, Document, To Do and Communication; Document's two Refresh buttons (the Spaarke "Refresh Document" and the platform Refresh). List views were not re-read; their New is unchanged.
