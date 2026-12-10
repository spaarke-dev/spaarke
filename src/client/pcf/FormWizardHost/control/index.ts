import { IInputs, IOutputs } from './generated/ManifestTypes';
import * as React from 'react';
import { FormWizardHostRoot } from './FormWizardHostRoot';

/**
 * FormWizardHost PCF control — `Spaarke.Wizards.FormWizardHost` (spaarke-mda-darkmode-theme-r3 task 060, FR-20).
 *
 * Placed once on a model-driven main form. It mounts the shared `InAppWizardHost` and publishes the in-app opener on
 * its own window — the top window, where a form PCF runs — so the ribbon scripts (`sprk_wizard_commands.js`,
 * `sprk_secure_child_ribbon.js`) and the VisualHost "+" open the create wizards in `SprkModal` (themed, one header)
 * instead of the light `navigateTo` frame. They read `window.top.__sprkInAppWizardOpener` and fall back to
 * `navigateTo` when it is absent or reports `not-handled` (spike A answer 1; ADR-006 revision 2.4, task 062).
 *
 * Renders nothing until a launch and holds no wizard logic (ADR-006 constraint). ADR-022: virtual control, platform
 * React 16/17 and Fluent v9, nothing bundled. ADR-012: shared library through `dist/` paths only. ADR-028: auth through
 * `@spaarke/auth`, the same runtime-config bootstrap as the wizard code pages; no token leaves it.
 *
 * Version footer: the control shows no UI, so the version is on the host element's `data-sprk-control-version`
 * attribute (a visible footer would break "renders nothing", task 060 UI test 1).
 */
// Not exported: pcf-scripts allows exactly one export in this module ([pcf-1023]).
const CONTROL_VERSION = '1.0.0';

export class FormWizardHost implements ComponentFramework.ReactControl<IInputs, IOutputs> {
  public init(
    _context: ComponentFramework.Context<IInputs>,
    _notifyOutputChanged: () => void,
    _state: ComponentFramework.Dictionary
  ): void {
    /* no-op: auth, theme and the opener live in the React host (effects, cleaned up on unmount) */
  }

  public updateView(context: ComponentFramework.Context<IInputs>): React.ReactElement {
    return React.createElement(FormWizardHostRoot, {
      context: context as unknown as ComponentFramework.Context<unknown>,
      version: CONTROL_VERSION,
    });
  }

  public getOutputs(): IOutputs {
    return {};
  }

  public destroy(): void {
    /* no-op: the platform unmounts the React tree, whose cleanups unpublish the opener and unregister the host */
  }
}
