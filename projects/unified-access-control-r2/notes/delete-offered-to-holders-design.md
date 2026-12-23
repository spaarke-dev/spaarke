# Delete is offered only to people who may delete: design (draft, 2026-12-23)

**Owner decisions (2026-12-22 and 2026-12-23, `decisions.md`).** "Delete should come with the permissions assigned to user." The Delete right in a person's roles decides. No separate list, and no role changes. A person who made a record by mistake can delete it themselves, if they hold the right.

**Status:** draft. Nothing built. Two Opus passes before a merge.

## 1. Today
- The shared grid adds Delete to every command bar (`DataGrid/commandBar/CommandBar.tsx`, `defaults.ts`). It asks about the selection, not about the right. Dataverse decides when the delete runs, as the signed-in user.
- A host can remove the button with `hiddenBuiltInCommands`. Nothing removes it by right.
- The confirmation names a count and the table's logical name, not the records.
- A selection is deleted with `Promise.all`: some may go and others stay, and the message says only that.
- `PrivilegeService.ts` in the shared library asks about rights with a request form that an older screen found unreliable (#234). Only type files refer to it.

## 2. What the user gets
1. **No Delete right on the table at all:** no Delete button.
2. **The right on the table, nothing selected:** the button is there, disabled, as today.
3. **Rows selected:** the button is enabled only when the person may delete every selected row. Otherwise it is disabled and says "You can't delete N of the selected records".
4. **Rights can't be read:** the button is disabled and says so. Never enabled on a guess.
5. **The confirmation names what goes:** up to five record names, then "and N more", with the table's display name.
6. **The result is exact:** which records were deleted and which were not. The rows that stay remain selected.

The button is a help for the user, not the protection. The server's check stays the only one that counts.

## 3. How
- One shared helper answers "may this person delete these rows", as the signed-in user: the table right once per table, then the rows when the selection changes (at most 50 at a time, the answer kept while the selection stands).
- **Checked on dev, 2026-12-23, read-only, as an administrator:**
  - Rights on a row: `RetrievePrincipalAccess` bound to the **user**, with the row as `Target`: 200, 0.24 s.
  - 50 rows in one `$batch`: 200, all 50 answered, 1.0 s. So the browser can ask, and no BFF change is needed for screens inside Dataverse.
  - The table right by name: `RetrieveUserPrivilegeByPrivilegeName`: 200, 0.33 s. The name uses the table's schema name.
  - **Still to check:** the same requests as an ordinary user without the Delete right, and on a row they can't read.
- `PrivilegeService.ts` binds the function to the **record**, which answers 404, so it always says "no rights". It is repaired and used, or removed. Not two helpers.
- Deletes run one after another, or in small groups, and each answer is kept.

## 4. Tables with their own delete
The generic Delete is not offered where a plain delete is wrong:

| Table | What applies |
|---|---|
| Matter, project, invoice, work assignment | `core-record-delete-design.md` (named role, preview, job) |
| Action (event with Tasks) | "Delete an Action with its Tasks": one BFF delete in one transaction, after a warning with the details. Comes after rules 405c and 405n |
| Rate card | Only the Procedures page; drafts only |
| Tables only the application writes | Never offered |

One list in the shared library holds these tables, with a guard test that compares it with the server's own list.

## 5. Other places that offer a delete
Same rule, same helper: the document lists (`SemanticSearchControl`, `DocumentRelationshipViewer`), Smart To Do's toolbar, Reporting. Not in scope: a person's own navigator pins, and the clean-up after a failed upload.

## 6. Tests and guard
- The six cases of section 2, each failing when its check is removed.
- A source-scan guard: a client file that calls `deleteRecord` uses the helper or stands on a reviewed list with a reason. It starts from today's list.
- Deploy: web resources only, on the owner's go. No role, no schema, and no BFF change.

## 7. Order
1. The check as an ordinary user. 2. Helper and grid. 3. The other screens. 4. The Action delete, its own task.
