---
name: pcf-import-customcontrol-row-stale-2026-12-11
description: Dataverse PCF import reports success but customcontrols row (version/manifest/clientjson) not updated; evidence it is platform-side, not the new property
metadata:
  type: reference
---

## 2026-12-11: PCF import success but customcontrols row stale (RecordSection 1.0.2, reloadOnChange)
**Question**: Why does a successful import (importjob customControl success, solution 1.0.2.0, bundle updated) leave the customcontrols row at 1.0.1, and what is the smallest supported way to make the new manifest live?
**Findings**: Not caused by the new property: Learn FAQ says optional properties CAN be added in a newer version (required ones cannot); RegardingResolver 1.2.0->1.3.0 added bound props and live row has them. Not caused by the zip (verified; importjob XML for 1.0.1 and 1.0.2 identical except version/serviceability build). Not a short cache (stale 20+ min with Consistency: Strong). customcontrol has NO unpublished layer (RetrieveUnpublished -> 0x80060888) and PublishXml has no customcontrol element (Learn: entities, ribbons, dashboards, optionsets, sitemap, webresources), so no publish can apply it. Natural experiment on spaarkedev1: every import with a customControl on server build 9.2.26114.00157 (12-11 onward: VisualHost 1.4.46, RecordSection x2) left the row stale while the bundle updated; on build .00156 (12-10) ~all 19 rows updated at import time (one exception: Conversation Panel 1.18.14 at 10:24). Repo notes (bff-performance-r1 lessons #2, pcf-deploy SKILL line ~425) already record the stale-row gotcha. Root cause not proven: platform-side suspected.
**Sources**:
- learn.microsoft.com/power-apps/developer/component-framework/faq (optional props addable)
- learn.microsoft.com/power-apps/developer/component-framework/issues-and-workarounds (version bump)
- learn.microsoft.com/dotnet/api/microsoft.crm.sdk.messages.publishxmlrequest.parameterxml (publishable set)
- C:\wt206\projects\bff-performance-r1\notes\lessons-learned.md
**Open questions**: whether runtime reads bound-property wiring from customcontrols.clientjson (so a stale row blocks reloadOnChange); whether a version bump or UI import or MS support ticket fixes it.
