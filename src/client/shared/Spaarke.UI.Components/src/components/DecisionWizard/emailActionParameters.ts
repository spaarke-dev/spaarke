/**
 * emailActionParameters - which of an email-composer action's parameters the shared EmailComposer edits, and the one order every
 * view of that action uses: the action's own fields first (who the message is addressed to, e.g. send-budget-inquiry's Addressee
 * firm), then the composer's (To, Cc, Bcc, Subject, Message). Pure; no React.
 *
 * Owner 2026-12-02: the addressee comes before To, in the editable step, the locked review, and the read-only summaries alike.
 */

import type { DecisionAction, DecisionParameter } from './decisionWizardTypes';

/** The parameter codes the composer edits. */
export const EMAIL_MESSAGE_CODES: readonly string[] = ['to', 'subject', 'body'];

/** Task 190 (D-222): the copy-line codes an action may declare; the composer edits them when it declares both. */
export const EMAIL_COPY_CODES: readonly string[] = ['cc', 'bcc'];

/** True when the action declares `cc` and `bcc`, so the composer's Cc and Bcc are committed (and sent) rather than warned about. */
export const declaresCopies = (action: Pick<DecisionAction, 'parameters'>): boolean =>
  EMAIL_COPY_CODES.every(code => action.parameters.some(p => p.code === code));

/** True for an action the plan marks `composer: "email"` that declares every message parameter the composer edits. */
export const isEmailComposerAction = (action: Pick<DecisionAction, 'composer' | 'parameters'>): boolean =>
  action.composer === 'email' && EMAIL_MESSAGE_CODES.every(code => action.parameters.some(p => p.code === code));

/**
 * An action's parameters split for display. For an email-composer action, `own` is every parameter the composer does not edit
 * (shown first) and `composer` the ones it does (To, Cc, Bcc, Subject, Message), each in plan order. Any other action is all `own`
 * in plan order, so its order never changes.
 */
export function splitEmailParameters(action: Pick<DecisionAction, 'composer' | 'parameters'>): {
  own: DecisionParameter[];
  composer: DecisionParameter[];
} {
  if (!isEmailComposerAction(action)) return { own: [...action.parameters], composer: [] };
  const codes = declaresCopies(action) ? [...EMAIL_MESSAGE_CODES, ...EMAIL_COPY_CODES] : EMAIL_MESSAGE_CODES;
  return {
    own: action.parameters.filter(p => !codes.includes(p.code)),
    composer: action.parameters.filter(p => codes.includes(p.code)),
  };
}
