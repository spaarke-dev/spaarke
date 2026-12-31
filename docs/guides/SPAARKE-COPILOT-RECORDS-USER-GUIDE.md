# Matters and Projects in Microsoft 365 Copilot: User Guide

> **Last Updated**: December 30, 2026
> **Purpose**: How to create, view and update matters and projects with Spaarke for Microsoft 365 Copilot.
> **Audience**: Legal staff who use Copilot Chat or Cowork

---

## Overview

You can ask Copilot to open, start or change a matter or project in Spaarke. Copilot prepares the work and opens a Spaarke window. You check what it prepared, and nothing is saved until you press **Finish** or **Save**.

You see and change only what your Spaarke access allows.

**Say "in Spaarke"** in your request. It helps Copilot pick Spaarke instead of another tool.

| You want to | Say, for example |
|---|---|
| See a matter or project | "Show matter MAT-000123 in Spaarke" |
| Start a new one | "Create a matter in Spaarke for the Acme lease dispute" |
| Change one | "Change the title of matter MAT-000123 in Spaarke to Acme lease renewal" |

Copilot may ask for your permission before it uses Spaarke. Choose **Allow once** to continue.

## Chat or Cowork

| | Copilot Chat | Cowork |
|---|---|---|
| Works from what you type | Yes | Yes |
| Reads attached files into the form | Copilot may read the file and pass on what it found | Yes, Spaarke reads the file |
| Saves attached files to the record | No | Yes |

To create or change a record from a document and keep the document with it, use Cowork.

## View a matter or project

Ask by number or by exact title. A card shows the number, title, description, type, practice area and assigned person. Press **Open in Spaarke** to open the full record.

- If more than one record has that title, Copilot lists them. Answer with the number.
- A new record can be opened by its number or title right away. It can take some time before it also appears when you ask Copilot to *search* for records.

## Create a matter or project

1. Ask Copilot to create it in Spaarke. Include what you know: title, description, type, practice area.
2. In Cowork, attach files if you want Spaarke to read the details from them.
3. The Spaarke window opens. With files, it shows its progress while it reads them, and you can edit the form when it is done.
4. Check every field. Details found in a file replace what you typed for the same field.
5. Press **Finish**. Spaarke creates the record and saves the attached files with it.

With large files (about 30 MB in all) this can take half a minute or more. Keep the window open until it says the record was created.

The number is given by Spaarke. To set **Assigned To**, ask Copilot to update the record after you create it.

To add or remove a file, tell Copilot. You cannot change the files inside the window.

## Change a matter or project

1. Tell Copilot which record and what to change.
2. The card opens with the old and new values. Untick any change you do not want. With a file attached, the card can also hold changes Copilot found in the file, such as a new title; they are already ticked.
3. If a name has more than one match, choose the right one.
4. If you attached a file, answer whether to save it to the record.
5. Press **Save**.

If someone else changed the record in the meantime, Spaarke saves nothing and asks you to start again.

### What you can change

| Field | From Copilot |
|---|---|
| Title, Description, Type, Practice Area, Assigned To | Yes |
| Number | No, Spaarke sets it |
| Assigned Attorney, Assigned Paralegal, Assigned Law Firm, Assigned To External | Not in this version. Change them in Spaarke |

## Files

| Limit | Value |
|---|---|
| Number of files | 5 |
| Size of each file | 10 MB |
| Size of all files together | 30 MB |
| Types | PDF, Word (.docx), Excel (.xlsx), email (.eml) |

- Each file in one request needs its own name.
- If another record already has a file with the same name, both files are kept.

## Time limit

Copilot keeps a prepared create or change for 4 hours. After that, ask again.

## Common messages

| Message | What to do |
|---|---|
| "The record changed; ask again." | Cancel, then ask Copilot for the change again |
| "No details were found in the files. Fill in the form yourself." | Type the values and press **Finish** |
| "Pick one match for each ticked lookup, or untick it." | Choose a match, or untick that change |
| "Answer whether to save the file." | Choose yes or no; **Save** then works |
| "Spaarke cannot tell whether your earlier Save went through. Open the record to check before you try again." | Open the record and check before you ask again |
| "Spaarke did not confirm the create, so the matter may have been created." (or "project") | Press **Finish** again. It does not make a second record |
| Copilot says it cannot find the record | Check the number or the exact title. You get the same answer when you do not have access |

## Related

- [`SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md`](SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md): setup, for administrators
