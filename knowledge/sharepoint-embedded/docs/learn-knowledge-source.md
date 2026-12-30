---
source: https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/sharepoint-embedded-knowledge-source
fetched: 2026-12-11
---

# Set up SharePoint Embedded as a Foundry knowledge source | Microsoft Learn

**Applies to:** Developer

Use Microsoft Foundry Agent Service with a SharePoint knowledge source when your app needs a grounded agent experience over files stored in SharePoint Embedded containers. Content stays in the customer's Microsoft 365 tenant, so Microsoft Purview compliance applies and you don't copy content into an external vector database. For the decision context, see [Ground AI without an external vector database](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/ground-ai-without-a-vector-db).

For SharePoint Embedded container types, the knowledge source grounds answers through the generally available [Microsoft 365 Copilot Retrieval API](https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/api/ai-services/retrieval/copilotroot-retrieval). Foundry runs the retrieval calls as part of the agent, so the same prerequisites, indexing behavior, and billing apply. The `sharePointEmbedded` data source that Foundry uses is in preview. To run your own grounding step instead, call the Retrieval API directly, as described in [Use the Retrieval API](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/agent-experiences#use-the-retrieval-api).

> **Note**
SharePoint knowledge sources for SharePoint Embedded are in preview.

## Prerequisites

Before you start, verify that you have:

- A SharePoint Embedded app with at least one container.
- The container type ID for the SharePoint Embedded app.
- A Microsoft Foundry Agent Service project.
- Pay-as-you-go billing configured for the container type.
- At least one user in the tenant with a Microsoft 365 Copilot license, so the semantic index initializes. For more information, see [Semantic index for Microsoft 365 Copilot](https://learn.microsoft.com/en-us/microsoftsearch/semantic-index-for-copilot).
- Permission to update the container type registration in each consuming tenant where the agent must access content.

Users who query the agent don't each need a Microsoft 365 Copilot license. Usage bills on the Copilot Studio message meter, and charges follow the billing model configured for the container type. For more information, see [Billing meters](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/reference/billing-meters).

## Configure the SharePoint knowledge source

Configure the Foundry SharePoint knowledge source with `remoteSharePointParameters.containerTypeId` set to your SharePoint Embedded container type ID.

For source-specific configuration details, see [SharePoint knowledge source properties](https://learn.microsoft.com/en-us/azure/search/agentic-knowledge-source-how-to-sharepoint-remote#source-specific-properties).

## Grant Foundry access to the container type

Grant Microsoft Foundry read access to your container type in each consuming tenant. The Foundry application ID is `880da380-985e-4198-81b9-e05b1cc53158`.

The container type's owning application must call the registration API in the consuming tenant.

```
PUT /storage/fileStorage/containerTypeRegistrations/{fileStorageContainerTypeId}/applicationPermissionGrants/880da380-985e-4198-81b9-e05b1cc53158
Content-Type: application/json

```

```
{
  "delegatedPermissions": ["readContent"],
  "applicationPermissions": ["none"]
}

```

Replace `{fileStorageContainerTypeId}` with your container type ID.

You can also grant this permission during initial container type registration by using the [Create container type registration](https://learn.microsoft.com/en-us/graph/api/filestorage-post-containertyperegistrations) endpoint.

## Validate retrieval

1. Upload supported files to a SharePoint Embedded container.
2. Wait for indexing to complete.
3. Sign in as a user who has access to the container content.
4. Ask the agent a question that the uploaded files can answer.
5. Confirm that the answer is grounded in the expected SharePoint Embedded content.

If the answer omits expected files, check:

- Container type registration in the consuming tenant.
- Foundry application permission grants.
- Semantic index initialization in the tenant.
- User access to the container and files.
- Supported file formats.
- Content discoverability settings.
- Indexing delay.

## Next steps

- [Use the Retrieval API](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/agent-experiences#use-the-retrieval-api)
- [Add Microsoft 365 Copilot and agent experiences](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/agent-experiences)
- [Register application permissions](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/register-application-permissions)

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-08-24
