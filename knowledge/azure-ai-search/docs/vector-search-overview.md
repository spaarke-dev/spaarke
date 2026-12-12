---
source: https://learn.microsoft.com/en-us/azure/search/vector-search-overview
fetched: 2026-12-11
---

# Vector Search Overview - Foundry IQ (Azure AI Search) | Microsoft Learn

> **Note**
[Foundry IQ (Azure AI Search)](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/what-is-foundry-iq) provides direct indexing and query APIs alongside higher-level knowledge source and knowledge base APIs for managed retrieval. Use the [Azure portal](https://portal.azure.com), [REST APIs](https://learn.microsoft.com/en-us/azure/search/search-api-versions#rest-apis), or [Azure SDKs](https://learn.microsoft.com/en-us/azure/search/search-api-versions#all-azure-sdks) to configure these capabilities, or connect agents to knowledge bases in the [Microsoft Foundry portal](https://ai.azure.com/?cid=learnDocs).

Vector search is an information retrieval approach that supports indexing and querying over numeric representations of content. Because the content is numeric rather than plain text, matching is based on vectors that are most similar to the query vector. This approach enables matching across:

- Semantic or conceptual likeness. For example, "dog" and "canine" are conceptually similar but linguistically distinct.
- Multilingual content, such as "dog" in English and "hund" in German.
- Multiple content types, such as "dog" in plain text and an image of a dog.

This article provides an overview of vector search in Foundry IQ (Azure AI Search), including supported scenarios, availability, and integration with other Azure services.

> **Tip**
Want to get started right away? Follow these steps:

1. [Provide embeddings](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-generate-embeddings) for your index or [generate embeddings](https://learn.microsoft.com/en-us/azure/search/vector-search-integrated-vectorization) in an indexer pipeline.
2. [Create a vector index](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-create-index).
3. [Run vector queries](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-query).

## What scenarios can vector search support?

Vector search supports the following scenarios:

- **Similarity search**. Encode text using embedding models or open-source models, such as OpenAI embeddings or SBERT, respectively. You then retrieve documents using queries that are also encoded as vectors.

- **[Hybrid search](https://learn.microsoft.com/en-us/azure/search/hybrid-search-overview)**. Foundry IQ defines hybrid search as the execution of vector search and [keyword search](https://learn.microsoft.com/en-us/azure/search/search-lucene-query-architecture) in the same request. Vector support is implemented at the field level. If an index contains vector and nonvector fields, you can write a query that targets both. The queries execute in parallel, and the results are merged into a single response and ranked accordingly.

- **[Multimodal search](https://learn.microsoft.com/en-us/azure/search/multimodal-search-overview)**. Encode text and images using multimodal embeddings, such as [OpenAI CLIP](https://github.com/openai/CLIP) or [GPT-4 Turbo with Vision](https://learn.microsoft.com/en-us/azure/ai-services/openai/whats-new#gpt-4-turbo-with-vision-now-available) in Azure OpenAI, and then query an embedding space composed of vectors from both content types.

- **Multilingual search**. Foundry IQ is designed for extensibility. If you have embedding models and chat models trained in multiple languages, you can call them through custom or built-in skills on the indexing side or vectorizers on the query side. For more control over text translation, use the [multi-language capabilities](https://learn.microsoft.com/en-us/azure/search/search-language-support) supported by Foundry IQ for nonvector content in hybrid search scenarios.

- **Filtered vector search**. A query request can include a vector query and a [filter expression](https://learn.microsoft.com/en-us/azure/search/search-filters). Filters apply to text and numeric fields. They're useful for metadata filters and for including or excluding search results based on filter criteria. Although a vector field isn't filterable, you can set up a filterable text or numeric field. The search engine can process the filter before or after executing the vector query.

- **Vector database**. Foundry IQ stores the data that you query over. Use it as a [pure vector index](https://learn.microsoft.com/en-us/azure/search/vector-store) when you need long-term memory or a knowledge base, grounding data for the [retrieval-augmented generation (RAG)](https://learn.microsoft.com/en-us/azure/search/retrieval-augmented-generation-overview) architecture, or an app that uses vectors.

## How does vector search work?

Foundry IQ supports indexing, storing, and querying vector embeddings from a search index. The following diagram shows the indexing and query workflows for vector search.

*(image not included in this snapshot: Architecture of vector search workflow.)*

On the indexing side, Foundry IQ uses a [nearest neighbors algorithm](https://learn.microsoft.com/en-us/azure/search/vector-search-ranking) to place similar vectors close together in an index. Internally, it creates [vector indexes](https://learn.microsoft.com/en-us/azure/search/vector-store) for each vector field.

How you get embeddings from your source content into Foundry IQ depends on your processing approach:

- For internal processing, Foundry IQ offers [integrated data chunking and vectorization](https://learn.microsoft.com/en-us/azure/search/vector-search-integrated-vectorization) in an indexer pipeline. You provide the necessary resources, such as endpoints and connection information for Azure OpenAI. Foundry IQ then makes the calls and handles the transitions. This approach requires an indexer, a supported data source, and a skillset that drives chunking and embedding.

- For external processing, you can [generate embeddings](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-generate-embeddings) outside of Foundry IQ and push the prevectorized content directly into [vector fields](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-create-index) in your search index.

On the query side, your client app collects user input, typically through a prompt. You can add an encoding step to vectorize the input and then send the vector query to your Foundry IQ index for similarity search. As with indexing, you can use [integrated vectorization](https://learn.microsoft.com/en-us/azure/search/vector-search-integrated-vectorization) to encode the query. For either approach, Foundry IQ returns documents with the requested `k` nearest neighbors (kNN) in the results.

Foundry IQ supports [hybrid scenarios](https://learn.microsoft.com/en-us/azure/search/hybrid-search-overview) that run vector and keyword search in parallel and return a unified result set, which often provides better results than vector or keyword search alone. For hybrid search, both vector and nonvector content are ingested into the same index for queries that run simultaneously.

## Availability and pricing

Vector search is available in [all regions](https://learn.microsoft.com/en-us/azure/search/search-region-support) and on [all tiers](https://learn.microsoft.com/en-us/azure/search/search-sku-tier) at no extra charge. However, generating embeddings or using AI enrichment for vectorization might incur charges from the model provider.

For portal and programmatic access to vector search, you can use:

- The [**Import data** wizard](https://learn.microsoft.com/en-us/azure/search/search-get-started-portal-import-vectors) in the Azure portal.
- The [Search Service REST APIs](https://learn.microsoft.com/en-us/rest/api/searchservice).
- The Azure SDKs for [.NET](https://www.nuget.org/packages/Azure.Search.Documents), [Python](https://pypi.org/project/azure-search-documents), and [JavaScript](https://www.npmjs.com/package/@azure/search-documents).
- [Other Azure offerings](https://learn.microsoft.com/en-us/azure/search/vector-search-overview#azure-integration-and-related-services), such as Microsoft Foundry.

> **Note**
- Some Foundry IQ services created before January 1, 2019 don't support vector workloads. If you try to add a vector field to a schema and get an error, it's a result of outdated services. In this situation, you must create a new Foundry IQ service to try out the vector feature.

- Foundry IQ services created after April 3, 2024 offer [higher quotas for vector indexes](https://learn.microsoft.com/en-us/azure/search/vector-search-index-size). If you have an older service, you might be able to [upgrade your service](https://learn.microsoft.com/en-us/azure/search/search-how-to-upgrade) for higher vector quotas.

## Azure integration and related services

Foundry IQ is deeply integrated across the Azure AI platform. The following table lists products that are useful in vector workloads.

| Product | Integration |
| --- | --- |
| Azure OpenAI | Azure OpenAI provides embedding models and chat models. Demos and samples target the [text-embedding-ada-002](https://learn.microsoft.com/en-us/azure/ai-services/openai/concepts/models#embeddings-models) model. We recommend Azure OpenAI for generating embeddings for text. |
| Foundry Tools | [Image Retrieval Vectorize Image API](https://learn.microsoft.com/en-us/azure/ai-services/computer-vision/how-to/image-retrieval#call-the-vectorize-image-api) supports vectorization of image content. We recommend this API for generating embeddings for images. |
| Foundry Agent Service | In Foundry IQ, you can create an *indexed [knowledge source](https://learn.microsoft.com/en-us/azure/search/agentic-knowledge-source-overview)* that points to a search index containing vector fields and a vectorizer. You can then parent the knowledge source to a *[knowledge base](https://learn.microsoft.com/en-us/azure/search/agentic-retrieval-how-to-create-knowledge-base)* and [connect the knowledge base to Foundry Agent Service](https://learn.microsoft.com/en-us/azure/ai-foundry/agents/how-to/foundry-iq-connect), providing your agents with vector search results for enhanced knowledge retrieval. |
| Azure data platforms: Azure Blob Storage, Azure Cosmos DB, Azure SQL, Microsoft OneLake | You can use [indexers](https://learn.microsoft.com/en-us/azure/search/search-indexer-overview) to automate data ingestion, and then use [integrated vectorization](https://learn.microsoft.com/en-us/azure/search/vector-search-integrated-vectorization) to generate embeddings. Foundry IQ can automatically index vector data from [Azure blob indexers](https://learn.microsoft.com/en-us/azure/search/search-how-to-index-azure-blob-storage), [Azure Cosmos DB for NoSQL indexers](https://learn.microsoft.com/en-us/azure/search/search-how-to-index-cosmosdb-sql), [Azure Data Lake Storage Gen2](https://learn.microsoft.com/en-us/azure/search/search-how-to-index-azure-data-lake-storage), [Azure Table Storage](https://learn.microsoft.com/en-us/azure/search/search-how-to-index-azure-tables), and [Microsoft OneLake](https://learn.microsoft.com/en-us/azure/search/search-how-to-index-onelake-files). For more information, see [Add vector fields to a search index](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-create-index). |

Foundry IQ is also commonly used in open-source frameworks like [LangChain](https://js.langchain.com/docs/integrations/vectorstores/azure_aisearch).

## Related content

- [Quickstart: Vector search](https://learn.microsoft.com/en-us/azure/search/search-get-started-vector)
- [Create a vector index in Foundry IQ](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-create-index)
- [Create a vector query in Foundry IQ](https://learn.microsoft.com/en-us/azure/search/vector-search-how-to-query)
- [azure-vector-search-samples](https://github.com/Azure-Samples/azure-vector-search-samples)
- [Foundry IQ and LangChain: A seamless integration for enhanced vector search capabilities](https://techcommunity.microsoft.com/blog/azure-ai-foundry-blog/azure-cognitive-search-and-langchain-a-seamless-integration-for-enhanced-vector-/3901448)

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-11-17
