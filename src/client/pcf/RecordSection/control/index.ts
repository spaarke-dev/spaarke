import { IInputs, IOutputs } from './generated/ManifestTypes';
import * as React from 'react';
import { RecordSectionHost } from './RecordSectionHost';
import { resolveSectionEntityContext } from './entityContext';
import { toReloadStamp } from './sectionOptions';

/**
 * RecordSection PCF Control — `Spaarke.Records.RecordSection` (ebilling-r1
 * task 200).
 *
 * A READ-ONLY titled grid of stored values for any Dataverse form, laid out by
 * the `layoutJson` property (its own RecordSectionConfiguration v1.0). Optional
 * collapse, an optional Refresh button that POSTs a BFF route, and the shared
 * toolbar slots. No entity or field name is compiled in.
 *
 * Dataverse reads use Xrm.WebApi through shared hooks. The one BFF call is
 * OPT-IN: with `refreshApiPath` set, Refresh POSTs that route through
 * `@spaarke/auth` `authenticatedFetch`, initialising auth on the first click.
 *
 * Follows ADR-006, ADR-012 (shared components), ADR-021 (Fluent v9 tokens) and
 * ADR-022 (platform-library React 16 + Fluent v9, control-type virtual).
 */

// NOTE: this module must define EXACTLY ONE export (`[pcf-1023]`).
export class RecordSection implements ComponentFramework.ReactControl<IInputs, IOutputs> {
  public init(
    _context: ComponentFramework.Context<IInputs>,
    _notifyOutputChanged: () => void,
    _state: ComponentFramework.Dictionary
  ): void {
    // Nothing to initialise: auth is lazy (first Refresh only).
  }

  public updateView(context: ComponentFramework.Context<IInputs>): React.ReactElement {
    // The bound field is required only so the control appears in the form
    // designer gallery; its value is never read.
    const { entityName, recordId } = resolveSectionEntityContext(context);
    const p = context.parameters;

    // TwoOptions surface as boolean | undefined: only an explicit maker choice
    // changes a default.
    const section = {
      collapsible: p.collapsible?.raw === true,
      initiallyCollapsed: p.initiallyCollapsed?.raw === true,
      sectionKey: p.sectionKey?.raw ?? null,
      refreshApiPath: p.refreshApiPath?.raw ?? null,
      refreshEntityPathMap: p.refreshEntityPathMap?.raw ?? null,
      refreshOnSubgrids: p.refreshOnSubgrids?.raw ?? null,
      // Optional bound DateAndTime (Modified On): a change re-reads the values. Unbound = null = no watch.
      reloadOnChange: toReloadStamp(p.reloadOnChange?.raw),
      showAiSummary: p.showAiSummary?.raw !== false,
      showTodos: p.showTodos?.raw !== false,
      showNotepad: p.showNotepad?.raw !== false,
    };

    return React.createElement(RecordSectionHost, {
      entityName,
      recordId,
      title: p.title?.raw ?? undefined,
      layoutJson: p.layoutJson?.raw ?? null,
      section,
      userId: context.userSettings?.userId ?? '',
      webApi: context.webAPI,
      context,
    });
  }

  public getOutputs(): IOutputs {
    return {};
  }

  public destroy(): void {
    // Listeners and timers are owned by React effects and cleaned up on unmount.
  }
}
