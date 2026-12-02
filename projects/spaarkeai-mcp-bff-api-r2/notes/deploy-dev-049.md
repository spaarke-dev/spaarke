# Task 049: deploy Phase 3 to dev (record)

## Prepared before the deploy (2026-12-02)

| Item | Value |
|---|---|
| Code to deploy | PR #3537, merged to master as `3ede489696285db6dc384226eadfcfa7ee791b05` (owner: "Yes, merge on green"; CI 51 pass, 0 fail). |
| Candidate | uac-r2 builds it from the merge (live line + master), with the spike and the file probe carried on. Merge SHA sent to uac-r2 2026-12-02 ~12:40Z. |
| Owner's go | **Not given yet.** It must name the exact candidate SHA and be given in uac-r2's session. A merge go is not a deploy go. |
| Test recipient | Owner-approved: the owner's own Spaarke work mailbox (given in this session 2026-12-02). The address is kept out of the repo; it is in the shared session notes. |
| Test matter | Created on dev (`spaarkedev1`) 2026-12-02 through the Dataverse MCP, on the owner's instruction ("you can create a new test matter via dataverse MCP"). |

### Test matter

| Field | Value |
|---|---|
| `sprk_matterid` | `a95d1835-61ee-f111-84ea-00224829aef9` |
| Name | TEST - Copilot email send (mcp-r2 task 049, 2026-12-02) |
| Number | MCP-R2-049-TEST |
| Type / practice area | Commercial / Commercial Transactions |
| Secure | No, and no container of its own, so the send archives to `Communication:ArchiveContainerId` (the non-secure path, like most dev matters) |
| Status | Working (Active) |
| Owner | The owner's user, so the signed-in test user can read it |

Documents on the matter (owner uploaded 2026-12-02): `Brightwater Mutual NDA WP3.docx` (`21be120d-641a-4cc2-8ed5-c6f3444262f1`, 30,286 B), the attachment for the test send, which also exercises the per-attachment same-matter check; and the archived upload notice `Documents uploaded - document record_20261202_150821.eml` (`d782a135-62ee-f111-84ea-002248359bb2`).

## Deploy record

_To be filled after the owner's go: candidate SHA, deployed and rollback SHAs, publish size (≤ 60 MB), gate result._

## Checks

_To be filled:_
- [ ] `tools/list` (model view) lacks `spaarke_send_email`;
- [ ] the compose widget opens;
- [ ] one test send archives one communication to the test matter (record the `sprk_communicationid`);
- [ ] the briefing, search and Decisions widgets still render;
- [ ] routing-eval run C prepared.
