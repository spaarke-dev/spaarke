# Prior-art search: integration recommendation (2026-12-23)

> Input for the patents project (`specialist-legal-agents-patents-r3`, not started). Research on public documentation; nothing was tested and no account was opened. Sources are listed at the end.

## Answer
- **No official Google Patents search API or MCP server was found.** Google's terms and robots rules bar automated searching of patents.google.com. SerpApi, SearchApi and most community MCP servers scrape it, so they are not suitable for client work.
- **Use Google's official patent data in BigQuery, called directly from the server** behind one prior-art facade.
- **Add the USPTO Open Data Portal** for US application status and recent filings, and **EPO Open Patent Services** for non-US legal status.

## Why a direct API and not MCP
Google has an official BigQuery MCP server, but it is for a model that writes its own queries: it can also write data, and it has row and time limits. Our search is a fixed workflow step with approved terms, so our code should build the query.

## First version
1. An AI step turns the disclosure into patent classes and keywords. **The attorney edits and approves them.**
2. The server queries **our own filtered copy** of the data (chosen countries, classes and years), refreshed quarterly.
3. Close hits are expanded with Google's "similar patents" data.
4. An AI step compares each result with the disclosure and cites the publication number and passage.
5. The run keeps the approved terms, the source, the data date and the results.

Later: our own embeddings for search by meaning. Google's embeddings come from an unpublished model, so our text probably cannot be matched against them (inference).

## Limits to state to attorneys
- Full claims and descriptions are US only; other countries have bibliographic data.
- The refresh is listed as quarterly, and the documentation repository is archived. **Check how current the data is before committing.**
- Unpublished applications (roughly the last 18 months) are not searchable in any public source.
- This is research support, not a clearance or patentability opinion.

## Cost
On-demand price $6.25 per TiB scanned, first TiB each month free. One search of the public tables costs about $2.30 without descriptions and about $9 with them (from a third party's dry run, not measured by us). A filtered copy cuts the cost per search; each refresh costs roughly $9 or more, plus storage. Every query sets a maximum scan size.

## Confidentiality
- Queries run in Spaarke's own Google Cloud project. Google keeps the query text in job history for 180 days, and its data-access audit logs cannot be turned off. Access to that project must be restricted.
- Google's terms say it processes customer data on instruction and does not train AI on it without permission.
- Never send invention text to a general web search service.

## What the owner must set up (when the patents project starts)
- A Google Cloud project with billing, a budget and query limits; terms accepted.
- Keyless sign-in from Azure to Google (workload identity federation). It needs an ADR-028 review and is untested on App Service.
- A USPTO account with an API key, and a decision on whose account it is. Identity verification is required; use of one key for several customers is unconfirmed.
- EPO registration.
- Counsel's review of client confidentiality and of using the USPTO and EPO data in a commercial service.

## Sources (read 2026-12-23)
- Google terms and robots rules: https://policies.google.com/terms , https://patents.google.com/robots.txt
- BigQuery pricing: https://cloud.google.com/bigquery/pricing · job history: https://docs.cloud.google.com/bigquery/docs/information-schema-jobs · audit logs: https://docs.cloud.google.com/logging/docs/audit/configure-data-access
- Patent datasets: https://github.com/google/patents-public-data
- BigQuery MCP server: https://docs.cloud.google.com/bigquery/docs/use-bigquery-mcp
- Scan sizes (third party): https://github.com/RobThePCGuy/Claude-Patent-Creator/issues/87
- Google data terms: https://cloud.google.com/terms/data-processing-addendum , https://cloud.google.com/terms/service-terms
- Keyless sign-in: https://docs.cloud.google.com/iam/docs/workload-identity-federation-with-other-clouds
- USPTO Open Data Portal: https://data.uspto.gov/support/faq (read through search excerpts only)
- EPO terms: https://www.epo.org/en/service-support/ordering/ops-terms-and-conditions
- SerpApi: https://serpapi.com/legal · SearchApi: https://www.searchapi.io/docs/google-patents
