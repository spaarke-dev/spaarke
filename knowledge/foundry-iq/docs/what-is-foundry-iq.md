---
source: https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/what-is-foundry-iq
canonical_source: https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/what-is-foundry-iq
fetched: 2026-12-11
ms_date: 2026-11-04
note: |
  Directive URL was https://learn.microsoft.com/en-us/azure/ai-foundry/concepts/knowledge
  which 404s on 2026-05-14. The concept doc was relocated under /agents/concepts/
  during the ai-foundry → foundry URL rebrand.
---

# What is Foundry IQ? - Microsoft Foundry | Microsoft Learn

Azure AI Search is now Foundry IQ. This article explains how agents use its higher-level knowledge retrieval APIs through knowledge bases, knowledge sources, and agentic retrieval. For the full range of service capabilities, see the [service overview](https://learn.microsoft.com/en-us/azure/search/search-what-is-azure-search).

> **Note**
Some Foundry IQ features are now generally available, while others remain in preview. Availability depends on the Search Service REST API version you use. The *portal experience for agentic retrieval* (preview) in the Microsoft Foundry portal and Azure portal provides access to all agentic retrieval features.

For migration guidance, including a breakdown of what's generally available and what remains in preview, see [Migrate agentic retrieval code to the latest version](https://learn.microsoft.com/en-us/azure/search/agentic-retrieval-how-to-migrate).

Agents need context from scattered enterprise content to accurately answer questions. The Foundry model powering an agent has a knowledge cutoff and can't access your proprietary data on its own. With Foundry IQ, you can create a configurable, multi-source *knowledge base* that provides agents with permission-aware responses based on your organization's data.

A knowledge base consists of *knowledge sources* (connections to internal and external data stores) and parameters that control retrieval behavior. Multiple agents can share the same knowledge base. When an agent queries the knowledge base, Foundry IQ uses *agentic retrieval* to process the query, retrieve relevant information, enforce user permissions, and return grounded answers with citations.

## Capabilities

- Connect one knowledge base to multiple agents. Supported knowledge sources include internal data stores (such as Azure Blob Storage, SharePoint, and OneLake) and public web data.

- Automate document chunking, vector embedding generation, and metadata extraction for indexed knowledge sources. Schedule recurring indexer runs for incremental data refresh.

- Issue keyword, vector, or hybrid queries across indexed and remote knowledge sources.

- Use agentic retrieval with a large language model (LLM) to plan queries, select sources, run parallel searches, and aggregate results.

- Return extractive data with citations so agents can reason over raw content and trace answers to source documents.

- Synchronize access control lists (ACLs) for supported sources and honor Microsoft Purview sensitivity labels. Enforce permissions at query time so agents return only authorized content.

- Run queries under the caller's Microsoft Entra identity for end-to-end permission enforcement.

- Connect your Foundry IQ knowledge base to a Microsoft Copilot Studio agent.

## Network security

Foundry IQ has separate inbound and outbound network boundaries. A private connection from an agent to Foundry IQ doesn't automatically protect Search connections to sources, embedding models, query-planning models, remote knowledge sources, or asset storage. Managed identity and RBAC control access, not network isolation.

Review [Network security for agentic retrieval](https://learn.microsoft.com/en-us/azure/search/agentic-retrieval-network-security) to choose supported paths for your Search tier and each dependency. For a specific deployment, follow the [private agentic retrieval tutorial](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/foundry-iq-tutorial-private-overview), including its documented trusted-service requirements.

## Components

Agents and applications send retrieval requests to a knowledge base, which references one or more knowledge sources. These sources connect retrieval to indexed or remote content. Agentic retrieval orchestrates the query-time work across the selected sources. Ingestion prepares indexed content separately.

| Component | Description |
| --- | --- |
| [Knowledge base](https://learn.microsoft.com/en-us/azure/search/agentic-retrieval-how-to-create-knowledge-base) | Top-level resource that orchestrates agentic retrieval. Defines which knowledge sources to query and parameters that control retrieval behavior, including the retrieval reasoning effort (minimal, low, or medium) for LLM processing. |
| [Knowledge sources](https://learn.microsoft.com/en-us/azure/search/agentic-knowledge-source-overview) | Connections to indexed or remote content. A knowledge base references one or more knowledge sources. |
| [Agentic retrieval](https://learn.microsoft.com/en-us/azure/search/agentic-retrieval-overview) | Multi-query pipeline that decomposes complex questions into subqueries, executes them in parallel, semantically reranks results, and returns unified responses. Uses an optional LLM from Azure OpenAI in Foundry Models for query planning. |

Foundry Agent Service, Microsoft Agent Framework, and custom applications can call the knowledge base REST API or supported Azure AI Search SDK client libraries.

## Workflow

You can set up Foundry IQ through a portal or programmatically. The following steps outline the typical workflow for both approaches.

-  [Portal](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/what-is-foundry-iq#tabpanel_1_portal)
-  [Programmatic](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/what-is-foundry-iq#tabpanel_1_programmatic)

1. Sign in to [Microsoft Foundry](https://ai.azure.com/?cid=learnDocs). Make sure the **New Foundry** toggle is on. These steps refer to **Foundry (new)**.

*(image not included in this snapshot: )*

2. Create a project or select an existing project.

3. From the top menu, select **Build**.

4. On the **Knowledge** tab:

  1. Create or connect to an existing search service that supports agentic retrieval.
  2. Create a knowledge base by adding one knowledge source at a time.
  3. Configure knowledge base properties for retrieval behavior.

5. On the **Agents** tab:

  1. Create or select an existing agent.
  2. Connect to your knowledge base.
  3. Use the playground to send messages and refine your agent.

> **Note**
- The playground provides a simplified workflow for proof-of-concept testing. When you move to code, configure managed identities and permissions to meet your organization's security requirements.

- You can use the [Azure portal](https://learn.microsoft.com/en-us/azure/search/get-started-portal-agentic-retrieval) to create knowledge bases and knowledge sources, but agent configuration and integration must be done in the Microsoft Foundry portal or programmatically.

## Relationship to Fabric IQ and Work IQ

Microsoft provides three IQ workloads that give agents access to different aspects of your organization:

- [Fabric IQ](https://learn.microsoft.com/en-us/fabric/iq/overview) is a semantic intelligence layer for Microsoft Fabric. It models business data (ontologies, semantic models, graphs, and data agents) so agents can reason over analytics in OneLake and Power BI.

- [Work IQ](https://learn.microsoft.com/en-us/microsoft-365-copilot/extensibility/workiq-overview) is a contextual intelligence layer for Microsoft 365. It captures collaboration signals from documents, meetings, chats, and workflows, providing agents with insight into how your organization operates.

- [Foundry IQ](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/what-is-foundry-iq#capabilities) provides knowledge retrieval APIs that connect structured and unstructured data across Azure, SharePoint, OneLake, and the web so agents can access permission-aware knowledge.

Each IQ workload is standalone, but you can use them together to provide comprehensive organizational context for agents.

## Get started

- [Watch this session](https://www.youtube.com/watch?v=slDdNIQCJBQ) for an introduction to Foundry IQ, and then [watch this video](https://www.youtube.com/watch?v=uDVkcZwB0EU) for a deep dive.

- For minimum costs and proof-of-concept testing, start with the Microsoft Foundry portal. You can use the free tier for Foundry IQ and a free allocation of tokens for agentic retrieval. [Watch this video](https://www.youtube.com/watch?v=bHL1jbWjJUc) for a quick demonstration of the portal.

- For step-by-step integration guidance, learn how to [connect a Foundry IQ knowledge base to Foundry Agent Service](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/foundry-iq-connect).

- Review application code in the [Azure OpenAI demo](https://learn.microsoft.com/en-us/samples/azure-samples/azure-search-openai-demo/azure-search-openai-demo/), which uses agentic retrieval.

## Connect your Foundry IQ knowledge base to a Microsoft Copilot Studio agent

After you create a Foundry IQ knowledge base, you can connect it to an agent in Microsoft Copilot Studio. The agent retrieves grounded answers with source citations from your enterprise content, while you manage the knowledge base centrally in Foundry.

> **Note**
Foundry IQ connections are supported only for agents built with the GitHub Copilot harness. Each Copilot agent supports one Foundry IQ connection.

### Capabilities and security

- **Connection authentication:** The maker's connection authenticates Microsoft Copilot Studio to the Foundry IQ resource. Supported methods are API key, client certificate, service principal, and Microsoft Entra ID Integrated authentication.
- **End-user authorization:** Regardless of the connection authentication method, the end user's identity is passed to Foundry IQ with each request. For knowledge sources that support end-user tokens, such as SharePoint and Fabric, Foundry IQ uses that identity to return only content the user has access to. For more information, see [document-level permissions](https://learn.microsoft.com/en-us/azure/search/search-document-level-access-overview).
- **Private networking:** To keep traffic private, configure [Azure Private Link](https://learn.microsoft.com/en-us/azure/private-link/private-link-overview) for the search service and [Power Platform virtual network support](https://learn.microsoft.com/en-us/power-platform/admin/vnet-support-overview) for the Copilot Studio environment.

For more information, see [Connect to Foundry IQ from an agent (GitHub Copilot)](https://learn.microsoft.com/en-us/microsoft-copilot-studio/agents-experience/foundry-iq-connect).

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-11-17
