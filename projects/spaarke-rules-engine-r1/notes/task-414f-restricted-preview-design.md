# Task 414f: impact preview for restricted families, design

> Status: **uac-r2 agrees with the shape** (PR 4585, 2026-12-24); its seven changes are in. **The owner answered the three questions in §2** (2026-12-24). No code before 414c, 414d and 414e are done. The code gets two uac-r2 passes. Needed before go-live (owner, 2026-12-23).
> Builds on [`rules-job-replan.md`](rules-job-replan.md); what is not said here is as it says there.
> Changes no role, identity, queue, storage account, setting or Dataverse table.

## 1. What it does

A general impact preview leaves out every restricted right. 414f previews those rights too, and shows each result only to people who can open that right.

**Restricted right:** a right that is "effectively secure" by the shared rule 414c delivers; unknown counts as restricted.
**Restricted family:** the restricted rights that share the same secure records above them (matter, project). A restricted right with none above it is a family of its own. This is the partition that recalculation already uses (413a). It is not a patent family.

**Example.** An administrator previews release 2027.Q2 and gets the general report. For a restricted matter with four rights, the preview finds two changed due dates. Someone on that matter opens "Previews for my restricted records" and sees those two lines. The administrator's report, progress and history look the same as if that matter did not exist, unless the administrator can open the matter.

## 2. Owner's decisions (2026-12-24)

| # | Question | Decided | Not chosen |
|---|---|---|---|
| Q1 | Who starts a restricted preview? | **It starts by itself after every general preview.** Nobody has to know or ask, and no family is forgotten | A person who can open the family starts it. It is then previewed only if someone thinks of it, and the request needs a restricted run record of its own, which this design does not have |
| Q2 | Who is told that one is ready? | **The people responsible for the affected rights** (assigned attorney and paralegal), if they may open them, and only when something changes. The notice names no record. Administrators are not told. When nobody responsible may open the record, nobody is told and it only shows in the list | Nobody is told; people look in their own list |
| Q3 | Must a rules release wait until these previews are read? | **No.** The administrator decides when to apply it, and every general report has the same reminder to leave time. What follows: a release can be applied before anyone has read a restricted preview, and the administrator cannot be told so | A fixed waiting time after every preview, the same whether or not restricted rights exist. It also delays urgent corrections |

## 3. How it runs

| Step | Who | What |
|---|---|---|
| 1 | BFF | When a general preview completes, records and starts one restricted run for the same rule versions and settings. **Always**, also when no right is restricted |
| 2 | Job | Selects only restricted rights, evaluates as in 414d, writes one result file per family, then one index file: which right is in which file, and the hash of each file |
| 3 | Job, then BFF | The completion message carries the hash of the index file and nothing about its content. The BFF marks the run completed |
| 4 | BFF | Tells the people of Q2 |
| 5 | BFF | Shows a reader the lines that reader may see |

The restricted run is a second run kind of the same job, with its own manifest, message and retention folder rule (30 days). It has the same fixed time limit as a general run, and no administrator action can stop it or show it.

**A restricted run that fails** never changes the general report or its status, and is not silent. It is started again once by itself. If it fails again, an operator alert goes out with a fixed code and the run id, and everyone who opens the list sees the same line (§5), whether or not they have restricted records.

## 4. Who may see what

**For every read, the BFF decides per right, for the signed-in person. All must hold:**
1. The person's own query, with their own token, returns the right.
2. There is no No Access decision for that person on the right or on anything it is filed under.
3. The index matches the hash in the completion message, the file matches its hash in the index, and the report has not expired.

The BFF goes from the right ids in the person's own query result, through the index, to the file. It never looks for a file through the records a right is filed under now, because those can change after the run.

**A failure is not an empty list.** If the person's own query, the index or a file cannot be read or does not match its hash, the route answers 503, the same for everyone. If only the No Access check of one right gives no answer, that line is left out and a fixed code is logged.

Both routes are for internal people only: the shared internal-caller filter answers 403 before anything is read, as on the other rules routes. That says something about the caller only.

The rules administrator role gives no extra access here, and is not needed to read. Every read is decided again; nothing is cached between people.

**An outsider learns nothing from lists, reports, status, messages or logs.** These are requirements, each with a test:

| Where | Rule |
|---|---|
| List and report routes | A person with nothing to see gets an empty list. A report that exists but is not theirs, one that has expired and one that never existed give the same answer, word for word |
| `sprk_rulesimulation` | One row per restricted run, with status and rule versions only. No native user can read the table. It names no person, because nobody asked for it; so it can never count as the preview that a settings apply needs. The BFF application user writes it, as every run row. Count columns stay empty; no family, file or error that depends on a family |
| Administrator's pages | Never show that a restricted run is waiting, running, finished or failed. An administrator who opens the list sees what everyone sees. The general report is complete before the restricted run starts |
| File names | Random, never a record id. Only the index links them |
| Files in the container | Only the job and the BFF get data access by default. The customer deployment guide says so |
| Logs, messages, dead letters | Fixed codes and the run id. No family id, right id or number of families, rights or files |
| A right that cannot be evaluated | A line in its own family file, never in the run's status or error count |

**Changes after the run.** A right that becomes restricted disappears from the general report (414e) and is covered by the next preview. A right that stops being restricted stays in its family file, under the same checks. A right filed elsewhere is judged by where it is filed when someone reads.

## 5. Wording

| Where | Text |
|---|---|
| Every general report, always | "Covers only rights you can open. Restricted rights are never included here; they are previewed separately for people who can open them. Allow time for that before you apply this release." |
| Restricted report | "Covers only restricted rights you can open." |
| Empty list | "There are no previews for you to read." |
| List, for everyone, after a run that failed twice | "The latest preview of restricted records did not finish." |
| Notice (Q2) | "A rules change affects records you are responsible for. Open the preview to see what would change." |

The first text replaces "Restricted rights are never included in previews." It never says whether any exist. The notice goes to one person at a time and at most once per person for the same set of rule versions, however many previews are run and however many families are affected. Whether the person may open the right is decided again when the notice is sent.

## 6. Reuse (root CLAUDE.md section 11)

| Need | From |
|---|---|
| Restricted or not, in pages, same answer as the BFF | 414c |
| Evaluate, compare, write files, resume | 414d |
| Start, stop, status, time limit, per-reader query, hash check, expiry | 414e |
| Partition per secure root | 413a's rule (`HeldSecureAnswer` roots), moved with 414c |
| No Access decision | `SecureShareNoAccessGuard.CheckRecordAndSecureParentsAsync` |
| May this person be told | `NotificationRecipientAccess.CheckAsync`, `InternalShareEndpoints.ClassifyEligibility` |
| Who is responsible | `NotifyRecipients` and the existing notice delivery |

**New:** one run kind, the index file, one list route and one report route. **Extension:** 414e's routes require the rules administrator and the readers here need not be one, so a separate route is safer than a condition inside an administrator route. **Cost of doing nothing:** a rules release changes restricted dockets without anyone seeing it first.

**Placement** (`.claude/constraints/bff-extensions.md`): evaluation in the job, outside the BFF. The routes, access decisions and notices stay in the BFF, because they need the reader's token and the BFF's access components.

## 7. Conditions on earlier pieces

- **414c:** gives the secure records above a right, not only yes or no. It proves, once and for 416 too, that both this and the No Access decision follow an IP right to everything it is filed under: under a secure matter, a secure project, both, through its patent family only, and with a parent that cannot be read. It is built on code that holds the IP module's tables.
- **A right that is Restricted itself, with no secure record above it:** the No Access list applies to secure records only, so the person's own query decides. An answer that cannot be determined always refuses. Both ways are tested.
- **414d:** the choice of rights (general or restricted) is a parameter, and a run can write several result files.
- **414e:** completion carries one hash of an index in both kinds, and the per-reader check is a component both report routes call.

## 8. Tests that must exist

- An outsider's responses (list, report, general report, status) are byte for byte the same with and without a restricted family in the data, run ids and times aside.
- A person who can open one of two restricted families sees that one only, with nothing that hints at the other.
- A rules administrator who cannot open the family sees nothing of it; a person who can open it and is not an administrator sees it.
- A person with a No Access decision on the right, or on a record above it, sees nothing and is not told. The same when the decision cannot be read; the other lines stay.
- Access removed after the run removes the lines at the next read.
- A general report never holds a restricted right, and a restricted file never holds a right of another family.
- A right filed elsewhere after the run is still found, and is judged by its new place.
- An unreadable query, index or file gives 503 and never an empty list. A person flagged external gets 403 before anything is read.
- A run that fails twice raises one alert and shows the same line to every caller.
- A changed index or family file is refused; an expired report is refused while its file still exists.
- A restricted run is started when no right is restricted, and its messages, logs and row have the same shape.
- A settings apply refuses a restricted run's row as its preview.
- The notice holds no record name, id or number, and a person gets at most one for the same set of rule versions, also after several previews.
- A run killed part-way and resumed gives the same results and no second notice.

## 9. Not in this piece

Applying changes to restricted Tasks (413c), approving a restricted docket build (415, 416), and any acknowledgement of a restricted preview: a record that one is missing would show that the family exists.
