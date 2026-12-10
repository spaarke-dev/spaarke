/**
 * SubmitAsRequestAction — the Console's "Submit as a request" action on a file the user uploaded into their
 * chat session (spaarke-intake-pipeline-r1 task 022, FR-14; note `notes/022-console-door.md` decision 12).
 *
 * One click opens a confirm dialog ("Submit for legal review": the file's name and a request-type Dropdown,
 * "NDA review" by default, or "Let Spaarke classify", which sends no type and lets the run infer it; owner
 * decision 2026-12-10; a file that is not a Word .docx defaults to "Let Spaarke classify" with "NDA review"
 * disabled, since NDA review reads .docx only); Submit calls `POST /api/intake/requests`
 * (`intakeSubmitService.ts`) and the action then shows the request it created (`MessageBar` intent="success",
 * "Request {number} submitted", with a link to the request) or, per the route's stable `errorCode`, why not.
 *
 * Element choice (ASSISTANT-UI-ELEMENT-CRITERIA.md §2 Q3): a per-item ACTION on an item the user is looking at,
 * so it is a card-style action row, not a chip. It is rendered LOCALLY beside the contract cards, never as one of
 * them: the per-item card set is the frozen `WidgetAssistantContract.perItemCards` of the document-viewer
 * registration (`@spaarke/ai-widgets`), and the action opens a dialog rather than sending a chat turn, so it is
 * not a contract card.
 *
 * Rules of the action:
 *  - ONE idempotency key per click (`newIdempotencyKey`), kept in a ref and sent again when the SAME click is
 *    retried after a transient failure (`retryable`); the server then returns the same ids and creates nothing.
 *    A refusal a retry would only repeat (or a changed request type, or a cancelled dialog) starts a new click.
 *  - Submit is disabled while a request is in flight, so one click can never fire twice.
 *  - A 503 `INTAKE_DISABLED` (the door ships off, ADR-032) replaces the action with a warning for that session;
 *    there is no probe endpoint to ask in advance.
 *  - After a 422 `INTAKE_CONTAINER_REFUSED` or a post-create 500 `INTAKE_OWNER_UNRESOLVED` the request already
 *    exists on the server (keyed by the click's key), so the key is KEPT for this file (even across closing the
 *    dialog) and the request type is locked: a retry resumes that request instead of creating another.
 *  - No file name, text or id is logged or placed in a URL; the request link is the record URL only.
 *
 * ADR-021: Fluent v9 parts and `tokens.*` only (no colour literals), so dark mode follows the host provider.
 *
 * Component Justification (CLAUDE.md §11): (1) Existing — `FileAttachSessionPrompt.tsx` (dialog kept out of
 * `ConversationPane`), `DocumentPerItemCards.tsx` (the card surface). (2) Extension — neither can carry it:
 * the first is an option chooser with no field, the second renders the frozen contract. (3) Cost of doing
 * nothing — no way to turn an uploaded NDA into a request from the Console (FR-14).
 */
import * as React from 'react';
import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Dropdown,
  Field,
  Link,
  MessageBar,
  MessageBarBody,
  Option,
  Text,
  makeStyles,
  shorthands,
  tokens,
} from '@fluentui/react-components';
import { ArrowRightRegular } from '@fluentui/react-icons';
import type { AuthenticatedFetchFn } from '@spaarke/auth';
import { buildRecordUrl } from '@spaarke/ui-components';
import {
  INTAKE_ERROR,
  NDA_REQUEST_TYPE,
  isNdaReviewableFileName,
  newIdempotencyKey,
  submitIntakeRequest,
  type IntakeSubmitSuccess,
} from '../../services/intakeSubmitService';

/**
 * The request-type choices, the default first: the value is what the Dropdown holds; the type is what the route receives (null = let
 * the run classify and infer the type).
 */
const REQUEST_TYPES = [
  { value: 'nda', label: 'NDA review', requestType: NDA_REQUEST_TYPE },
  { value: 'classify', label: 'Let Spaarke classify', requestType: null },
] as const;

/** What each refusal of the route says (one MessageBar per code). Nothing here names a file or an id. */
export const INTAKE_ERROR_MESSAGES: Readonly<Record<string, string>> = {
  [INTAKE_ERROR.keyRequired]: 'The request could not be submitted. Try again.',
  [INTAKE_ERROR.keyReused]: 'This submission was already used for a different document. Close this dialog and try again.',
  [INTAKE_ERROR.requestTypeUnsupported]: 'That request type is not available. Choose another.',
  [INTAKE_ERROR.documentNotFound]: 'This document is no longer available in your session. Upload it again and retry.',
  [INTAKE_ERROR.forbidden]: 'You do not have access to submit requests.',
  [INTAKE_ERROR.containerRefused]:
    'This document cannot be submitted as a request because no storage is available for it. Contact your administrator.',
  [INTAKE_ERROR.ownerUnresolved]: 'The owning team could not be determined. Nothing was submitted. Contact your administrator.',
  [INTAKE_ERROR.unavailable]: 'The request could not be submitted right now. Try again.',
  [INTAKE_ERROR.disabled]: 'Submitting requests from the Console is not available right now.',
  [INTAKE_ERROR.notReviewable]:
    "Only Word (.docx) NDAs can be reviewed. Choose 'Let Spaarke classify' to send it to the legal team.",
};

/** The refusals after which the request already exists server-side: the click's key is kept so a retry resumes it. */
const RESUMABLE_CODES: ReadonlySet<string> = new Set([INTAKE_ERROR.containerRefused, INTAKE_ERROR.ownerUnresolved]);

/** A file the user uploaded into the chat of one session (what the action is offered for). */
export interface ChatUploadedFile {
  readonly sessionId: string;
  readonly sessionFileId: string;
  readonly fileName: string;
}

/**
 * The file the action is offered for: the chat upload, and only while it belongs to the CURRENT chat session.
 * A document opened in Compose is never a candidate (it may be a secure matter's), so it is not passed here.
 */
export function selectSubmitTarget(upload: ChatUploadedFile | null, currentSessionId: string | null): ChatUploadedFile | null {
  return upload && currentSessionId && upload.sessionId === currentSessionId ? upload : null;
}

/** The message for a failure with no (or an unknown) code. */
export const INTAKE_ERROR_FALLBACK = 'Something went wrong and nothing was submitted. Try again.';

/** Sessions whose door answered 503 INTAKE_DISABLED: the action stays hidden for them, across remounts of this component. */
const sessionsWithDoorOff = new Set<string>();

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    marginLeft: tokens.spacingHorizontalM,
    marginRight: tokens.spacingHorizontalM,
    marginTop: tokens.spacingVerticalS,
    marginBottom: tokens.spacingVerticalS,
  },
  row: {
    display: 'flex',
    justifyContent: 'flex-start',
  },
  // The same card as the suggested next-step actions under the conversation (ConsumerChips.tsx chip), so "Submit as a request" reads
  // as one of them (owner, 2026-12-09 A1). Tokens only (ADR-021).
  action: {
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorBrandForeground2,
    border: `1px solid ${tokens.colorBrandStroke2}`,
    padding: `${tokens.spacingVerticalSNudge} ${tokens.spacingHorizontalM}`,
    fontWeight: tokens.fontWeightRegular,
    boxShadow: tokens.shadow2,
    ':hover': {
      backgroundColor: tokens.colorBrandBackground2Hover,
      color: tokens.colorBrandForeground2Hover,
      boxShadow: tokens.shadow4,
    },
    ':hover:active': {
      backgroundColor: tokens.colorBrandBackground2Pressed,
      color: tokens.colorBrandForeground2Pressed,
    },
    ':disabled': {
      backgroundColor: tokens.colorNeutralBackgroundDisabled,
      color: tokens.colorNeutralForegroundDisabled,
      boxShadow: 'none',
      ...shorthands.borderColor(tokens.colorNeutralStrokeDisabled),
    },
  },
  content: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
  },
  fileName: {
    color: tokens.colorNeutralForeground2,
    overflowWrap: 'anywhere',
  },
});

export interface SubmitAsRequestActionProps {
  /** The auth-aware fetch (throws `ApiError` for a non-2xx). */
  authenticatedFetch: AuthenticatedFetchFn;
  /** BFF host only (no `/api`). */
  bffBaseUrl: string;
  /** The chat session the file was uploaded into; null renders nothing. */
  sessionId: string | null;
  /** The file's id in the session's upload manifest; null renders nothing. */
  sessionFileId: string | null;
  /** The file's name, shown in the dialog only. */
  fileName: string | null;
}

/** The click the action is retrying: its key and the request type it was made for. */
interface PendingClick {
  readonly key: string;
  readonly requestType: number | null;
  /** True after a refusal that left the request in place: the key survives closing the dialog. */
  readonly resumable: boolean;
}

export function SubmitAsRequestAction(props: SubmitAsRequestActionProps): React.JSX.Element | null {
  const { authenticatedFetch, bffBaseUrl, sessionId, sessionFileId, fileName } = props;
  const styles = useStyles();

  const [open, setOpen] = React.useState(false);
  const [choice, setChoice] = React.useState<(typeof REQUEST_TYPES)[number]['value']>('nda');
  const [inFlight, setInFlight] = React.useState(false);
  const [error, setError] = React.useState<string | null>(null);
  const [submitted, setSubmitted] = React.useState<IntakeSubmitSuccess | null>(null);
  const [doorOff, setDoorOff] = React.useState(false);
  // The request type is fixed while a resumable key is held (the server refuses the same key with another type).
  const [typeLocked, setTypeLocked] = React.useState(false);

  // The click being retried. A ref, not state: it must survive the failed attempt's re-render and never cause one.
  const pending = React.useRef<PendingClick | null>(null);
  // Synchronous guard: two quick presses before the disabled state paints are still one click.
  const sending = React.useRef(false);

  // NDA review reads Word (.docx) files only: any other file is offered "Let Spaarke classify" (preselected) and NDA review is
  // disabled for it. With no file name the choice is left to the server, which refuses with INTAKE_NOT_REVIEWABLE.
  const ndaAllowed = fileName == null || isNdaReviewableFileName(fileName);
  const effectiveChoice: (typeof REQUEST_TYPES)[number]['value'] = !ndaAllowed && choice === 'nda' ? 'classify' : choice;

  const handleOpen = React.useCallback(() => {
    if (!pending.current?.resumable) pending.current = null; // a new click, unless the last one left a request to resume
    setError(null);
    setSubmitted(null);
    setOpen(true);
  }, []);

  const handleCancel = React.useCallback(() => {
    if (sending.current) return;
    if (!pending.current?.resumable) pending.current = null;
    setError(null);
    setOpen(false);
  }, []);

  const handleSubmit = React.useCallback(async () => {
    if (sending.current || !sessionId || !sessionFileId) return;
    const requestType = REQUEST_TYPES.find(t => t.value === effectiveChoice)?.requestType ?? null;
    // The same click keeps its key across a transient failure; a changed type is another click.
    if (!pending.current || pending.current.requestType !== requestType) {
      pending.current = { key: newIdempotencyKey(), requestType, resumable: false };
    }

    sending.current = true;
    setInFlight(true);
    setError(null);
    try {
      const result = await submitIntakeRequest({
        authenticatedFetch,
        bffBaseUrl,
        sessionId,
        sessionFileId,
        requestType,
        idempotencyKey: pending.current.key,
      });

      if (result.ok) {
        pending.current = null;
        setTypeLocked(false);
        setSubmitted(result);
        setOpen(false);
        return;
      }

      if (result.errorCode === INTAKE_ERROR.disabled) {
        sessionsWithDoorOff.add(sessionId);
        setDoorOff(true);
        setOpen(false);
        return;
      }

      // A refusal a retry would only repeat starts a new click next time; a transient fault keeps the key, and so
      // does a refusal that left the request behind (the retry resumes it, not a second one).
      if (result.errorCode && RESUMABLE_CODES.has(result.errorCode)) {
        pending.current = { ...pending.current, resumable: true };
        setTypeLocked(true);
      } else if (!result.retryable) {
        pending.current = null;
      }
      setError((result.errorCode && INTAKE_ERROR_MESSAGES[result.errorCode]) || INTAKE_ERROR_FALLBACK);
    } finally {
      sending.current = false;
      setInFlight(false);
    }
  }, [authenticatedFetch, bffBaseUrl, effectiveChoice, sessionFileId, sessionId]);

  if (!sessionId || !sessionFileId) return null;

  if (doorOff || sessionsWithDoorOff.has(sessionId)) {
    return (
      <div className={styles.root} data-testid="submit-as-request-action">
        <MessageBar intent="warning" data-testid="submit-as-request-disabled">
          <MessageBarBody>{INTAKE_ERROR_MESSAGES[INTAKE_ERROR.disabled]}</MessageBarBody>
        </MessageBar>
      </div>
    );
  }

  const link = submitted ? buildRecordUrl('sprk_servicerequest', submitted.requestId) : null;

  return (
    <div className={styles.root} data-testid="submit-as-request-action">
      <div className={styles.row}>
        <Button
          className={styles.action}
          appearance="secondary"
          size="small"
          shape="rounded"
          icon={<ArrowRightRegular />}
          iconPosition="after"
          onClick={handleOpen}
          disabled={inFlight}
          data-testid="submit-as-request-button"
        >
          Submit as a request
        </Button>
      </div>

      {submitted ? (
        <MessageBar intent="success" data-testid="submit-as-request-success">
          <MessageBarBody>
            {submitted.requestNumber ? `Request ${submitted.requestNumber} submitted. ` : 'Request submitted. '}
            {link ? (
              <Link href={link} target="_blank" rel="noreferrer" data-testid="submit-as-request-link">
                Open request
              </Link>
            ) : null}
          </MessageBarBody>
        </MessageBar>
      ) : null}

      <Dialog
        open={open}
        onOpenChange={(_event, data) => {
          if (!data.open) handleCancel();
        }}
      >
        <DialogSurface>
          <DialogBody>
            <DialogTitle>Submit for legal review</DialogTitle>
            <DialogContent className={styles.content}>
              {fileName ? (
                <Text className={styles.fileName} data-testid="submit-as-request-file">
                  {fileName}
                </Text>
              ) : null}
              <Field label="Request type">
                <Dropdown
                  value={REQUEST_TYPES.find(t => t.value === effectiveChoice)?.label}
                  selectedOptions={[effectiveChoice]}
                  disabled={inFlight || typeLocked}
                  inlinePopup
                  onOptionSelect={(_event, data) => {
                    const next = REQUEST_TYPES.find(t => t.value === data.optionValue);
                    if (next && (next.value !== 'nda' || ndaAllowed)) setChoice(next.value);
                  }}
                  data-testid="submit-as-request-type"
                >
                  {REQUEST_TYPES.map(t => (
                    <Option key={t.value} value={t.value} disabled={t.value === 'nda' && !ndaAllowed}>
                      {t.label}
                    </Option>
                  ))}
                </Dropdown>
              </Field>
              {error ? (
                <MessageBar intent="error" data-testid="submit-as-request-error">
                  <MessageBarBody>{error}</MessageBarBody>
                </MessageBar>
              ) : null}
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={handleCancel} disabled={inFlight} data-testid="submit-as-request-cancel">
                Cancel
              </Button>
              <Button
                appearance="primary"
                onClick={() => void handleSubmit()}
                disabled={inFlight}
                data-testid="submit-as-request-submit"
              >
                Submit
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </div>
  );
}
