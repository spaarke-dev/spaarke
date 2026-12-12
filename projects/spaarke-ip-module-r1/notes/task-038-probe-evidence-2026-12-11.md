# Task 038 — owner refusal probe on DEV (2026-12-11)

Owner go in chat, 2026-12-11. Run with the operator's Dataverse token (Web API), against https://spaarkedev1.crm.dynamics.com. A throwaway owner team was created in "Spaarke Business Unit 1", test rows were created and deleted, and the team was deleted. Leftover probe rows after both runs: 0.

| Table | Owner | Result |
|---|---|---|
| sprk_ipfamily | Business unit default team (holds Spaarke Basic User) | Refused, 0x80040299 "Read Privilege Check For Owner failed" |
| sprk_ipfamily | Owner team with no role | Refused, 0x80040299 |
| sprk_ipfamily | Owner team holding IP User (Read on the table) | Allowed (row deleted) |
| sprk_ipfamily | Secure Record Owners team | Allowed (row deleted) |
| sprk_ipright | Business unit default team | Refused, 0x80040299 (with and without a family) |
| sprk_ipright | Owner team with no role | Refused, 0x80040299 |
| sprk_ipright | Owner team holding IP User | Allowed (row deleted) |
| sprk_ipright | Secure Record Owners team | Allowed (row deleted) |
| sprk_ipwizardrun | — | Not probed: the table is not in DEV yet. Probe after its schema apply. |

Conclusion: Dataverse refuses an owner whose roles lack Read on the table. The resolver's current non-secure IP owner (the business unit's default team) cannot own IP rows, so task 038 is required before any IP create runs against DEV. The probe used the IP User role only as a stand-in for "a role with Read"; task 038's owner role is Read Basic on the IP set.
