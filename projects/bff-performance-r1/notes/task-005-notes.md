# Task 005 notes — Document Intelligence Retry-After spike

Status: DONE (2026-12-08). Decision: BUILD the manual poll loop in task 012 (mean saving ≈ 0.85 s per extraction). Result: `notes/spikes/docintel-retry-after.md`.

Resolution of the block: the owner chose option 3 below in the coordinating session's chat (2026-12-08): use the dev account key for this one read-only spike. The coordinating session ran it (the task agent declined a relayed approval). The key was read at run time into a local variable and never printed, logged or stored; only non-sensitive repo fixtures were analysed; the dev resource was not changed. This deviates from the POML constraint "no key or secret" with the owner's explicit approval.

The history below is the original block.

## What happened

- Task constraint: use the dev Document Intelligence resource with the developer's own `az login` identity; no key or secret.
- Escalation trigger: if the dev resource cannot be reached with the developer identity, stop and report.
- Check 1 (read-only `az cognitiveservices account show`, resource `spaarke-docintel-dev`): the endpoint is the regional `https://westus2.api.cognitive.microsoft.com/` and the custom subdomain is empty.
- Check 2 (one read-only GET of the `prebuilt-read` model metadata with a developer-identity bearer token, no document sent): HTTP 400, message says a custom subdomain is required for token authentication, otherwise an API key is required.
- This matches the remark in `TextExtractorService.CreateDocIntelClient` (measured 2026-08-22): the dev account has no custom subdomain, so sign-in by identity cannot work until one is added. Adding a subdomain is irreversible and changes the endpoint URL consumers use, so it is an owner decision. The task also forbids using the key.

## Options for the owner

1. Add a custom subdomain to the dev Document Intelligence account and grant the developer identity Cognitive Services User. Irreversible; changes the endpoint URL that dev config consumes.
2. Run the spike against `spaarke-docintel-prod` (it has a custom subdomain, per the code remark) with the developer identity, using non-sensitive sample files only. Needs the owner's OK for a prod resource and a role for the developer identity.
3. Allow a key for this one read-only spike (the POML forbids it today).
4. Decide without a live spike, from existing telemetry only. The 7-day dev figures (p50 2.2 s, median gap between polls 2,018 ms) cannot separate the service's Retry-After from the SDK's default interval, so this is weaker evidence.

## Code facts gathered (for whoever runs the spike)

- `TextExtractorService` starts analyses with `WaitUntil.Completed` at `:866` (`prebuilt-read`) and `:1096` (`prebuilt-layout`), under a linked cancellation token with `DocIntelTimeoutSeconds`.
- The SDK waits max(polling interval, Retry-After). A manual loop would use `WaitUntil.Started` and `UpdateStatusAsync` / `GetRawResponse().Headers` to read Retry-After each poll.
- Decision rule (POML): build the manual loop in task 012 only if the measured saving is at least 0.5 s per extraction; otherwise drop.

rework: none task 005
