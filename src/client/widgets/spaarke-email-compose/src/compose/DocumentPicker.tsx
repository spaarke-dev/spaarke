/**
 * The matter-document picker (task 011 D5; spaarkeai-mcp-bff-api-r2 task 040): the UI the composer's Attach > "Link documents" opens.
 *
 * The shared MCP host (`useMcpEmailHostProps`) calls `spaarke_list_documents` for the regarding matter and hands this picker the outcome:
 * the matter's documents, or an error it MUST show (a refused or unanswered list call would otherwise be a menu item that does nothing).
 * The picker lists only what it is handed, so only that matter's documents can be chosen. It resolves the chosen document, or `null`
 * when the user closes it (Cancel, Escape, a click outside).
 *
 * A Fluent dialog (focus is trapped while open and returns to the Attach button when it closes), every row a real button so the list is
 * keyboard operable. Fluent v9 semantic tokens only.
 */
import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  MessageBar,
  MessageBarBody,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import type {
  McpDocumentListOutcome,
  McpMatterDocument,
} from '@spaarke/ui-components/components/EmailComposer/createMcpEmailComposeHandlers';

const useStyles = makeStyles({
  list: {
    listStyleType: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXXS,
    maxHeight: '320px',
    overflowY: 'auto',
  },
  row: {
    width: '100%',
    justifyContent: 'flex-start',
    textAlign: 'start',
    height: 'auto',
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
  },
  rowText: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'flex-start',
    overflowWrap: 'anywhere',
  },
  detail: {
    color: tokens.colorNeutralForeground3,
  },
  reference: {
    display: 'block',
    marginTop: tokens.spacingVerticalXS,
    color: tokens.colorNeutralForeground3,
  },
});

export const PICKER_TITLE = 'Documents on this matter';
export const NO_DOCUMENTS = 'This matter has no documents to attach.';

/** One pending pick: what to show, and how to answer the composer's lookup. */
export interface PickerRequest {
  outcome: McpDocumentListOutcome;
  resolve: (chosen: McpMatterDocument | null) => void;
}

function sizeLabel(bytes: number | undefined): string | undefined {
  if (typeof bytes !== 'number' || !Number.isFinite(bytes) || bytes <= 0) return undefined;
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

function detailOf(doc: McpMatterDocument): string | undefined {
  const parts = [doc.fileType?.trim() || undefined, sizeLabel(doc.sizeBytes)].filter(Boolean);
  return parts.length > 0 ? parts.join(' - ') : undefined;
}

export function DocumentPicker({ request, open }: { request: PickerRequest | null; open: boolean }) {
  const styles = useStyles();
  const outcome = request?.outcome;
  const documents = outcome?.documents;
  const close = (chosen: McpMatterDocument | null) => request?.resolve(chosen);

  return (
    <Dialog open={open} onOpenChange={(_event, data) => (data.open ? undefined : close(null))}>
      <DialogSurface aria-describedby={undefined}>
        <DialogBody>
          <DialogTitle>{PICKER_TITLE}</DialogTitle>
          <DialogContent>
            {outcome && outcome.error !== undefined ? (
              <MessageBar intent="error" role="alert">
                <MessageBarBody>
                  {outcome.error}
                  {outcome.reference ? (
                    <Text size={200} className={styles.reference}>
                      Reference: {outcome.reference}
                    </Text>
                  ) : null}
                </MessageBarBody>
              </MessageBar>
            ) : documents && documents.length === 0 ? (
              <Text>{NO_DOCUMENTS}</Text>
            ) : documents ? (
              <ul className={styles.list} aria-label={PICKER_TITLE}>
                {documents.map(doc => {
                  const detail = detailOf(doc);
                  return (
                    <li key={doc.id}>
                      <Button appearance="subtle" className={styles.row} onClick={() => close(doc)}>
                        <span className={styles.rowText}>
                          <Text>{doc.name}</Text>
                          {detail ? (
                            <Text size={200} className={styles.detail}>
                              {detail}
                            </Text>
                          ) : null}
                        </span>
                      </Button>
                    </li>
                  );
                })}
              </ul>
            ) : null}
          </DialogContent>
          <DialogActions>
            <Button appearance="secondary" onClick={() => close(null)}>
              Cancel
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
