---
name: spaarke-search
description: "Search the signed-in person's Spaarke documents by what they say, or find a Spaarke matter, project or invoice by name, number, party or topic, and present the results once, in the Spaarke search results widget or in one table. Use whenever the person asks to search Spaarke, find documents about a client, party, clause or topic, or find a matter, project or invoice, for example 'search Spaarke for documents related to Acme', 'find the NDA documents for Brightwater' or 'which Spaarke matter is about the Smith lease?'. The person's legal documents and matters are kept in Spaarke, so use this skill before searching SharePoint, OneDrive or mail; add those only when the person asks for them as well. Not for listing every document of one matter, opening or summarising one document, a matter's summary, tasks or finances, or the daily briefing."
---

# Spaarke search

Use this skill when the person wants to find Spaarke documents or records. It calls two tools from the connector "Spaarke MCP":

- `spaarke_search_documents`: documents, found by what they say (a topic, clause, party or phrase).
- `spaarke_find_records`: matters, projects and invoices, found by name, reference or invoice number, party, people or topic.

Both run as the signed-in person, so they return only what that person may open in Spaarke. Both show their results in the Spaarke search results widget, where the host shows widgets.

## Choosing the tool

- "Documents about…", "files related to…", "find the clause…": call `spaarke_search_documents` with the topic or party as `query`.
- "Which matter…", "find the project…", "invoice number…": call `spaarke_find_records`.
- "Search matter X for …" (a topic inside one record): first find the record with `spaarke_find_records`, then call `spaarke_search_documents` with the topic as `query` and `entityType` and `entityId` set to that record.
- "The documents of matter X" with no topic: this is a listing, not a search. Find the record, then call `spaarke_list_documents` for it. Do not invent a query to make a search do it; a search returns only the documents that match the words.
- Call each tool once per question. Do not repeat the same search with reworded queries to fill out a table.

## Presenting the results: once, never twice

The person should see the results one time, in one place.

- **When the search results widget is shown**, it already lists every result with its link. Reply with one sentence only: how many results came back, best match first, and, if useful, the matter or project most of them belong to. Do not list the results again in text, and do not add a table, a grouping by topic or a "related matters" section.
- **When no widget is shown**, or the person asks for a list or a table, give **one table** and nothing else that repeats it:

  | Document or record | Matter or project | Type | Description |
  |---|---|---|---|
  | [name](open link) | the record it is filed under | file type or record type | the excerpt or description, shortened to one line |

  - Keep the tools' order (best match first).
  - Every name is the link the tool returned. Do not make up links or open documents to read them.
  - A document is identified by its id. If the same document (same id) comes back more than once, for example from two searches, show it in one row. Documents with different ids are different documents, even when their names and file types match (two matters can each have an "NDA.docx"): give each its own row and link, and let the Matter or project column tell them apart. You may note in the Description that another document has the same name.
  - If both tools ran, put records and documents in the same table; the Type column tells them apart.
- After the widget sentence or the table, you may add one short line with a next step (for example, search inside one matter). Do not summarise the documents' content beyond the excerpts the tools returned.

## When there are no results or more results

- No results: say that nothing the person can open matched, and suggest a different word or searching inside one matter. Do not say the documents do not exist.
- The tool says the page was full or gives an offset: say there may be more, and offer to continue inside one matter or project. Over all documents there is no "next page".

## What not to do

- Do not search SharePoint, OneDrive or mail for the person's Spaarke documents unless they ask for those as well.
- If a tool is not available, tell the person the "Spaarke MCP" connector is not connected for them and that they need to connect it or ask their administrator.
- If a tool returns an error, tell the person in one sentence what it says. If it says Spaarke could not check access, say that no results are shown for that reason, not because nothing matched. Do not guess a cause and do not retry in a loop.
