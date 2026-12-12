# Task 421: rule-defined Event task assignment, notes

## Step 1: uac-r2 design review (2026-12-10): NO objection

The owner's decision on external assignees stands and replaces uac-r2's internal-only condition for this path.

**What an external assignee means today (uac-r2, from code):**
- **Access-conferring columns.** `sprk_assignedto`, `sprk_assignedto1` and `sprk_assignedto2` are Contact entries in the `sprk_event` access-conferring registry (MembershipOptions). Filling them is an access decision.
- **External portal (CIAM).**
  - The contact-plane membership walk is not composed on CIAM (AccessibleRecordSetService ~3255-3275, behind `includeDerivedMemberTerms`).
  - AssignedAccessMaterializer handles only project, matter and work-assignment roots, so no share or grant is created for an event; portal reach follows the root grant.
  - **TO CONFIRM during build:** does the portal's event list for a granted root filter by assignee? If yes, the engine Task's subject and description are visible to the external assignee, so rule task text must be written for that reader. Tell the owner.
- **Internal contact plane:** a contact with a standing grant reaches the event through these columns, by design (FR-34).
- **AssignTaskNotifier** runs only from the FR-51 assign step, never from the engine create. It emails an external assignee a portal link on a later human reassign; unchanged.
- **TodoAssigneeOwnerReconciliationJob** selects only unfiled `sprk_todo` rows; engine `sprk_event` Tasks are out of scope.
- No column-security or table-permission change.

**Conditions (binding):**
1. **No widening.** A slot's contact comes ONLY from one of the six named contact columns on the record the Task is filed under or its FR-26 core chain, then the source Action as the fallback. Never from a related or lookup hop, outcome or payload data, or organization columns. The Task's audience stays a subset of the parent's.
2. **Closed role set.** Rules and customer docketing settings name role CODES from a server-side closed map to exactly those six columns.
   - An unknown code, a missing column or an empty value leaves the slot blank, with a warning carrying the code and no value.
   - Settings never name a column or a contact id.
   - Docketing settings must be admin-only and server-validated. **Confirm who can edit them (task 418)** and tell uac-r2.
3. **Inactive or missing contact:** blank with a warning. The only fallback to a different person is AssignedToDefaults for `sprk_assignedto`, whose internal-only precedence is unchanged.
4. **The 404 conditions hold:** creator-decided; Tasks only; always filed; one parent read set; no notifier; outcomes cannot name any of the three slots (must-fire per slot).
5. **Tests:**
   - must-not-fire: a contact on a sibling or unrelated record;
   - must-fire: each slot from each role code;
   - an external contact is accepted only from the parent's columns.

uac-r2 wants the implementation diff before merge.