/**
 * RecordDecisionsPage - the Record Decisions code page's view: the validated record in, `RecordDecisionsPanel` out
 * (spaarke-intake-pipeline-r1 task 018, FR-11). Split from `main.tsx` (which only bootstraps auth and mounts) so the wiring that matters
 * is unit-tested (`recordDecisionsPage.test.tsx` in `Spaarke.UI.Components`): `readRecordDecisionsParams` gates the read, the panel is
 * rendered directly with no modal envelope, the worklist reader and the wizard service are built over the bootstrap's
 * `authenticatedFetch` and host-only BFF base (ADR-028), and nothing is read until auth is ready.
 *
 * The page is a thin host. The platform dialog (`navigateTo`, target 2) is the modal: its title ("Record Decisions") is the only header and
 * its close the only close, so there is no `SprkModal`, `WizardShell` or Dialog around the panel (ADR-050). Claim is not wired here: the
 * wizard shows it from the server's plan and calls the wizard service's `claim`. The form is refreshed by the ribbon when this dialog closes.
 */
import * as React from 'react';
import { FluentProvider, MessageBar, MessageBarBody } from '@fluentui/react-components';
import type { IWizardPageBootstrap } from '@spaarke/ui-components/utils/useWizardPageBootstrap';
import { RecordDecisionsPanel } from '@spaarke/ui-components/components/RecordDecisions';
import { createDecisionWizardService } from '@spaarke/ui-components/components/DecisionWizard';
import { createWorklistService } from '@spaarke/ui-components/components/Worklist';
import { readRecordDecisionsParams } from './recordDecisionsParams';

/** The slice of the shared page bootstrap this view reads. */
export type IRecordDecisionsPageBootstrap = Pick<
  IWizardPageBootstrap,
  'theme' | 'params' | 'isAuthReady' | 'authenticatedFetch' | 'bffBaseUrl'
>;

export function RecordDecisionsPage({ b }: { b: IRecordDecisionsPageBootstrap }): React.JSX.Element {
  // Validated: a malformed table name or id never reaches a read.
  const params = b.params;
  const record = React.useMemo(() => readRecordDecisionsParams(params), [params]);

  const { authenticatedFetch, bffBaseUrl } = b;
  // The services exist only with a BFF base: with none (auth init failed) the page says so and sends nothing.
  const services = React.useMemo(
    () =>
      bffBaseUrl
        ? {
            worklist: createWorklistService({ fetch: authenticatedFetch, baseUrl: bffBaseUrl }),
            wizard: createDecisionWizardService({ fetch: authenticatedFetch, baseUrl: bffBaseUrl }),
          }
        : null,
    [authenticatedFetch, bffBaseUrl]
  );

  if (!b.isAuthReady) {
    return (
      <FluentProvider theme={b.theme} style={{ height: '100%' }}>
        <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'center', height: '100%' }}>
          <span>Initializing...</span>
        </div>
      </FluentProvider>
    );
  }

  if (!record || !services) {
    return (
      <FluentProvider theme={b.theme} style={{ height: '100%' }}>
        <MessageBar intent="error">
          <MessageBarBody>The decisions could not be opened. Close this window and try again.</MessageBarBody>
        </MessageBar>
      </FluentProvider>
    );
  }

  return (
    <FluentProvider theme={b.theme} style={{ height: '100%' }}>
      <RecordDecisionsPanel record={record} worklist={services.worklist} service={services.wizard} />
    </FluentProvider>
  );
}
