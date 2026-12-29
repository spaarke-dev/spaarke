/**
 * docketing.registration.ts — SectionRegistration for the Docketing workspace section.
 *
 * spaarke-rules-engine-r1 task 609 (owner, 2026-12-28: a standard workspace, as Calendar, Matters and Email are). The workspace list
 * shows `sprk_workspacelayout` rows and each row mounts ONE LegalWorkspace section by id; the "Docketing" row is in
 * `scripts/system-layouts.json`.
 *
 * Renders the shared `DocketingWidget` (Pattern D, as analysisHub): the person's rules notices and the suggested Actions. The widget
 * resolves its session from the `AiSessionProvider` that the Console mounts above every workspace; no host props are forwarded.
 *
 * Declared with `React.createElement` per this directory's `.ts`-not-`.tsx` convention (esbuild does not parse JSX in `.ts`).
 *
 * Standards: ADR-012 (shared lib widget), ADR-021 (Fluent v9), ADR-028 (function-based auth contract).
 */

import * as React from "react";
import { CalendarClockRegular } from "@fluentui/react-icons";
import type {
  SectionRegistration,
  SectionFactoryContext,
  ContentSectionConfig,
} from "@spaarke/ui-components";
import { DocketingWidget } from "@spaarke/ai-widgets/widgets/workspace/DocketingWidget";

/** The section area grows with its content; this box (as the email section's) makes the list and the review card scroll by themselves. */
const BOX: React.CSSProperties = {
  display: "flex",
  flexDirection: "column",
  height: "100%",
  width: "100%",
  minWidth: 0,
  minHeight: "calc(100vh - 200px)",
  maxHeight: "calc(100vh - 200px)",
  overflow: "hidden",
};

export const docketingRegistration: SectionRegistration = {
  id: "docketing",
  label: "Docketing",
  description: "Your docketing notices and the suggested Actions that wait for a review",
  icon: CalendarClockRegular,
  category: "data",
  // A floor only. Above the box's height it would leave an empty strip and a second scroll bar in a short window.
  defaultHeight: "480px",

  factory(_context: SectionFactoryContext): ContentSectionConfig {
    return {
      id: "docketing",
      type: "content",
      title: "Docketing",
      // The widget starts with its own row of views.
      hideTitle: true,
      style: { overflow: "hidden" },
      renderContent: () =>
        React.createElement(
          "div",
          { "data-testid": "docketing-section-host", style: BOX },
          React.createElement(DocketingWidget, { data: null, widgetType: "docketing" }),
        ),
    };
  },
};

export default docketingRegistration;
