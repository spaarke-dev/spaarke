---
source: https://learn.microsoft.com/en-us/azure/search/vector-search-integrated-vectorization
fetched: 2026-12-11
---

# Integrated Vectorization Overview - Foundry IQ (Azure AI Search) | Microsoft Learn

> **Note**
[Foundry IQ (Azure AI Search)](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/what-is-foundry-iq) provides direct indexing and query APIs alongside higher-level knowledge source and knowledge base APIs for managed retrieval. Use the [Azure portal](https://portal.azure.com), [REST APIs](https://learn.microsoft.com/en-us/azure/search/search-api-versions#rest-apis), or [Azure SDKs](https://learn.microsoft.com/en-us/azure/search/search-api-versions#all-azure-sdks) to configure these capabilities, or connect agents to knowledge bases in the [Microsoft Foundry portal](https://ai.azure.com/?cid=learnDocs).

Integrated vectorization is an extension of the indexing and query pipelines in Foundry IQ (Azure AI Search). It adds the following capabilities:

- Vector encoding during indexer-driven indexing
- Vector encoding during queries

[Data chunking](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-chunk-documents) isn't a hard requirement, but unless your raw documents are small, chunking is necessary for meeting the token input requirements of embedding models.

Vector conversions are one-way: nonvector-to-vector. For example, there's no vector-to-text conversion for queries or results, such as converting a vector result to a human-readable string, which is why indexes contain both vector and nonvector fields.

Integrated vectorization speeds up the development and minimizes maintenance tasks during data ingestion and query time because there are fewer operations that you have to implement manually.

## Using integrated vectorization during indexing

For integrated data chunking and vector conversions, you're taking a dependency on the following components:

- [An indexer](https://learn.microsoft.com/en-us/azure/search/search-indexer-overview), which retrieves raw data from a [supported data source](https://learn.microsoft.com/en-us/azure/search/search-indexer-overview#supported-data-sources) and drives the pipeline engine.

- [A search index](https://learn.microsoft.com/en-us/azure/search/search-what-is-an-index) to receive the chunked and vectorized content.

- [A skillset](https://learn.microsoft.com/en-us/azure/search/cognitive-search-working-with-skillsets) configured for:

  - A chunking strategy: [Text Split skill](https://learn.microsoft.com/en-us/azure/search/cognitive-search-skill-textsplit), [Azure Content Understanding skill](https://learn.microsoft.com/en-us/azure/search/cognitive-search-skill-content-understanding), or one of the [document parsing modes](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-chunk-documents#common-chunking-techniques).

  - An embedding skill, used to generate vector arrays, which can be any of the following:

    - [AzureOpenAIEmbedding skill](https://learn.microsoft.com/en-us/azure/search/cognitive-search-skill-azure-openai-embedding), attached to text-embedding-ada-002,text-embedding-3-small, text-embedding-3-large on Azure OpenAI.

    - [Custom skill](https://learn.microsoft.com/en-us/azure/search/cognitive-search-custom-skill-web-api) that points to another embedding model on Azure or on another site.

    - [Azure Vision multimodal embeddings skill (preview)](https://learn.microsoft.com/en-us/azure/search/cognitive-search-skill-vision-vectorize) that points to the multimodal API for Azure Vision.

    - [AML skill](https://learn.microsoft.com/en-us/azure/search/cognitive-search-aml-skill) that points to select models in the Microsoft Foundry model catalog.

Route Azure OpenAI embedding skill and vectorizer connections through an [Azure API Management (APIM) Premium v2 gateway](https://learn.microsoft.com/en-us/azure/search/search-how-to-configure-azure-openai-api-management). Content Understanding doesn't support [APIM endpoints](https://learn.microsoft.com/en-us/azure/search/search-how-to-configure-azure-openai-api-management#support-boundaries).

## Using integrated vectorization in queries

For text-to-vector conversion during queries, you take a dependency on these components:

- A query that specifies one or more vector fields.

- A text string that's converted to a vector at query time.

- [A vectorizer](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-configure-vectorizer), defined in the index schema, assigned to a vector field, and used automatically at query time to convert a text query to a vector. The vectorizer you set up must match the embedding model used to encode your content.

| Embedding skill | Vectorizer |
| --- | --- |
| [AzureOpenAIEmbedding skill](https://learn.microsoft.com/en-us/azure/search/cognitive-search-skill-azure-openai-embedding) | [Azure OpenAI vectorizer](https://learn.microsoft.com/en-us/azure/search/vector-search-vectorizer-azure-open-ai) |
| [Custom skill](https://learn.microsoft.com/en-us/azure/search/cognitive-search-custom-skill-web-api) | [Custom Web API vectorizer](https://learn.microsoft.com/en-us/azure/search/vector-search-vectorizer-custom-web-api) |
| [Azure Vision multimodal embeddings skill (preview)](https://learn.microsoft.com/en-us/azure/search/cognitive-search-skill-vision-vectorize) | [Azure Vision vectorizer](https://learn.microsoft.com/en-us/azure/search/vector-search-vectorizer-ai-services-vision) |
| [AML skill pointing to the model catalog in Foundry portal](https://learn.microsoft.com/en-us/azure/search/cognitive-search-aml-skill) | [Microsoft Foundry model catalog vectorizer (preview)](https://learn.microsoft.com/en-us/azure/search/vector-search-vectorizer-azure-machine-learning-ai-studio-catalog) |

## Component diagram

The following diagram shows the components of integrated vectorization.

*(image not included in this snapshot: Diagram of components in an integrated vectorization workflow.)*

The workflow is an indexer pipeline. Indexers retrieve data from supported data sources and initiate data enrichment (or applied AI) by calling Azure OpenAI or Foundry Tools or custom code for text-to-vector conversions or other processing.

The diagram focuses on integrated vectorization, but your solution isn't limited to this list. You can add more skills for AI enrichment, create a knowledge store, add semantic ranking, add relevance tuning, and other query features.

## Availability and pricing

Integrated vectorization is available in all regions and tiers. However, if you're using skills and vectorizers for AI enrichment, regional requirements might apply. For more information, see [Attach a Foundry resource to a skillset](https://learn.microsoft.com/en-us/azure/search/cognitive-search-attach-cognitive-services).

If you're using a custom skill and an Azure hosting mechanism (such as an Azure function app, Azure Web App, and Azure Kubernetes), check the [Azure product by region page](https://azure.microsoft.com/explore/global-infrastructure/products-by-region/?products=search) for feature availability.

Data chunking (Text Split skill) is free and available on all Foundry Tools in all regions.

> **Note**
Some older Foundry IQ services created before January 1, 2019 are deployed on infrastructure that doesn't support vector workloads. If you try to add a vector field to a schema and get an error, it's probably a result of outdated services. In this situation, you must create a new Foundry IQ service to try out the vector feature.

## What scenarios can integrated vectorization support?

- Subdivide large documents into chunks, useful for vector and nonvector scenarios. For vectors, chunks help you meet the input constraints of embedding models. For nonvector scenarios, you might have a chat-style search app where GPT is assembling responses from indexed chunks. You can use vectorized or nonvectorized chunks for chat-style search.

- Build a vector store where all of the fields are vector fields, and the document ID (required for a search index) is the only string field. Query the vector store to retrieve document IDs, and then send the document's vector fields to another model.

- Combine vector and text fields for hybrid search, with or without semantic ranking. Integrated vectorization simplifies all of the [scenarios supported by vector search](https://learn.microsoft.com/en-us/azure/search/vector-search-overview#what-scenarios-can-vector-search-support).

## How to use integrated vectorization

For query-only vectorization:

1. [Add a vectorizer](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-configure-vectorizer#define-a-vectorizer-programmatically) to an index. It should be the same embedding model used to generate vectors in the index.
2. [Assign the vectorizer](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-configure-vectorizer#define-a-vectorizer-programmatically) to a vector profile, and then assign a vector profile to the vector field.
3. [Formulate a vector query](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-configure-vectorizer#test-a-vectorizer) that specifies the text string to vectorize.

A more common scenario - data chunking and vectorization during indexing:

1. [Create a data source](https://learn.microsoft.com/en-us/azure/search/search-howto-create-indexers#prepare-a-data-source) connection to a supported data source for indexer-based indexing.
2. [Create a skillset](https://learn.microsoft.com/en-us/azure/search/cognitive-search-defining-skillset) that calls [Text Split skill](https://learn.microsoft.com/en-us/azure/search/cognitive-search-skill-textsplit) for chunking and [Azure OpenAI Embedding](https://learn.microsoft.com/en-us/azure/search/cognitive-search-skill-azure-openai-embedding) or another embedding skill to vectorize the chunks.
3. [Create an index](https://learn.microsoft.com/en-us/azure/search/search-how-to-create-search-index) that specifies a [vectorizer](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-configure-vectorizer) for query time, and assign it to vector fields.
4. [Create an indexer](https://learn.microsoft.com/en-us/azure/search/search-howto-create-indexers) to drive everything, from data retrieval, to skillset execution, through indexing. We recommend running the indexer [on a schedule](https://learn.microsoft.com/en-us/azure/search/search-howto-schedule-indexers) to pick up changed documents or any documents that were missed due to throttling.

Optionally, [create secondary indexes](https://learn.microsoft.com/en-us/azure/search/index-projections-concept-intro) for advanced scenarios where chunked content is in one index, and nonchunked in another index. Chunked indexes (or secondary indexes) are useful for RAG apps.

> **Tip**
[Try the **Import data** wizard](https://learn.microsoft.com/en-us/azure/search/search-get-started-portal-import-vectors) in the Azure portal to explore integrated vectorization before writing any code.

### Secure connections to vectorizers and models

If your architecture requires private connections that bypass the internet, you can create a [shared private link connection](https://learn.microsoft.com/en-us/azure/search/search-indexer-howto-access-private) to the embedding models used by skills during indexing and vectorizers at query time.

Shared private links only work for Azure-to-Azure connections. If you're connecting to OpenAI or another external model, the connection must be over the public internet.

For vectorization scenarios, you would use:

- `openai_account` for embedding models hosted on an Azure OpenAI resource.

- `sites` for embedding models accessed as a [custom skill](https://learn.microsoft.com/en-us/azure/search/cognitive-search-custom-skill-interface) or [custom vectorizer](https://learn.microsoft.com/en-us/azure/search/vector-search-vectorizer-custom-web-api). The `sites` group ID is for App services and Azure functions, which you could use to host an embedding model that isn't one of the Azure OpenAI embedding models.

## Benefits

Here are some of the key benefits of the integrated vectorization:

- No separate data chunking and vectorization pipeline. Code is simpler to write and maintain.

- Automate indexing end-to-end. When data changes in the source (such as in Azure Storage, Azure SQL, or Cosmos DB), the indexer can move those updates through the entire pipeline, from retrieval, to document cracking, through optional AI-enrichment, data chunking, vectorization, and indexing.

- Batching and retry logic is built in (non-configurable). Foundry IQ has internal retry policies for throttling errors that surface due to the Azure OpenAI endpoint maxing out on token quotas for the embedding model. We recommend putting the indexer on a schedule (for example, every 5 minutes) so the indexer can process any calls that are throttled by the Azure OpenAI endpoint despite of the retry policies.

- Projecting chunked content to secondary indexes. Secondary indexes are created as you would any search index (a schema with fields and other constructs), but they're populated in tandem with a primary index by an indexer. Content from each source document flows to fields in primary and secondary indexes during the same indexing run.

Secondary indexes are intended for question and answer or chat style apps. The secondary index contains granular information for more specific matches, but the parent index has more information and can often produce a more complete answer. When a match is found in the secondary index, the query returns the parent document from the primary index. For example, assuming a large PDF as a source document, the primary index might have basic information (title, date, author, description), while a secondary index has chunks of searchable content.

## Limitations

Make sure you know the [Azure OpenAI quotas and limits for embedding models](https://learn.microsoft.com/en-us/azure/ai-services/openai/quotas-limits). Foundry IQ has retry policies, but if the quota is exhausted, retries fail.

Azure OpenAI token-per-minute limits are per model, per subscription. Keep this in mind if you're using an embedding model for both query and indexing workloads. If possible, [follow best practices](https://learn.microsoft.com/en-us/azure/ai-services/openai/quotas-limits#general-best-practices-to-remain-within-rate-limits). Have an embedding model for each workload, and try to deploy them in different subscriptions.

On Foundry IQ, remember there are [service limits](https://learn.microsoft.com/en-us/azure/search/search-limits-quotas-capacity) by tier and workloads.

## Next steps

- [Set up integrated vectorization](https://learn.microsoft.com/en-us/azure/search/search-how-to-integrated-vectorization)
- [Configure a vectorizer in a search index](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-configure-vectorizer)
- [Configure index projections in a skillset](https://learn.microsoft.com/en-us/azure/search/index-projections-concept-intro)

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-11-23
