---
source: https://learn.microsoft.com/en-us/plugins/overview-declarative-agent
fetched: 2026-12-11
---

# Declarative agents for Microsoft 365 Copilot | Microsoft Learn

Declarative agents provide a goal-directed conversational experience that's powered by Microsoft 365 Copilot. You define the agent's purpose, instructions, knowledge, and supported actions to address a business scenario.

A declarative agent can be one component of a plugin. For how agents fit with skills, tools, and other capabilities, see [Plugins for Microsoft 365 Copilot](https://learn.microsoft.com/en-us/plugins/overview).

Choose a declarative agent when users need a dedicated conversational experience with behavior and capabilities tailored to a specific outcome. You don't need to create an agent when an existing Microsoft experience or approved agent can use the selected skills, connectors, or tools.

> **Note**
For information about the two approaches to building agents for Microsoft 365 Copilot, see [Agents for Microsoft 365 Copilot](https://learn.microsoft.com/en-us/plugins/agents-overview).

## Decide whether you need a declarative agent

Consider a declarative agent when the solution requires:

- A named conversational experience for a defined audience and outcome.
- Instructions and constraints that apply consistently across conversations.
- Curated knowledge sources for grounding.
- Actions, skills, connectors, or MCP-based capabilities selected for the scenario.
- Conversation starters and metadata that help users understand what the agent does.

For example, an employee-support agent can use approved organizational knowledge to answer common questions. A customer-support agent can combine instructions and knowledge with an external capability that retrieves current order information.

 *(image not included in this snapshot: A diagram that shows two scenarios of declarative agents mentioned in the article.)*

An agent might not be the right component when:

- Users already work in a supported experience that can use the required capability directly.
- An existing approved agent meets the outcome and can be configured or extended.
- The solution requires complete control of the orchestration, model, hosting, or user interface. In that case, compare [declarative and custom engine agents](https://learn.microsoft.com/en-us/plugins/agents-overview).

For detailed fit and limitation guidance, see [Declarative agent architecture](https://learn.microsoft.com/en-us/plugins/declarative-agent-architecture).

## Understand what the agent contributes

You define a declarative agent by configuration that describes:

- **Identity and behavior**: The agent's name, purpose, instructions, conversation starters, constraints, and visual representation.
- **Knowledge**: The approved information sources that ground responses.
- **Capabilities**: The actions, skills, connectors, or tools the agent can use.
- **Host and distribution metadata**: The information required to surface the agent in supported Microsoft experiences.

Users engage with declarative agents in Microsoft 365 Copilot and supported Microsoft 365 apps.

 *(image not included in this snapshot: Screenshots that show declarative agents running in Microsoft 365 Copilot.)*

## Decide whether to build or reuse

Before you build an agent:

- Review agents that are already approved for the target users and experiences.
- Determine whether you can reuse, copy, configure, or extend an existing agent.
- Confirm who owns the agent instructions, knowledge, connections, and support.
- Identify any gaps that require a new agent.

If you reuse an agent, confirm that its owner supports the intended users, data, capabilities, sharing scope, and lifecycle.

## Record agent dependencies

As you decide whether to build or reuse an agent, note:

- Target users, outcome, and Microsoft experiences.
- Instructions, knowledge sources, and conversation requirements.
- Required skills, connectors, actions, or MCP-based capabilities.
- Identity, permissions, consent, and data boundaries.
- Availability, language, licensing, and environment requirements.
- Owner, support contact, and success measures.

After you decide to build or reuse an agent, [choose development tools](https://learn.microsoft.com/en-us/plugins/choose-plugin-development-tools).

## National cloud support

Declarative agent support for [Microsoft 365 Government](https://www.microsoft.com/microsoft-365/government) tenants varies by cloud:

- **Government Community Cloud (GCC)**: Full declarative agent support is available.
- **Government Community Cloud High (GCCH)**: Pro-code agents built with Microsoft 365 Agents Toolkit are supported. Agent Builder is also now available in GCCH.
- **Department of Defense (DoD)**: Limited support - only pro-code agents built with Microsoft 365 Agents Toolkit are supported. Agent Builder isn't available for declarative agents in DoD.

## Related content

- [Choose capabilities for your plugin](https://learn.microsoft.com/en-us/plugins/choose-plugin-components)
- [Declarative agent architecture](https://learn.microsoft.com/en-us/plugins/declarative-agent-architecture)
- [Declarative agents FAQ](https://learn.microsoft.com/en-us/plugins/transparency-faq-declarative-agent)
- [Choose development tools for your plugin](https://learn.microsoft.com/en-us/plugins/choose-plugin-development-tools)
- [Build agents with Agent Builder](https://learn.microsoft.com/en-us/plugins/agent-builder-build-agents)
- [Build agents with Work IQ Dev Tools (recommended for supported pro-code scenarios)](https://aka.ms/wiqd/docs)
- [Responsible AI validation checks](https://learn.microsoft.com/en-us/plugins/responsible-ai-validation)

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-11-16
