---
source: https://learn.microsoft.com/en-us/power-apps/maker/data-platform/data-platform-intelligence
fetched: 2026-12-11
ms_date_on_page: 2026-12-07
note: |
  Reached via redirect from https://aka.ms/DVinWorkIQLearnMore (linked from the dataverse-business-skills
  README). This is the umbrella Learn page for what the dataverse-business-skills repo calls
  "Business Skills" — Microsoft Learn names the broader feature **Dataverse intelligence** and
  positions it as an extension of **Work IQ**. Business Skills are the authored unit of business
  context; this page covers the prerequisites and admin enablement. The authoring format itself
  is documented by example in the microsoft/dataverse-business-skills GitHub repo (see SOURCE.md).
---

# What is Dataverse intelligence? - Power Apps | Microsoft Learn

> **Important**
The setting formerly known as *Dataverse intelligence (preview)* is now the Work IQ setting. Enable **Turn on Business Applications in Work IQ** in the Power Platform admin center to keep using your Microsoft Dataverse data with Copilot and agents, along with the added capabilities in Business Applications in Work IQ. For more information about Business Applications in Work IQ, see [Business Applications in Work IQ](https://learn.microsoft.com/en-us/power-apps/maker/data-platform/business-applications-work-iq).

Dataverse intelligence brings business data understanding to AI agents and Microsoft Copilot. Work IQ helps agents understand work artifacts like files, meetings, and messages. Dataverse intelligence builds on this foundation by enabling agents to understand and act on your business data.

With Dataverse intelligence, you can define reusable business context that agents use to understand what your data means, follow your organization's processes when taking actions, and read and update Dataverse records reliably. This business context is shared across agents, so you define it once and use it everywhere.

> **Important**
- This is a preview feature.
- Preview features aren’t meant for production use and might have restricted functionality. These features are subject to [supplemental terms of use](https://go.microsoft.com/fwlink/?linkid=2189520), and are available before an official release so that customers can get early access and provide feedback.

## Dataverse data in Microsoft Copilot

Microsoft Copilot can use Dataverse data to help users find information and take action with natural language across Microsoft 365 experiences.

Microsoft Copilot can search and reason over Dataverse table data from Power Apps (model-driven). Copilot can find relevant rows and related records, interpret table relationships, and summarize or answer questions based on your data. For more information, see [Dataverse data in Microsoft Copilot](https://learn.microsoft.com/en-us/power-apps/maker/data-platform/data-platform-data-copilot).

### Dataverse data in Microsoft Copilot prerequisites

- Enable your tenant to allow Dataverse data in Microsoft Copilot.

>

Microsoft 365 admin role (AI administrator or Global administrator) to access Microsoft 365 admin center Copilot settings. More information: [Enable Microsoft 365 admin center Copilot Dataverse settings](https://learn.microsoft.com/en-us/power-apps/maker/data-platform/data-platform-intelligence#enable-microsoft-365-admin-center-copilot-dataverse-settings)

- Enable the Environment Copilot settings to allow users to use copilot.

>

Power Platform administrator role to access Copilot environment settings. More information: [Enable Copilot](https://learn.microsoft.com/en-us/power-platform/admin/settings-features#copilot-preview).

- Enable Dataverse search to provide index for Microsoft Copilot responses.

>

Power Platform administrator role to access Dataverse Search environment settings. More information: [Enable Dataverse search:Turn on search indexing to support Dataverse intelligence (Work IQ) in AI and agent experiences](https://learn.microsoft.com/en-us/power-platform/admin/settings-features#search).

- Enable the **Allow data availability in Microsoft Copilot**.

>

You need a Power Platform administrator role to access Dataverse intelligence environment settings. For more information, see [Enable Dataverse intelligence: Allow data availability in Microsoft Copilot](https://learn.microsoft.com/en-us/power-platform/admin/settings-features#dataverse-intelligence-preview).

- Enable **Search for records in Microsoft 365 apps**

>

Power Platform administrator role to access Search for records in Microsoft 365 apps environment settings. More information: [Enable Search for records in Microsoft 365 apps](https://learn.microsoft.com/en-us/power-platform/admin/settings-features#search).

- Enable the Power Apps application settings to allow searching for tables related to the application.

>

You need a Power Platform administrator role to access the Power Apps application settings. For more information, see [Enable Microsoft Copilot in a model-driven app](https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/add-microsoft-365-copilot#enable-microsoft-365-copilot-in-a-model-driven-app).

#### Enable Microsoft 365 admin center Copilot Dataverse settings

1. Go to [Microsoft 365 admin center](https://admin.cloud.microsoft/#/homepage). Select **Copilot** >**Settings**.
2. Locate and select **Business Applications data in Work IQ available to Copilot**.
3. Select **All users**, or
4. Select **Specific groups** and enter the list of Entra security groups.
5. Select **Save** to save the setting changes.

## Business skills

Business skills help makers and users interpret data, improve processes, and make decisions. Intelligence experiences can support key skills like problem framing, requirements discovery, communicating insights, and iterating with stakeholders. More information: [Business skills overview](https://learn.microsoft.com/en-us/power-apps/maker/data-platform/data-platform-business-skill-overview)

### Business skills prerequisites

- The environment must be enabled and configured for Dataverse MCP server. More information: [Configure the Dataverse MCP server for an environment](https://learn.microsoft.com/en-us/power-apps/maker/data-platform/data-platform-mcp-disable)

## Next steps

[Dataverse data in Microsoft Copilot](https://learn.microsoft.com/en-us/power-apps/maker/data-platform/data-platform-data-copilot)

[Business skills overview](https://learn.microsoft.com/en-us/power-apps/maker/data-platform/data-platform-business-skill-overview)

[Create and use business skills](https://learn.microsoft.com/en-us/power-apps/maker/data-platform/data-platform-business-skills)

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-12-07

## GAPs (logged 2026-05-14 by curator)

- **No dedicated Microsoft Learn page yet for the Business Skill authoring format.** The Markdown-with-YAML format used by Business Skill records is documented by example in the `microsoft/dataverse-business-skills` GitHub repository (see `samples/business-skill/SKILL.md`) — not on Learn.
- **No dedicated Microsoft Learn page yet for "App MCP" (model-driven app as MCP server).** Several attempted URLs returned 404 on 2026-05-14:
  - `https://learn.microsoft.com/en-us/power-platform/dataverse/mcp-server` (404)
  - `https://learn.microsoft.com/en-us/power-platform/dataverse/business-skills` (404)
  - `https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/app-mcp` (404)
  - `https://learn.microsoft.com/en-us/power-platform/dataverse/mcp-server-custom-tools` (404)
  - `https://learn.microsoft.com/en-us/power-apps/maker/data-platform/business-skills` (404)
  - `https://learn.microsoft.com/en-us/power-apps/maker/data-platform/data-platform-mcp-custom-tools` (404)
- **No public Microsoft sample of a custom MCP tool with a widget attached** was located in either `microsoft/PowerApps-Samples` or `microsoft/Dataverse-MCP` as of commit SHAs captured in `SOURCE.md`. Per directive, this is **deferred to the `mcp-apps/` curation**.
- The mention of "custom APIs as MCP tools" in the admin doc ("MCP allow listing applies only to the `/api/mcp` agent entrypoint. MCP‑named custom APIs are regular Dataverse APIs and aren't restricted by this setting.") suggests that the App MCP / custom tool pattern is implemented as **MCP-named custom Dataverse APIs** — but no example was found at curation time.
