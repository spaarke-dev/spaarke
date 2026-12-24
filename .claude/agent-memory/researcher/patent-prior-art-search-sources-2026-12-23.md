---
name: patent-prior-art-search-sources-2026-12-23
description: Patent prior-art search options (Google Patents, BigQuery, MCP, USPTO ODP, EPO OPS, Lens, SerpApi) and Bing v7 replacement; verified 2026-12-23
metadata:
  type: reference
---

**Question (2026-12-23):** best way for the .NET BFF to search prior art; owner asked about Google Patents by API or MCP.

**Findings:**
- No official Google Patents search API found. robots.txt on patents.google.com allows only /, /advanced, /patent/, /sitemap/; Google ToS (2026-07-30) bars automated access against robots.
- REC: query BigQuery `patents-public-data` directly (.NET client + workload identity via `ProgrammaticExternalAccountCredential`), on a derived copy in our own project; public `publications` is unpartitioned (~1,437 GiB for all text columns, third-party dry run). `embedding_v1` model is unpublished, so no free-text query embedding.
- BigQuery remote MCP is GA (2026-04-20) but adds nothing server-side (3 min, 3000 rows, LLM-written SQL).
- Complement: USPTO ODP (ID.me-bound key, one request at a time; PatentsView search API paused since 2026-03-20) and EPO OPS (free to 4 GB/week, may be embedded in products).
- Bing v7 retired 2025-08-11; `WebSearchHandler` still calls it. Successor: Web IQ (`api.microsoft.ai/v3`, $7/1k; logs queries; Zero Query Logging on request; Microsoft DPA excluded).

**Sources:** docs.cloud.google.com/bigquery/docs/{use-bigquery-mcp,release-notes}; policies.google.com/terms; github.com/google/patents-public-data (archived); epo.org OPS terms; data.uspto.gov (WAF blocks fetch; search snippets only); learn.microsoft.com/web-iq/resources/faq.

**Open:** current dataset last-modified date/size (needs BigQuery console); ODP and OPS use of one key for a multi-customer SaaS; OPS paid price.
