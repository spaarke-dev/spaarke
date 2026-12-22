# Slow Office save and Change filing (tasks 165, 166) and "Save again" removal (164)

Owner, 2026-12-22: "yes fix slow save/Change"; "yes remove save again" (emails only; Word's save-as-new stays).

## Measured (dev build 94, App Insights appId 6a76b012-46d9-412f-b4ab-4905658a9559)
| Request | Operation id | Time | Dataverse calls |
|---|---|---|---|
| PATCH /api/communications/{id}/filing (moved, 1 document) | 3abe648fc9b7f9bf1a3bb6a5d8bfcbba | 28.2 s | 264 (214 SDK + 50 Web API) |
| POST /api/office/save (new capture) | 0e96cd71608c45475cbef5c4e6ad7270 | 21.8 s | 129 (107 SDK + 22 Web API) |

The calls run one after another. Over 24 h the fastest 5% of Dataverse calls took 78 ms and the median about 87 ms.

## Causes
1. **Distance (both).** The BFF runs in West US 2. Dataverse resolves to `bn1--namcrmlivesg711`, which reads as a Virginia datacentre (inferred from the name, not confirmed). The 78 ms floor fits that. OpenAI and Service Bus are in East US; Search, Redis and Document Intelligence are in West US 2. Moving the BFF is an owner/infrastructure decision, not part of 165 or 166.
2. **Save waits for enrichment.** `EmailUploadCaptureService` awaits `EnrichAsync` before the file is stored: 14:53:27.6 to 14:53:38.0 = **10.4 s of 21.8 s** (two of the three gpt-4o-mini calls, proposals, task, notifications). The rest: association ladder 4.1 s (needed: it decides C's status, which decides the filing), C + thread 3.5 s, store and record 3.2 s.
3. **Change repeats reads.** By log count: `businessunit` 21 times and `team` 22 times for a few distinct rows, `sprk_matter` 25+, `sprk_communication` 34. `RecordOwnerLookupCache` exists for this but the filing route does not use it. The child tables (about 14) are probed one by one, for the document and again for C.
