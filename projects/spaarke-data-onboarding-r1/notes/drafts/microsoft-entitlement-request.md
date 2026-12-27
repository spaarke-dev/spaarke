# DRAFT: request to the Microsoft account team (owner sends; not sent)

> **Status: DRAFT. Nothing has been sent, no support case opened, no one contacted.** The owner decides who sends it and through which channel (account team, reseller or FastTrack; spec Unresolved Questions and design §20 Q7: the contact is not yet named). Fill the `{placeholders}` before sending. Internal notes in this box are for the owner and are removed before sending.
>
> - Backing research: `notes/dataverse-throughput-expectations.md` (limits, cases, unknowns). Decisions it serves: D-ON-11 (written entitlement position), D-ON-03 / NFR-01 (targets), FR-31.
> - When Microsoft replies, file the written reply and fill section 2 of the expectations note.
> - Volumes below are estimates from design §10.1 and carry no customer data. Re-check them against design §10.1 before sending.

---

**To:** {account-team-contact}, {microsoft-account-team-or-reseller}
**From:** {sender-name}, {sender-role}, {sender-organisation}
**Date:** {date}
**Subject:** Written position needed: Power Platform request entitlement for a one-off data onboarding load, and reference Dataverse bulk-load throughput

## 1. Purpose

We build a data-onboarding capability for our product, which runs on Microsoft Dataverse. It loads a new customer's existing records (intellectual-property assets, history events, tasks, contacts and organisations) into Dataverse once, at go-live, with a smaller delta load at cutover. The load is performed by a single dedicated application user using the Dataverse bulk messages (`CreateMultiple` and `UpsertMultiple`) on custom standard tables. We have no plug-ins and no Power Automate flows on these tables.

We have read the published guidance and want **Microsoft's written position** on two points before we commit load windows to customers: the Power Platform request entitlement for a load of this size, and reference throughput for the bulk messages.

## 2. The load

Estimates, not measurements. We are measuring on a production-sized test environment and can share results.

| Profile | Dataverse rows loaded once | Target window |
|---|---|---|
| Mid-sized customer | about 2.4 to 2.8 million | overnight, about 8 hours |
| Large customer (about 5 times Mid) | about 12 to 14 million | a weekend, about 48 hours |
| Cutover delta, either profile | a small fraction of the above | about 1 hour |

- Write path: `UpsertMultiple` keyed on an alternate key (source system and source record id), batches of about 100 to 1,000 rows, parallelism set from the `x-ms-dop-hint` value, affinity cookie off, `Retry-After` honoured.
- Identity: one application user, dedicated to the load, removed after cutover.
- Tables: custom standard tables with lookups and alternate keys; no plug-ins, no Power Automate flows.
- Environment: {environment-type}, region {region}, licensed as {licence-summary}.
- Hosting: the application user sits in {tenant-model: our own tenant shared by several customer environments / the customer's own tenant}. Please answer for both if the answer differs.

## 3. Questions

### Question 1: Request entitlement (the one we need in writing)

Your documentation says each row in a bulk request accrues to the Power Platform request limit, that application users share one tenant-level pool (25,000 requests per 24 hours for a tenant with Power Apps licences only, or 500,000 plus 5,000 per licence for Dynamics 365 Enterprise or Professional), and that Microsoft "reserves the right to enforce limits for overages" and will have "provisions for occasional overages on Dataverse, when enforced". It also says to contact the account team "to discuss a custom solution" if usage might exceed the limits. It also says Dataverse usage is not yet in the usage reports.

A Mid load is about 96 to 112 times the 25,000 pool in one night, and a Large load is several hundred times. Please give us, in writing:

1. Whether Microsoft treats a **one-off onboarding load** of this size by an application user as an acceptable overage, and under what conditions (for example, a notice to Microsoft, a load window, an environment type, a maximum per tenant per month).
2. Whether, and from when, request-entitlement limits will be **enforced for Dataverse calls**, and how we will be told before they are.
3. If enforcement applies to this load, **what capacity to buy** (which add-on or licence, how many units, for which tenant) and whether the add-on can be assigned to an application user, since the documentation says add-on packs cannot currently be assigned to users or flows.
4. Whether the answer differs between loads performed from **one tenant for several customer environments** and loads performed in **the customer's own tenant**.
5. How we can **see consumption** for Dataverse calls (the current preview reports cover Power Automate only), so we can report to you and to the customer.

### Question 2: Reference throughput and web servers

Your documentation gives service protection limits (6,000 requests, 1,200 seconds of execution time and 52 concurrent requests per user per web server in five minutes) but no per-row cost and no web-server count. We need both to size a load honestly. Please provide, for a production environment of the licence size in section 2:

1. **Reference throughput** for `CreateMultiple` and `UpsertMultiple` on a custom standard table (rows per second, with the batch size, parallelism and table width used), or the nearest figures Microsoft has.
2. The **typical number of web servers**, or the `x-ms-dop-hint` value we should expect, for an environment of that licence size, and what changes it.
3. Any **per-row server time** guidance for a table of about 60 columns with about 5 lookups and 1 to 2 alternate keys.
4. Whether **Microsoft can run, or help us run, a load test** on a production-sized environment under the support arrangements we have.

### Question 3: Message choice with alternate keys

1. For loads of this size, do you recommend `UpsertMultiple` on alternate keys, or `CreateMultiple` for new rows only? What is the expected cost of an upsert compared with a create in a bulk request?
2. Are lookups bound by alternate key inside a bulk request resolved with extra queries, as the dataflow documentation says for dataflows, or is there no extra cost?
3. Are `CreateMultiple` response ids returned in the same order as the targets?
4. Do the reserved-character restrictions on alternate key values (`/ < > * % & : \ ? +`) apply to the SDK key attributes and to `@odata.id` inside `UpsertMultiple`?
5. How long does an alternate-key index take to build on an empty table, and on a table of several million rows, and is the index built in the background after the load if the key is added late?

## 4. What we will measure ourselves

We do not expect Microsoft to do our testing, and our measurements decide the final windows. On a production-sized test environment, with synthetic data, we will measure: server time per row (derived), rows per second by batch size and parallelism, `CreateMultiple` against `UpsertMultiple`, lookup binding by alternate key against by id, throttling counts and `Retry-After` totals, alternate-key index build time, audit and database growth, search and system-job lag after the load, effect on interactive users, and the number of create and update operations issued (to compare with the request pool). We will share the numbers on request. Your written position on Question 1 and your reference figures from Question 2 let us check our measurements against yours.

## 5. What we ask for and when

- A **written reply** to Question 1 (a reference we can quote to customers and file with our records), and answers or pointers to Questions 2 and 3.
- By: {requested-date}, because the first customer load window is {planned-window}.
- Preferred contact: {sender-name}, {sender-email-or-channel}. Please copy {second-contact} if the answer needs to go to a different team (licensing, FastTrack or Dataverse engineering).

Thank you.

{sender-name}
{sender-role}, {sender-organisation}

---

## Owner checklist before sending (remove from the sent copy)

- [ ] Decide the recipient and channel: {account-team-contact} (Microsoft account team), reseller, or FastTrack. Spec Unresolved Questions: not yet named.
- [ ] Fill every `{placeholder}`; confirm {tenant-model} wording and whether to name our tenant (leave out tenant ids and customer names unless Microsoft asks).
- [ ] Re-check the volumes in section 2 against design §10.1; the figures are estimates.
- [ ] Confirm Question 1.4 matters for the hosting model in use (design §11: in Model 1 every customer's application users may draw on one pool).
- [ ] On reply: file it under `notes/` with its date; fill section 2 of `notes/dataverse-throughput-expectations.md`; tell the task 004 owner; if Microsoft says the entitlement **will be enforced** or gives a figure that makes NFR-01 impossible, reconfirm the targets with the owner (FR-31, NFR-01).
