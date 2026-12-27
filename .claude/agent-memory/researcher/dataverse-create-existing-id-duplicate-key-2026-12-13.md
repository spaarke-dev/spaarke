---
name: dataverse-create-existing-id-duplicate-key-2026-12-13
description: Docs evidence on Dataverse Create with client-supplied existing GUID failing atomically (0x80040237); explicit statement absent
metadata:
  type: reference
---

## 2026-12-13: Create with caller-supplied existing primary id - atomic duplicate failure?
**Question**: Is a Dataverse Create (SDK/Web API) with an existing client-set Id documented to fail with duplicate-key fault (never upsert)?
**Findings**: Error table documents 0x80040237 / -2147220937 DuplicateRecord "SQL integrity violation" but does NOT tie it to Create-with-existing-Id. No page states Create with existing Id fails; only inferable: elastic-table docs say elastic tables "don't return an error" for non-unique PK (implies standard tables do), and Web API upsert note says Upsert is the way to create with a specific PK. Web API HTTP status for 0x80040237 undocumented. Duplicate detection (0x80040333, soft rules, suppressed by default) is separate from PK. Recycle-bin collision has its own code 0x80043239 DuplicatePrimaryKeyExceptionBinTable. Concurrency (exactly-one-wins) not documented anywhere; inferable only from SQL PK.
**Sources**:
- https://learn.microsoft.com/power-apps/developer/data-platform/reference/web-service-error-codes
- https://learn.microsoft.com/power-apps/developer/data-platform/webapi/create-table-row
- https://learn.microsoft.com/power-apps/developer/data-platform/org-service/entity-operations-create
- https://learn.microsoft.com/power-apps/developer/data-platform/use-elastic-tables
- https://learn.microsoft.com/power-apps/developer/data-platform/webapi/perform-conditional-operations-using-web-api
**Open questions**: Needs live probe for HTTP status + concurrent-create behavior.
