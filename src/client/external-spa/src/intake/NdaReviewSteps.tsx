/**
 * NdaReviewSteps - the two review-path steps of the NDA Assessment wizard (spaarke-intake-pipeline-r1 task 021c-6):
 * "Documents" (choose the files) and "Choose what Legal reviews" (the classified picker).
 *
 * Presentation only. The request, the uploads and the classification are done by `useNdaReviewFlow`, which lives in the wizard
 * so that Back and Next lose nothing; the picker itself is the shared `DocumentSubjectPicker`.
 */
import * as React from 'react';
import {
  Button,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { DocumentSubjectPicker } from '@spaarke/ui-components/components/DocumentSubjectPicker';
import { FileUploadZone, UploadedFileList } from '@spaarke/ui-components/components/FileUpload';
import type { IFileValidationError } from '@spaarke/ui-components/components/FileUpload/fileUploadTypes';
import { MAX_SUBJECT_DOCUMENTS } from '../api/intake-client';
import type { NdaReviewFlow } from './useNdaReviewFlow';

const useStyles = makeStyles({
  stack: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  errors: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalXS },
  muted: { color: tokens.colorNeutralForeground3 },
  attached: { margin: 0, paddingLeft: tokens.spacingHorizontalXL },
});

/** "Documents": add the other party's draft (and anything else Legal should see). Nothing is sent until the next step opens. */
export const NdaDocumentsStep: React.FC<{ flow: NdaReviewFlow }> = ({ flow }) => {
  const s = useStyles();
  const [errors, setErrors] = React.useState<IFileValidationError[]>([]);
  const toSend = flow.files.filter(f => !flow.onRequestIds.has(f.id));
  const attached = flow.files.filter(f => flow.onRequestIds.has(f.id));
  return (
    <div className={s.stack}>
      <Text size={400} weight="semibold">
        Add the other party&rsquo;s draft
      </Text>
      <Text>
        Add the NDA they sent, and anything else Legal should see. On the next step you choose which of these Legal
        reviews (up to {MAX_SUBJECT_DOCUMENTS}). Supported formats: PDF, DOCX, XLSX (max 10 MB each).
      </Text>
      <FileUploadZone
        onFilesAccepted={added => {
          flow.addFiles(added);
          setErrors([]);
        }}
        onValidationErrors={setErrors}
      />
      {errors.length > 0 && (
        <div className={s.errors}>
          {errors.map((e, i) => (
            <MessageBar key={`${e.fileName}-${i}`} intent="warning">
              <MessageBarBody>
                {e.fileName}: {e.reason}
              </MessageBarBody>
            </MessageBar>
          ))}
        </div>
      )}
      {toSend.length > 0 && <UploadedFileList files={toSend} onRemove={flow.removeFile} />}
      {attached.length > 0 && (
        <div>
          <Text className={s.muted}>Already added to your request:</Text>
          <ul className={s.attached}>
            {attached.map(f => (
              <li key={f.id}>{f.name}</li>
            ))}
          </ul>
        </div>
      )}
    </div>
  );
};

/** "Choose what Legal reviews": opening it creates the request (once), uploads the files and classifies them. */
export const NdaPickerStep: React.FC<{ flow: NdaReviewFlow; answersChanged: boolean }> = ({ flow, answersChanged }) => {
  const s = useStyles();
  const { start } = flow;
  React.useEffect(() => {
    start();
  }, [start]);
  return (
    <div className={s.stack}>
      <Text size={400} weight="semibold">
        Choose what Legal reviews
      </Text>
      <Text>
        Tick the NDA (up to {MAX_SUBJECT_DOCUMENTS} files). Files we recognise as an NDA are ticked for you; change that
        if we got it wrong.
      </Text>
      {flow.flowError && (
        <MessageBar intent="error">
          <MessageBarBody>{flow.flowError}</MessageBarBody>
          <MessageBarActions>
            <Button onClick={flow.start}>Try again</Button>
          </MessageBarActions>
        </MessageBar>
      )}
      {answersChanged && (
        <MessageBar intent="warning">
          <MessageBarBody>
            You changed your answers after your request was created, so Legal will see the original answers. Add
            anything that changed in a message on the request once it is sent.
          </MessageBarBody>
        </MessageBar>
      )}
      <DocumentSubjectPicker
        rows={flow.rows}
        selectedIds={flow.selected}
        onSelectionChange={flow.setSelected}
        reasons={flow.reasons}
        onReasonChange={flow.setReason}
        requestTypeLabel="non-disclosure agreement"
        maxSelected={MAX_SUBJECT_DOCUMENTS}
        onRetry={flow.retry}
      />
    </div>
  );
};
