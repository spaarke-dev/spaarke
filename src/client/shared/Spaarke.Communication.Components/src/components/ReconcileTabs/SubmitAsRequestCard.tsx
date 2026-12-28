/**
 * SubmitAsRequestCard.tsx
 *
 * The "Submit as request" suggestion of one email (spaarke-intake-pipeline-r1 task 041, FR-18): what would be submitted, then
 * **Accept / Dismiss**. It sits above the reconcile tabs, not in one, because it needs no confirmed Related-to record.
 *
 *   • Read    → `GET /communications/queue-feed?communicationId={id}`, the `submit-as-request` item. No item, or a failed
 *     read ⇒ no card.
 *   • Accept  → `POST /communications/proposals/{reviewLogId}/apply` (no override value).
 *   • Dismiss → `POST /communications/proposals/{reviewLogId}/dismiss`. Not offered while the email has a request (the
 *     server refuses it), until Accept answers that the request has ended.
 *
 * Accept is not offered where the server refuses the submission for the files it can see: an attachment that is not
 * stored, none stored for an email with (or possibly with) attachments, or more than the server's limit. With a request
 * the server alone decides.
 *
 * Never optimistic: the card changes only on the server's answer. `authenticatedFetch` THROWS on a non-2xx answer, so every
 * refusal is handled in a `catch`. Each email gets its own instance (keyed by id), so a late answer for the previous email can
 * neither be shown on the next one nor act on it.
 *
 * ADR-012 (no `Xrm`; the fetch is injected), ADR-021 (Fluent v9 tokens only; light + dark).
 */
import * as React from 'react';
import { Button, Spinner, Text, makeStyles, tokens, useId } from '@fluentui/react-components';
import { authenticatedFetch as defaultAuthenticatedFetch, isApiError, problemOf } from '@spaarke/auth';
import { cleanGuid } from '@spaarke/ui-components';
import { problemCode } from '../../logic/actions/archiveStatus';
import type { AuthenticatedFetchFn } from '../EmailBody/EmailBodyView.types';

const SUBMIT_AS_REQUEST_KIND = 'submit-as-request';

/** The server's code for "this email already is a request": an end state, not an error. */
const ALREADY_SUBMITTED_CODE = 'INTAKE_ALREADY_SUBMITTED';

/** Accept's answer when the email's request ended with nothing done on it: Dismiss is then what works. */
const REQUEST_ENDED_CODE = 'INTAKE_REQUEST_ENDED';

/** Submitting is turned off: trying again does not help, so the server's text is shown. */
const DISABLED_CODE = 'INTAKE_DISABLED';

/** The suggestion is gone. The server's text for these is not shown. */
const CLOSED_CODES: ReadonlySet<string> = new Set(['PROPOSAL_ALREADY_RESOLVED', 'PROPOSAL_NOT_FOUND']);

/** The 500 answers whose text is written for the person (the others are faults). */
const EXPLAINED_FAULT_CODES: ReadonlySet<string> = new Set(['AUDIT_WRITE_FAILED', 'INTAKE_OWNER_UNRESOLVED']);

const TRY_AGAIN = 'This could not be completed right now. Try again.';

/** The most stored files one email may be submitted with (the server's `IntakeMailboxStep.MaxFiles`). */
const MAX_FILES = 20;
const NOT_STORED = 'This email cannot be submitted until its files are stored in Spaarke.';
const TOO_MANY = `This email cannot be submitted: it has more than ${MAX_FILES} stored files, and at most ${MAX_FILES} can be submitted.`;

/** The subset of the queue-feed item this card reads. The last four are null (or absent) when not known. */
interface RawSuggestionItem {
  communicationId: string;
  kind: string;
  reviewLogId?: string | null;
  attachmentNames?: string[] | null;
  attachmentCount?: number | null;
  requestExists?: boolean | null;
  hasUnstoredAttachment?: boolean | null;
}

interface Suggestion {
  reviewLogId: string;
  fileNames: string[] | null;
  attachmentCount: number | null;
  requestExists: boolean;
  hasUnstoredAttachment: boolean;
}

type Decision = 'accept' | 'dismiss';
type Ending = 'submitted' | 'dismissed' | 'closed';

const ENDING_TEXT: Record<Ending, string> = {
  submitted: 'Submitted as a request',
  dismissed: 'Suggestion dismissed',
  closed: 'This suggestion is no longer open.',
};

export interface SubmitAsRequestCardProps {
  /** The email under review. */
  communicationId: string;
  /** Injected authenticated fetch (defaults to `@spaarke/auth`); relative paths, throws on non-2xx. */
  authenticatedFetch?: AuthenticatedFetchFn;
}

const useStyles = makeStyles({
  card: {
    display: 'flex',
    flexDirection: 'column',
    flexShrink: 0,
    gap: tokens.spacingVerticalS,
    maxHeight: '50%',
    minWidth: 0,
    overflowY: 'auto',
    overflowWrap: 'anywhere',
    padding: tokens.spacingHorizontalM,
    backgroundColor: tokens.colorNeutralBackground2,
    color: tokens.colorNeutralForeground1,
    borderBottomWidth: tokens.strokeWidthThin,
    borderBottomStyle: 'solid',
    borderBottomColor: tokens.colorNeutralStroke2,
  },
  heading: { margin: 0, fontSize: tokens.fontSizeBase300, lineHeight: tokens.lineHeightBase300 },
  files: { margin: 0, paddingLeft: tokens.spacingHorizontalXL },
  actions: { display: 'flex', flexWrap: 'wrap', gap: tokens.spacingHorizontalS },
  hint: { color: tokens.colorNeutralForeground3 },
  status: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS },
  problem: { color: tokens.colorPaletteRedForeground1 },
});

/** The server's code of a refused call, or undefined. */
function codeOf(err: unknown): string | undefined {
  const problem = problemOf(err);
  return problem ? problemCode(problem) : undefined;
}

/** The server's own words for a refusal; null for anything else (the person is then asked to try again). */
function refusalText(err: unknown): string | null {
  const problem = problemOf(err);
  if (!problem?.detail) return null;
  const code = String(codeOf(err));
  const refused =
    isApiError(err, 403, 404, 409, 422) ||
    (isApiError(err, 500) && EXPLAINED_FAULT_CODES.has(code)) ||
    (isApiError(err, 503) && code === DISABLED_CODE);
  return refused ? problem.detail : null;
}

/** Why Accept cannot succeed, as far as the card can tell; null when it can, or when only the server knows. */
function blockedReason({
  requestExists,
  hasUnstoredAttachment,
  fileNames,
  attachmentCount,
}: Suggestion): string | null {
  // With a request, Accept can be all that closes the suggestion: the server decides.
  if (requestExists) return null;
  if (hasUnstoredAttachment) return NOT_STORED;
  if (fileNames === null) return null;
  if (fileNames.length > MAX_FILES) return TOO_MANY;
  return fileNames.length === 0 && attachmentCount !== 0 ? NOT_STORED : null;
}

/** What Accept will do, said before the click. */
function beforeAccept({ requestExists, fileNames }: Suggestion): string {
  const reply = 'You reply to the sender yourself; Spaarke sends no email.';
  if (requestExists) {
    const copies = fileNames?.length === 0 ? '' : ' and copies any stored file that is not on the request yet';
    return `Accept completes the submission${copies}. No second request is made. ${reply}`;
  }
  if (fileNames?.length === 0) return `Accepting creates a request. Your team can open it. ${reply}`;
  return `Accepting creates a request and copies these files to it. Your team can open it. ${reply}`;
}

const SubmittableFiles: React.FC<{ suggestion: Suggestion; blocked: boolean }> = ({ suggestion, blocked }) => {
  const s = useStyles();
  const { fileNames, attachmentCount } = suggestion;
  if (fileNames === null) return <Text>The list of files could not be read.</Text>;
  return (
    <>
      {fileNames.length > 0 && (
        <>
          <Text>Files stored in Spaarke:</Text>
          <ul className={s.files} aria-label="Files stored in Spaarke">
            {fileNames.map((name, index) => (
              <li key={`${index}-${name}`}>
                <Text>{name}</Text>
              </li>
            ))}
          </ul>
        </>
      )}
      {attachmentCount !== null && attachmentCount > fileNames.length && (
        <Text weight="semibold">
          {`${fileNames.length} of ${attachmentCount} files are stored in Spaarke${blocked ? '' : '; the others are not submitted'}.`}
        </Text>
      )}
      {fileNames.length === 0 && attachmentCount === 0 && (
        <Text>{blocked ? 'It has no saved files.' : 'It has no saved files. The request goes to manual triage.'}</Text>
      )}
      {fileNames.length === 0 && attachmentCount === null && <Text>It has no saved files.</Text>}
      {attachmentCount === null && <Text>Spaarke cannot tell how many files the email came with.</Text>}
    </>
  );
};

const EmailSuggestion: React.FC<SubmitAsRequestCardProps> = ({
  communicationId,
  authenticatedFetch = defaultAuthenticatedFetch,
}) => {
  const s = useStyles();
  const headingId = useId('submit-as-request-heading');
  const [suggestion, setSuggestion] = React.useState<Suggestion | null>(null);
  const [busy, setBusy] = React.useState<Decision | null>(null);
  const [ending, setEnding] = React.useState<Ending | null>(null);
  const [problem, setProblem] = React.useState<string | null>(null);
  const [requestEnded, setRequestEnded] = React.useState(false);
  const statusRef = React.useRef<HTMLDivElement>(null);
  // Read through a ref: the email is read once when opened, also in a host that passes a new fetch function on each render
  // (a re-read after Accept would find no item and take the answer off the screen).
  const fetchRef = React.useRef(authenticatedFetch);
  fetchRef.current = authenticatedFetch;

  React.useEffect(() => {
    void (async () => {
      try {
        const id = cleanGuid(communicationId);
        const res = await fetchRef.current(`/communications/queue-feed?communicationId=${encodeURIComponent(id)}`);
        const data = (await res.json()) as { items?: RawSuggestionItem[] | null };
        const item = (data.items ?? []).find(
          i => i.kind === SUBMIT_AS_REQUEST_KIND && cleanGuid(i.communicationId) === id
        );
        if (!item?.reviewLogId) return;
        setSuggestion({
          reviewLogId: item.reviewLogId,
          fileNames: item.attachmentNames ?? null,
          attachmentCount: item.attachmentCount ?? null,
          requestExists: item.requestExists === true,
          hasUnstoredAttachment: item.hasUnstoredAttachment === true,
        });
        // eslint-disable-next-line no-restricted-syntax -- the suggestion is optional: a failed read shows no card, and the email stays usable
      } catch {
        /* a failed read shows no card */
      }
    })();
  }, [communicationId]);

  // The buttons leave with the answer: keep the keyboard on the card, unless the person has moved elsewhere.
  React.useEffect(() => {
    if (ending && document.activeElement === document.body) statusRef.current?.focus();
  }, [ending]);

  if (!suggestion) return null;

  const decide = async (decision: Decision): Promise<void> => {
    setBusy(decision);
    setProblem(null);
    const path = `/communications/proposals/${encodeURIComponent(suggestion.reviewLogId)}`;
    try {
      await fetchRef.current(
        `${path}/${decision === 'accept' ? 'apply' : 'dismiss'}`,
        decision === 'accept'
          ? { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}' }
          : { method: 'POST' }
      );
      setEnding(decision === 'accept' ? 'submitted' : 'dismissed');
    } catch (err) {
      const code = codeOf(err) ?? '';
      if (code === REQUEST_ENDED_CODE) setRequestEnded(true);
      if (code === ALREADY_SUBMITTED_CODE) setEnding('submitted');
      else if (CLOSED_CODES.has(code)) setEnding('closed');
      else setProblem(refusalText(err) ?? TRY_AGAIN);
    } finally {
      setBusy(null);
    }
  };

  const offersDismiss = !suggestion.requestExists || requestEnded;
  const blocked = blockedReason(suggestion);

  return (
    <section className={s.card} aria-labelledby={headingId} data-testid="submit-as-request-card">
      <Text as="h3" id={headingId} className={s.heading} weight="semibold">
        This email looks like a request for legal review.
      </Text>
      {!ending && (
        <>
          {suggestion.requestExists && <Text weight="semibold">A request already exists for this email.</Text>}
          <SubmittableFiles suggestion={suggestion} blocked={blocked !== null} />
          {blocked ? <Text weight="semibold">{blocked}</Text> : <Text>{beforeAccept(suggestion)}</Text>}
          <div className={s.actions}>
            {!blocked && (
              <Button appearance="primary" disabledFocusable={busy !== null} onClick={() => void decide('accept')}>
                Accept
              </Button>
            )}
            {offersDismiss && (
              <Button disabledFocusable={busy !== null} onClick={() => void decide('dismiss')}>
                Dismiss
              </Button>
            )}
          </div>
          {offersDismiss && (
            <Text size={200} className={s.hint}>
              Dismiss removes this suggestion for everyone who can see the email.
            </Text>
          )}
        </>
      )}
      {/* Always present, so that a screen reader announces what appears in it. */}
      <div className={s.status} role="status" ref={statusRef} tabIndex={-1}>
        {busy && <Spinner size="tiny" label={busy === 'accept' ? 'Submitting…' : 'Dismissing…'} />}
        {ending && <Text weight="semibold">{ENDING_TEXT[ending]}</Text>}
        {problem && <Text className={s.problem}>{problem}</Text>}
      </div>
    </section>
  );
};

export const SubmitAsRequestCard: React.FC<SubmitAsRequestCardProps> = props => (
  <EmailSuggestion key={cleanGuid(props.communicationId)} {...props} />
);
SubmitAsRequestCard.displayName = 'SubmitAsRequestCard';
