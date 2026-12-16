# Event Ribbons (`sprk_event`)

Ribbon fragments for the Event table. The source of truth for the live Event ribbon is SpaarkeMaster
`Entities/sprk_Event/RibbonDiff.xml`; these files are reference fragments merged by the `ribbon-edit` skill.

| File | What it adds |
|---|---|
| `customizations.xml` | Wizard launcher buttons on the Event form (Upload Documents, Summarize Files, Find Similar, Playbook Library; UDSS-043) |
| `createtodo-button.xml` | Create To Do wizard button (smart-todo-decoupling-r3 task 040) |
| `event-status-commands.xml` | Complete, Reschedule and Reassign on the Event main form (deployed by the command-bar standard) |

The former "Update Related" button (`RibbonDiffXml_sprk_event.xml`, `sprk_updaterelated_commands.js`) and the
`UpdateRelatedButton` PCF were removed on 2026-12-16 (#4147): they could not call the push endpoint and were never
deployed. Pushing a record's mapped values to its existing children is done from the **Push Updates** button, which
opens the Record Family panel (`sprk_fieldmapping_push.js` → `sprk_recordfamily`) on any table that is the source of
an active field-mapping profile.
