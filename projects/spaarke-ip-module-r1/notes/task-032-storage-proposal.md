# Task 032: where IP content is stored (proposal for uac-r2 and the owner)

Status: **PROPOSAL, not decided.** Nothing in this task changes storage. `RecordContainerResolver` still refuses every record that is, or belongs to, an IP family or right with 409 `container_ip_storage_not_decided` (task 030 F3, `RecordContainerResolver.cs:304` and `:829`). This proposal is the condition for lifting that refusal (DEF-14).

## What is being decided

Where the files of IP content go in SharePoint Embedded (SPE):
- documents filed under a family or a right (`sprk_document.sprk_relatedipfamily` / `sprk_relatedipright`);
- the archived `.eml` and the attachments of an email whose regarding is a family or a right;
- files of a To Do, task, memo or analysis that regards a family or a right.

### Why it is an access-model decision

SPE permissions are additive. A file in a container is readable by every member of that container, and no per-file permission can take that back (`RecordContainerResolver` class remarks). So the choice of container sets the widest possible file-level audience. Dataverse record security narrows only what the BFF lists, not what SPE allows.

### Facts this proposal relies on

- A family is always created ordinary in R1. Its access columns are server-owned (task 030 K1, `RecordTableRules.Ip.cs`), and Make Secure provisioning resolves only the three external-grant roots (project, matter, work assignment).
- The family is a core root, and the right is an intermediate. The family is a non-grant root: no external caller ever reaches it (task 030 F1, `SecureChildLineage.NonGrantRoots`).
- An ordinary core record's content is stored today in its own `owningbusinessunit`'s container. A secure root's content goes to its own `sprk_containerid`, or the call fails closed.
- `sprk_ipfamily` and `sprk_ipright` carry `sprk_issecure` but no `sprk_containerid` (design 10.2, uac-r2 2026-12-09). #3995 is on this branch, so container lookups skip the IP tables.
- Ethical walls on the family are task 031.

## Options

### Option 1: the business-unit container

**1a. The family's own business unit.** A family, or any row under it, resolves the way an ordinary matter does: the family's `owningbusinessunit` gives the BU container. The family is owned by its unit team (task 030 ownership), so its business unit is well defined. A right and a row on a right reach the family in one hop through the stamp the resolver already reads.

**1b. The parent matter's container.** Use the matter the family or right links to (an optional lookup, design 10.3). If that matter is secure, use its own container; otherwise use its BU container.

Access impact:
- **1a.** Every member of the family's business-unit container can read the file at SPE level. This is the same exposure an ordinary matter's documents have today, so it adds no new class of exposure.
  - A family placed in a practice-group business unit (design 10.4) keeps files inside that group.
  - It does **not** isolate a family from the rest of its business unit. An ethical wall on a family (task 031) then holds only at the Dataverse and BFF level, not at the file level. That is the same limit an ordinary matter with a wall has.
- **1b.** File access follows the matter, not the family. That gives a wrong or unstable answer in three cases:
  - a family with no matter has no answer;
  - a family with several matters (law-firm pattern: one matter per application) has several answers;
  - re-linking a matter moves the right answer without moving any files.

  A document filed under a matter **and** a family already resolves through the matter today. 1b adds nothing for that case.

Schema needed:
- **1a and 1b: none.** No `sprk_containerid` on IP tables, no new securable column, and so no Redis eviction.
- Code: `RecordContainerResolver` treats `sprk_ipfamily` as an ordinary root that resolves through its owning business unit. The right and its rows are intermediates under it. The 409 is removed, and `IncomingCommunicationProcessor.IsPermanentContainerRefusal` drops the code.
- Search (DEF-17) and the external rules are unchanged: they hold by the family, not by the container.

### Option 2: the family's own container

Each family gets its own SPE container. `sprk_containerid` is stamped on `sprk_ipfamily` and provisioned the way a secure project's container is. All content under the family goes there.

Two variants:
- **2a. Every family.** One container per family, from creation.
- **2b. Secure families only.** This follows the matter model: an ordinary family uses Option 1a, and a family made secure gets its own container through Make Secure provisioning.

Access impact:
- **True file-level isolation per family**: only the family's members can reach its files. This is the only option under which an ethical wall on a family also holds at SPE level.
- **2a costs.** Thousands of containers (one per patent family), each provisioned at create, which adds latency and a failure point to the family wizard. Container membership must be kept in sync per family. Container-type limits and cost must be checked with the SPE topology doc (`docs/architecture/SPAARKE-SPE-CONTAINER-TYPE-TOPOLOGY.md`).
- **2b** makes the family a fourth Make Secure root. That is an **access-model change** owned by unified-access-control-r2 (design 10.2), and it overlaps task 031.

Schema needed:
- `sprk_ipfamily.sprk_containerid`.
- The family in the Make Secure provisioning roots.
- Field security on the family's access columns (DEF-12).
- After the schema import, the deploy steps evict the Redis key `sdap:dv:dv-securable-entities:v3`. Otherwise the BFF keeps the old securable-table list for up to 6 hours, and a family container reads as unowned (design 10.2).
- `SecureChildLineage`, the container lookups that #3995 made skip IP tables, and the secure-root registry would all need uac-r2 changes.
- `sprk_ipright` stays without a container: it is an intermediate.

### Option 3: keep refusing in R1

Leave the 409 in place for R1.

Access impact: **none.** Nothing under a family is stored, so nothing can leak at file level.

Functional impact:
- No document can be filed under a family or right through the BFF.
- An inbound email filed under a family is kept as a record, but its content and attachments are withheld (permanent skip, task 030 F3).
- Outbound archive placement for such an email is Skip.
- R1's FR-17 acceptance criterion ("a document can regard a right and appear in that right's lists") is **unmet**. Office actions, filing receipts and certificates, which are the core content of a patent record, cannot live with the right.
- Users who file an IP document under the matter instead get the matter's storage and visibility, which hides the IP filing.

Schema needed: none.

## Recommendation

**Option 1a now, with 2b as the planned follow-up, both agreed with uac-r2 first.**

- 1a gives an IP family the same storage and the same file-level exposure as an ordinary matter, with no schema change and no Redis step. It meets FR-17 for documents and email content.
- Its known limit is file-level walls: a wall on a family holds in Dataverse and the BFF, not in SPE. It should be stated in the release notes. Ordinary matters have the same limit.
- 2b is the matter-equivalent path to file-level isolation. It belongs with task 031 (walls on the family), after DEF-12, and only if uac-r2 agrees that the family becomes a Make Secure root.
- 1b is rejected: it gives no answer, or several, for a family.
- 2a is rejected for R1: a container per patent family at create time is a large provisioning load and a new wizard failure point, for isolation most families do not need.
- If uac-r2 does not agree to 1a before R1 ships, **Option 3** stays, and FR-17's document part is recorded as unmet in R1.

## What happens after a decision (not in this task)

- **1a:** a follow-up task changes `RecordContainerResolver` (the family resolves through its owning business unit; remove the 409 and its permanent-skip code). It updates the task 030 tests that assert the 409 (`ChildRecordContainerResolutionTests` IP rows, `IpDocumentLinks`, `RegardingPairResolverParityTests`). uac-r2 reviews it. Search stays held (DEF-17); external stays hidden.
- **2b:** a uac-r2-owned change to the Make Secure roots, plus the schema, field security and Redis eviction steps above. It is sequenced with task 031 and DEF-12.
- **3:** no code. Record FR-17's document part as R2.
