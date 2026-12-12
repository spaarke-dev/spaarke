# Event Ribbon Commands

This folder contains the ribbon customization for Event entity command bar buttons.

## Contents

| File | Purpose |
|------|---------|
| `sprk_event_ribbon_commands.js` | JavaScript web resource for button actions (mirror: `src/dataverse/solutions/SpaarkeMaster/WebResources/`, kept identical) |
| `dialogs/sprk_event_{complete,reschedule,reassign}_dialog.html` | Dialog web resources, uploaded under their file names |
| (ribbon) | No ribbon file in this folder. The Event form Complete, Reschedule and Reassign buttons are defined by `infrastructure/dataverse/ribbon/EventRibbons/event-status-commands.xml` and deployed by the command-bar standard (`infrastructure/dataverse/ribbon/ThemeSwitch/`). The deployed ribbon is `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Event/RibbonDiff.xml`. |

## Buttons Included

### Main Form Command Bar
| Button | Action | Enable Rule |
|--------|--------|-------------|
| **Complete** | `POST /api/v1/events/{id}/complete` (no body; the server records today as the completed date) | Active events only |
| **Reschedule** | `PATCH /api/v1/events/{id}/due-assignee` `{ dueDate }` | Active events with due date |
| **Reassign** | `PATCH /api/v1/events/{id}/due-assignee` `{ assigneeContactId }` (a contact: the attorney, the paralegal or another contact) | Active events only |
| ~~Cancel~~ | Not on the ribbon: the BFF has no cancel route | - |
| **Add Memo** | Creates a memo through the BFF create path (`Spaarke.SecureChild.Ribbon.createChild`), records it in the event history and opens it | Always enabled |

Complete, Reschedule and Reassign write nothing on the client: the BFF owns the status, dates, stamps and assignee. Each
command loads `sprk_/scripts/bff_auth.js` and `sprk_/scripts/assignedaccess_postsave.js` first (the sign-in). The dialogs
open with `Xrm.Navigation.navigateTo` and return their result through `sessionStorage` under a one-time key; see the header of
`sprk_event_ribbon_commands.js`.

### Not on the ribbon

The script still holds functions for Close, Archive, On Hold, Resume and the bulk grid commands (Complete Selected and the others). No deployed button calls them.

## Deployment Steps

### Step 1: Upload the web resources

Upload each file under its own name, with the extension, and publish it:

| File | Web resource name | Type |
|------|-------------------|------|
| `sprk_event_ribbon_commands.js` | `sprk_event_ribbon_commands.js` | JavaScript (3) |
| `dialogs/sprk_event_complete_dialog.html` | `sprk_event_complete_dialog.html` | HTML (1) |
| `dialogs/sprk_event_reschedule_dialog.html` | `sprk_event_reschedule_dialog.html` | HTML (1) |
| `dialogs/sprk_event_reassign_dialog.html` | `sprk_event_reassign_dialog.html` | HTML (1) |

`scripts/Deploy-WebResourceInline.ps1 -DataverseUrl <org> -WebResourceName <name> -FilePath <file> -WebResourceType <3|1>` creates or updates one and publishes it. Copy each change to its SpaarkeMaster mirror in `src/dataverse/solutions/SpaarkeMaster/WebResources/` too; a test checks they stay identical.

### Step 2: Add Ribbon Customization

The buttons come from `infrastructure/dataverse/ribbon/EventRibbons/event-status-commands.xml` (a RibbonDiffXml fragment; its commands name the library `$webresource:sprk_event_ribbon_commands.js`, with the extension, as on the environment). It is an `add` row of the command-bar standard, so deploy it with `infrastructure/dataverse/ribbon/ThemeSwitch/Set-ThemeSwitchRibbon.ps1` (see `ThemeSwitch/README.md`), not by pasting XML into a solution by hand.

### Step 3: Icons

The fragment uses Spaarke icon web resources that SpaarkeMaster already ships (`sprk_/icons/cmd/...`); there is nothing to configure.

### Step 4: Test

1. Open an Event record in an open status (Draft, Open, On Hold or Reassigned).
2. Complete, Reschedule and Reassign are in the command bar (the overflow menu on narrow screens), with Add Memo.
3. Reschedule: pick a date; the form refreshes with the new due date.
4. Reassign: pick the attorney, the paralegal or another contact; the form refreshes with the new assignee.
5. Complete: confirm; the form refreshes as completed.
6. On a completed event, each of the three commands explains that the event is not open and changes nothing.
7. Add Memo: a memo is created and opened.

## Event History JSON Format

The `sprk_eventhistory` field stores a JSON array:

```json
[
  {
    "timestamp": "2026-02-05T10:30:00Z",
    "action": "completed",
    "userId": "00000000-0000-0000-0000-000000000000",
    "userName": "John Smith",
    "details": null
  },
  {
    "timestamp": "2026-02-04T14:15:00Z",
    "action": "rescheduled",
    "userId": "00000000-0000-0000-0000-000000000000",
    "userName": "Jane Doe",
    "details": "Due date changed from 2/5/2026 to 2/10/2026"
  }
]
```

### Action Types

| Action | Description |
|--------|-------------|
| `completed` | Event marked complete |
| `cancelled` | Event cancelled |
| `rescheduled` | Due date changed |
| `reassigned` | Owner changed |
| `memo_added` | Memo created for event |
| `status_changed` | Other status update |

## Troubleshooting

### Buttons not appearing
- Verify web resource is published
- Check browser console for JavaScript errors
- Ensure solution is imported and published
- Clear browser cache and reload form

### Enable rules not working
- Verify `statuscode` field values match `Spaarke.Event.StatusCode` constants
- Check `sprk_duedate` field exists on form (for Reschedule)
- Verify JavaScript functions are accessible in global scope

### Event History not updating
- Ensure `sprk_eventhistory` field is on the form (can be hidden)
- Check browser console for JSON parse errors
- Verify field permissions allow write access

## Related Files

- Design doc: `projects/events-workspace-apps-UX-r1/notes/design/event-completion-workflow.md`
- Events Page: `src/solutions/EventsPage/src/App.tsx`
- PCF Controls: `src/client/pcf/DueDatesWidget/`, `src/client/pcf/EventCalendarFilter/`
