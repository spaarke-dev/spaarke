import { IInputs, IOutputs } from './generated/ManifestTypes';
import * as React from 'react';
// Variant switch (spike only): V1 imports the shared InAppWizardHost; V2 (SpikeAWizardHostV2) imports
// CreateEventWizard alone. The shipped spike build is V1 (see notes/spikes/spike-a/host/README.md).
import { SpikeAWizardHostRoot, spikeOpen } from './SpikeAWizardHost';

/**
 * Spike A (spaarke-mda-darkmode-theme-r3 task 003) — THROWAWAY form-level wizard host. Not shipped.
 *
 * Q1 hand-off (research-q1-q6.md section 2.2, path e3, PCF custom events): the control raises
 * `sprkOpenerReady` with the payload `{ open }`; the Matter form OnLoad script
 * (`Spaarke.Commands.Wizards.spikeRegisterHost`, sprk_wizard_commands.spike.js) subscribes with
 * `formContext.getControl(name).addEventHandler("sprkOpenerReady", cb)` and the ribbon's
 * Create Event command calls the stored `open` before its unchanged navigateTo path.
 */
export class SpikeAWizardHost implements ComponentFramework.ReactControl<IInputs, IOutputs> {
  private _lastRaisedBy = '';

  public init(
    context: ComponentFramework.Context<IInputs>,
    _notifyOutputChanged: () => void,
    _state: ComponentFramework.Dictionary
  ): void {
    // PROBE ONLY, not the design: a harmless same-realm marker the ribbon script logs
    // (window.__sprkSpikeAMarker / window.top.__sprkSpikeAMarker) to answer "same window?".
    (window as unknown as Record<string, unknown>).__sprkSpikeAMarker = Date.now();
    // Variant B (second live run, 2026-12-03): on spaarkedev1 the form OnLoad and the Create Event command ran
    // sprk_wizard_commands in separate script instances (3 of 3 tries), so an opener kept in the library is not
    // seen by the command. The command instance can read window.top (it logged this marker), so the opener is
    // also published there. The PCF runs in the top window. UNDOCUMENTED window-level hand-off: spike only.
    (window as unknown as Record<string, unknown>).__sprkSpikeAOpener = { open: spikeOpen };
    console.info('[SpikeA] init; window === window.top:', safeIsTop());
    this.raiseOpenerReady(context, 'init');
  }

  public updateView(context: ComponentFramework.Context<IInputs>): React.ReactElement {
    // Raised again on every updateView (idempotent: the payload's `open` is one stable function), because
    // whether the form OnLoad handler is attached before init runs is UNDOCUMENTED; a re-init raises from init.
    this.raiseOpenerReady(context, 'updateView');
    return React.createElement(SpikeAWizardHostRoot, {
      context: context as unknown as ComponentFramework.Context<unknown>,
    });
  }

  public getOutputs(): IOutputs {
    return {};
  }

  public destroy(): void {
    // InAppWizardHost unregisters itself on unmount, so a stored opener then returns false
    // (canOpenInApp) and the ribbon script falls back to navigateTo.
    console.info('[SpikeA] destroy');
  }

  private raiseOpenerReady(context: ComponentFramework.Context<IInputs>, by: string): void {
    const events = context.events as unknown as Record<string, ((params?: unknown) => void) | undefined> | undefined;
    const raise = events?.sprkOpenerReady;
    if (typeof raise !== 'function') {
      if (this._lastRaisedBy !== 'missing') console.warn('[SpikeA] context.events.sprkOpenerReady is not available');
      this._lastRaisedBy = 'missing';
      return;
    }
    if (this._lastRaisedBy !== by) console.info(`[SpikeA] raising sprkOpenerReady from ${by}`);
    this._lastRaisedBy = by;
    raise({ open: spikeOpen });
  }
}

function safeIsTop(): boolean | string {
  try {
    return window === window.top;
  } catch {
    return 'blocked';
  }
}
