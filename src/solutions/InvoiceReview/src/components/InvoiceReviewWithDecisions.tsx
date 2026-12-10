/**
 * Invoice Review with its decisions (ebilling-r1 task 111): task 110's page with its four slots filled and nothing restructured.
 *
 *   paneTabs       Context, Related work, History
 *   headerExtras   Awaiting approvers
 *   banners        the blocked-submission view (Override, Return); a decision stranded before its record (Finish, ISS-032)
 *   commandBar     Decide invoice… / View decision, the page's own commands, Submit corrected invoice… (DEF-074: one bar; it was the footer's
 *                  `invoiceActions` slot)
 *
 * One `ApprovalProvider` holds the approval state (task 103) that the header line, the commands and the wizard share; the slots are called
 * inline by the page, so each returns an element and keeps its hooks in its own component (`DecisionCommandBar` for the command bar).
 */

import * as React from 'react';
import { Button, MessageBar, MessageBarActions, MessageBarBody } from '@fluentui/react-components';
import { RecordCommandBar, type RecordCommandBarAction } from '@spaarke/ui-components';
import { InvoiceReviewPage, type CommandBarSlotContext, type InvoiceReviewPageProps, type PaneTabSlot } from './InvoiceReviewPage';
import { ApprovalProvider, useApproval } from './decision/ApprovalProvider';
import { AwaitingApprovers } from './decision/AwaitingApprovers';
import { BlockedBanner } from './decision/BlockedBanner';
import { IncompleteDecisionBanner, useDecideInvoiceCommand } from './decision/DecideInvoiceAction';
import { useSubmitCorrectedInvoiceCommand, type OpenCorrectionWizard } from './decision/SubmitCorrectedInvoiceAction';
import { ContextTab } from './tabs/ContextTab';
import { HistoryTab } from './tabs/HistoryTab';
import { RelatedWorkTab } from './tabs/RelatedWorkTab';
import type { InvoiceDecisionApi } from '../services/decisionApi';

export interface InvoiceReviewWithDecisionsProps
  extends Pick<InvoiceReviewPageProps, 'invoiceId' | 'initialLineId' | 'api' | 'openRecord' | 'pollIntervalMs' | 'theme'> {
  decisionApi: InvoiceDecisionApi;
  /**
   * Task 095f-2e2b: opens the Create Invoice wizard in Correction mode for an invoice and resolves when it closes. Absent: the page has no
   * "Submit corrected invoice" action (as before).
   */
  openCorrectionWizard?: OpenCorrectionWizard;
}

/**
 * The page with the approval state's `firmNeeded` (EB-D-185 / EB-D-197) fed in: the line decisions, adjustments and corrections are disabled
 * while the invoice needs its firm. The state is read inside the provider, so this sits between the provider and the page.
 */
function ReviewPageWithApproval(props: InvoiceReviewPageProps) {
  const { state, refresh } = useApproval();
  // ISS-014: `refresh` lets the page re-read the approval state while the firm is needed (a firm set elsewhere opens the actions).
  return <InvoiceReviewPage {...props} firmNeeded={state?.firmNeeded === true} refreshApproval={refresh} />;
}

/**
 * The one command bar: Decide invoice… / View decision first, the page's own commands (Accept all clean lines or the ticked-rows commands,
 * Correct an invoice value…, Add line…), then Submit corrected invoice…, with the decision wizard's dialog beside it. The two decision commands
 * are hooks (so the approval sync and the dirty reports of the old footer components are unchanged); this is a component so the hooks sit in
 * their own fibre, never in the page's render.
 */
function DecisionCommandBar({
  ctx,
  invoiceId,
  decisionApi,
  openCorrectionWizard,
  onNotice,
}: {
  ctx: CommandBarSlotContext;
  invoiceId: string;
  decisionApi: InvoiceDecisionApi;
  openCorrectionWizard: OpenCorrectionWizard | undefined;
  onNotice: (message: string | null) => void;
}) {
  const decide = useDecideInvoiceCommand(ctx.review, ctx.canWrite, ctx.reload);
  const submit = useSubmitCorrectedInvoiceCommand({
    review: ctx.review,
    canWrite: ctx.canWrite,
    invoiceId,
    api: decisionApi,
    openCorrectionWizard,
    reload: ctx.reload,
    onNotice,
  });
  const actions = [decide.action, ...ctx.pageActions, submit.action].filter((a): a is RecordCommandBarAction => a !== null);
  return (
    <>
      <RecordCommandBar variant="labelled" ariaLabel="Invoice actions" actions={actions} trailing={ctx.trailing} />
      {decide.dialog}
      {submit.dialog}
    </>
  );
}

export function InvoiceReviewWithDecisions({ invoiceId, initialLineId, api, decisionApi, openRecord, pollIntervalMs, theme, openCorrectionWizard }: InvoiceReviewWithDecisionsProps) {
  // The plain sentence of a refused "Submit corrected invoice" (shown with the page's banners, not in the command bar).
  const [correctionNotice, setCorrectionNotice] = React.useState<string | null>(null);

  const paneTabs = React.useMemo<PaneTabSlot[]>(
    () => [
      { value: 'context', label: 'Context', render: () => <ContextTab api={decisionApi} invoiceId={invoiceId} /> },
      { value: 'related', label: 'Related work', render: ({ line }) => <RelatedWorkTab api={decisionApi} invoiceId={invoiceId} line={line} /> },
      { value: 'history', label: 'History', render: ({ review }) => <HistoryTab review={review} api={api} invoiceId={invoiceId} /> },
    ],
    [api, decisionApi, invoiceId]
  );

  return (
    <ApprovalProvider api={decisionApi} invoiceId={invoiceId}>
      <ReviewPageWithApproval
        invoiceId={invoiceId}
        initialLineId={initialLineId}
        api={api}
        openRecord={openRecord}
        pollIntervalMs={pollIntervalMs}
        theme={theme}
        paneTabs={paneTabs}
        headerExtras={ctx => <AwaitingApprovers review={ctx.review} />}
        banners={ctx => (
          <>
            <BlockedBanner review={ctx.review} reload={ctx.reload} />
            {/* ISS-032: a decision stranded before its Decision Record, and its Finish. */}
            <IncompleteDecisionBanner review={ctx.review} reload={ctx.reload} />
            {correctionNotice && (
              <MessageBar intent="warning" role="alert" data-testid="correction-notice">
                <MessageBarBody>{correctionNotice}</MessageBarBody>
                <MessageBarActions>
                  <Button size="small" onClick={() => setCorrectionNotice(null)}>
                    Dismiss
                  </Button>
                </MessageBarActions>
              </MessageBar>
            )}
          </>
        )}
        commandBar={ctx => (
          <DecisionCommandBar
            ctx={ctx}
            invoiceId={invoiceId}
            decisionApi={decisionApi}
            openCorrectionWizard={openCorrectionWizard}
            onNotice={setCorrectionNotice}
          />
        )}
      />
    </ApprovalProvider>
  );
}
