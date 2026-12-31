/**
 * The submit card (spaarke-intake-pipeline-r1 task 044, FR-21): the document's name, the request type, what Submit does, and one Submit.
 *
 * The rules:
 *  - every press sends the card's one key, so a repeat never sends the document twice;
 *  - after an unknown outcome (no answer, a 503, still in progress) the same press can be repeated and the type stays locked, because the same
 *    key with another type is refused;
 *  - a type that cannot be used for this file is unlocked again: Submit waits for the other choice;
 *  - after a success or a final refusal there is no Submit, and focus moves to the answer, because its button is gone.
 * Nothing is sent before the press. Fluent v9 semantic tokens only (ADR-021).
 */
import * as React from 'react';
import {
  Button,
  Field,
  MessageBar,
  MessageBarBody,
  Radio,
  RadioGroup,
  Spinner,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { DocumentRegular, OpenRegular } from '@fluentui/react-icons';
import { useMcpHost } from '../../../shared/mcp/mcpHostContext';
import { useWidgetMcpTransport } from '../../../shared/mcp/widgetMcpTransport';
import {
  NDA,
  SUBMIT_TOOL,
  TEXT,
  UNDECIDED,
  parseSubmit,
  submitArguments,
  type Opening,
  type RequestChoice,
  type SubmitOutcome,
} from './submitData';

const useStyles = makeStyles({
  card: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    outlineStyle: 'none',
  },
  document: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
    fontSize: tokens.fontSizeBase500,
    color: tokens.colorNeutralForeground2,
  },
  name: {
    color: tokens.colorNeutralForeground1,
    overflowWrap: 'anywhere',
  },
  note: {
    color: tokens.colorNeutralForeground2,
  },
  actions: {
    display: 'flex',
    flexWrap: 'wrap',
    gap: tokens.spacingHorizontalS,
  },
});

type Answer = SubmitOutcome & { choice: RequestChoice };

export function SubmitCard({ opening, callTimeoutMs }: { opening: Opening; callTimeoutMs?: number }) {
  const styles = useStyles();
  const { openLink } = useMcpHost();
  const transport = useWidgetMcpTransport({ timeoutMs: callTimeoutMs });
  const [choice, setChoice] = React.useState<RequestChoice>(opening.choice);
  const [busy, setBusy] = React.useState(false);
  const [answer, setAnswer] = React.useState<Answer | null>(null);
  const [linkFailed, setLinkFailed] = React.useState(false);
  // Read at the press, not from the last render: two presses in one frame are one call.
  const pressed = React.useRef(false);
  const mounted = React.useRef(true);
  const answerRef = React.useRef<HTMLDivElement>(null);
  const noteId = React.useId();
  const answerId = React.useId();

  React.useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const over = answer?.status === 'submitted' || answer?.status === 'final';
  React.useEffect(() => {
    if (over) answerRef.current?.focus();
  }, [over]);

  const typeRefused = answer?.status === 'chooseAnother' && answer.choice === choice;
  const locked = busy || answer?.status === 'retry';

  const submit = async () => {
    if (pressed.current) return;
    pressed.current = true;
    setBusy(true);
    const outcome = parseSubmit(await transport.callTool(SUBMIT_TOOL, submitArguments(opening, choice)));
    pressed.current = false;
    if (!mounted.current) return;
    setAnswer({ ...outcome, choice });
    setBusy(false);
  };

  const open = async (link: string) => {
    let opened = false;
    try {
      opened = await openLink(link);
    } catch {
      opened = false;
    }
    if (mounted.current) setLinkFailed(!opened);
  };

  const link = answer?.status === 'submitted' ? answer.link : null;
  return (
    <div className={styles.card}>
      <Text as="h2" size={400} weight="semibold">
        {TEXT.title}
      </Text>
      <div className={styles.document}>
        <DocumentRegular aria-hidden="true" />
        <Text className={styles.name}>{opening.fileName ?? TEXT.noName}</Text>
      </div>

      {over ? null : (
        <>
          <Field label={TEXT.typeLabel} hint={answer?.status === 'retry' ? TEXT.typeLocked : undefined}>
            <RadioGroup
              value={choice}
              disabled={locked}
              onChange={(_, data) => setChoice(data.value === NDA ? NDA : UNDECIDED)}
            >
              {opening.offersNda ? <Radio value={NDA} label={TEXT.nda} /> : null}
              <Radio value={UNDECIDED} label={TEXT.undecided} />
            </RadioGroup>
          </Field>
          <Text id={noteId} className={styles.note}>
            {TEXT.copy}
          </Text>
        </>
      )}

      {answer && !busy ? (
        <div ref={answerRef} tabIndex={-1} className={styles.card}>
          {answer.status === 'submitted' ? (
            <MessageBar intent="success" role="status">
              <MessageBarBody>
                {answer.requestNumber ? `${TEXT.submitted}: ${answer.requestNumber}` : TEXT.submitted}
              </MessageBarBody>
            </MessageBar>
          ) : (
            <MessageBar intent={answer.status === 'final' ? 'error' : 'warning'} role="alert">
              <MessageBarBody id={answerId}>{answer.message}</MessageBarBody>
            </MessageBar>
          )}
        </div>
      ) : null}

      {over ? null : (
        <div className={styles.actions}>
          <Button
            appearance="primary"
            disabledFocusable={busy || typeRefused}
            aria-busy={busy || undefined}
            aria-describedby={typeRefused ? answerId : noteId}
            icon={busy ? <Spinner size="tiny" aria-hidden="true" /> : undefined}
            onClick={() => void submit()}
          >
            {busy ? TEXT.submitting : TEXT.submit}
          </Button>
        </div>
      )}

      {link ? (
        <div className={styles.actions}>
          <Button appearance="secondary" icon={<OpenRegular />} onClick={() => void open(link)}>
            {TEXT.open}
          </Button>
        </div>
      ) : null}
      {linkFailed ? <Text role="status">{TEXT.linkNotOpened}</Text> : null}
    </div>
  );
}
