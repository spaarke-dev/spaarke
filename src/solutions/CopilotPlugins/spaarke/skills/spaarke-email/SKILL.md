---
name: spaarke-email
description: "Draft an email about a matter in the Spaarke email window, where the person reviews it, attaches the matter's documents as real attachments and sends it, and Spaarke files the sent email under the matter. Matters are kept in Spaarke, so any matter named by number (such as MAT-000113) or by name is a Spaarke matter, even when the person does not say 'Spaarke'. Use whenever the person asks to draft, write, compose, prepare or send an email that names a matter or a document filed under one, for example 'draft an email to opposing counsel about matter MAT-000113', 'email outside counsel about the Acme matter and ask for a budget estimate' or 'email the Brightwater NDA to the client'. Use this instead of drafting in Outlook: an Outlook draft is not filed under the matter and attaches documents only as links. Not for email that names no matter, and not for reading or searching mail."
---

# Spaarke email

Use this skill when the person wants to email someone about a Spaarke matter. The email is drafted in the Spaarke email window, a widget shown in the conversation. The person reviews it there, keeps or removes the suggested attachments, and presses Send. Spaarke sends it and files it under the matter, with the attachments.

The tools come from the connector "Spaarke MCP". They run as the signed-in person, so they see only the matters and documents that person's Spaarke account may see.

## Use Spaarke, not an Outlook draft

When the email is about a matter, use the steps below, even if the person does not say "Spaarke": matters are kept in Spaarke, and a matter number such as MAT-000113 is a Spaarke matter number. Do not draft it in Outlook, and do not offer the Outlook draft card or an Outlook send for it. An Outlook draft is not filed under the matter, and it can only link to a Spaarke document, not attach it.

Use Outlook only when the person asks for it by name, or when the email has nothing to do with a Spaarke matter.

## Steps

1. **Find the matter.** Call `spaarke_find_records` with the matter number or name the person gave, for example `MAT-000113` or "Brightwater NDA". If more than one matter matches, ask which one. Do not guess. If none matches, say so and stop.
2. **Find the documents to attach**, if the person named any. Call `spaarke_list_documents` for that matter, and pick the documents whose names match what the person asked for. If a named document is not in the list, tell the person it is not filed under that matter. Do not attach a document from another matter.
3. **Open the draft.** Call `spaarke_compose_email` with:
   - `matterId`: the matter's id from step 1;
   - `to` and `cc`: the addresses the person gave (leave them out if none were given);
   - `subject`: a short subject, for example the matter number and the topic;
   - `body`: the message, as plain text, with blank lines between paragraphs and no markup;
   - `suggestedDocumentIds`: the ids of the documents from step 2.

## What to tell the person

- Say that the draft is open in the Spaarke email window, that it has not been sent, and that they review it and press Send there.
- List the recipients, the subject and any suggested attachments by name. Ask them to check that each attachment is still selected before sending.
- If the host does not show widgets, say the Spaarke email window could not open here, and that they can send the email from the matter in Spaarke.

## What not to do

- Never say the email was sent. Only the person can send it, from the Spaarke email window. You cannot send it, and there is no tool for you to send it with.
- Do not draft the same email in Outlook as well.
- Do not invent a matter, a recipient address or a document. Ask when one is missing or unclear.
- If a tool is not available, tell the person the "Spaarke MCP" connector is not connected for them and that they need to connect it or ask their administrator. Do not fall back to an Outlook draft without telling them that it will not be filed under the matter.
- If a tool returns an error, tell the person in one sentence what it says. Do not guess a cause and do not retry in a loop.
