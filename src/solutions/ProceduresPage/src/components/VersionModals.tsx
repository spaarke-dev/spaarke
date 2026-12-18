/**
 * The version dialogs (ebilling-r1 task 196, design note 3.3), all `@spaarke/ui-components` presets (ADR-050):
 *
 * - {@link VersionDatesModal} (`FormModal`): add a version (`POST .../versions`, both dates optional) or change a version's dates
 *   (`PATCH .../versions/{vid}`, with "no end date").
 * - {@link UploadModal} (`FormModal` + `FileUploadZone`): store or replace a Draft version's document (`PUT .../versions/{vid}/file`).
 * - {@link PublishModal} (`FormModal`): publish a Draft version (`POST .../versions/{vid}/publish`), optional "publish from" date; says
 *   existing invoices are not re-checked; a 400 `procedure.publish_invalid` lists the errors grouped by rule, with "Open rules" for a rule
 *   still Proposed (ontology-r1 point 4).
 */

import * as React from 'react';
import { Button, Checkbox, Field, Input, Text, makeStyles, tokens } from '@fluentui/react-components';
import { FileUploadZone, FormModal, type IFileValidationError, type IUploadedFile } from '@spaarke/ui-components';
import { NoticeBar } from './Notices';
import type { FieldError, ProcedureVersionView } from '../services/procedureApi';
import { PUBLISH_NOT_RECHECKED, fieldMessage, groupPublishErrors, windowText, type Notice } from '../services/procedureActions';
import { validDate, type DatesFormValues } from '../services/procedureForm';

const useStyles = makeStyles({
  muted: { color: tokens.colorNeutralForeground3 },
  groups: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
  group: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalXXS },
  list: { margin: 0, paddingLeft: tokens.spacingHorizontalL },
  error: { color: tokens.colorStatusDangerForeground1 },
});

// ─────────────────────────────────────────────────────────────────────────────
// Dates
// ─────────────────────────────────────────────────────────────────────────────

export interface VersionDatesModalProps {
  open: boolean;
  mode: 'add' | 'change';
  /** Change: the version whose dates change. */
  version?: ProcedureVersionView | null;
  busy: boolean;
  fieldErrors: FieldError[];
  notice: Notice | null;
  /** Retry the submit (shown only when the notice offers it). */
  onRetry?: () => void;
  onClose: () => void;
  onSubmit: (values: DatesFormValues) => void;
}

export const VersionDatesModal: React.FC<VersionDatesModalProps> = ({ open, mode, version, busy, fieldErrors, notice, onRetry, onClose, onSubmit }) => {
  const s = useStyles();
  const [values, setValues] = React.useState<DatesFormValues>({ effectiveFrom: '', effectiveTo: '', clearEffectiveTo: false });

  React.useEffect(() => {
    if (open) {
      setValues({ effectiveFrom: version?.effectiveFrom ?? '', effectiveTo: version?.effectiveTo ?? '', clearEffectiveTo: false });
    }
  }, [open, version]);

  const fromOk = validDate(values.effectiveFrom);
  const toOk = values.clearEffectiveTo || validDate(values.effectiveTo);
  const fromMessage = fieldMessage(fieldErrors, 'effectiveFrom') ?? (fromOk ? undefined : 'Enter a date.');
  const toMessage = fieldMessage(fieldErrors, 'effectiveTo') ?? (toOk ? undefined : 'Enter a date.');

  return (
    <FormModal
      open={open}
      onClose={busy ? () => undefined : onClose}
      onSubmit={() => onSubmit(values)}
      title={mode === 'add' ? 'Add version' : `Change dates of version ${version?.versionNumber ?? ''}`}
      size="sm"
      submitLabel={mode === 'add' ? 'Add version' : 'Save dates'}
      submitDisabled={!fromOk || !toOk}
      busy={busy}
    >
      <Text className={s.muted}>
        {mode === 'add'
          ? 'The new version starts as a Draft and copies the rules of the version before it. Both dates are optional on a Draft; the end date is the first day it no longer applies.'
          : `Now ${version ? windowText(version) : ''}. The end date is the first day the version no longer applies. Versions in force never overlap.`}
      </Text>
      <Field label="Effective from" validationState={fromMessage ? 'error' : 'none'} validationMessage={fromMessage}>
        <Input type="date" value={values.effectiveFrom} onChange={(_, d) => setValues(v => ({ ...v, effectiveFrom: d.value }))} data-testid="dates-from" />
      </Field>
      <Field label="Effective to" validationState={toMessage ? 'error' : 'none'} validationMessage={toMessage}>
        <Input
          type="date"
          value={values.clearEffectiveTo ? '' : values.effectiveTo}
          disabled={values.clearEffectiveTo}
          onChange={(_, d) => setValues(v => ({ ...v, effectiveTo: d.value }))}
          data-testid="dates-to"
        />
      </Field>
      {mode === 'change' && version?.effectiveTo && (
        <Checkbox
          label="No end date"
          checked={values.clearEffectiveTo}
          onChange={(_, d) => setValues(v => ({ ...v, clearEffectiveTo: d.checked === true }))}
        />
      )}
      {notice && <NoticeBar notice={notice} onRetry={onRetry} hideFieldErrors />}
    </FormModal>
  );
};

// ─────────────────────────────────────────────────────────────────────────────
// Upload
// ─────────────────────────────────────────────────────────────────────────────

/** The extensions the server stores with a known type (`RuleSetService.MimeTypeOf`). The size limit is the server's (413 says it). */
export const DOCUMENT_EXTENSIONS = ['.pdf', '.docx', '.xlsx', '.txt'];
const NO_CLIENT_SIZE_LIMIT = 2 * 1024 * 1024 * 1024;

export interface UploadModalProps {
  open: boolean;
  version: ProcedureVersionView | null;
  busy: boolean;
  notice: Notice | null;
  /** Retry the submit (shown only when the notice offers it). */
  onRetry?: () => void;
  onClose: () => void;
  onUpload: (file: File) => void;
}

export const UploadModal: React.FC<UploadModalProps> = ({ open, version, busy, notice, onRetry, onClose, onUpload }) => {
  const s = useStyles();
  const [file, setFile] = React.useState<IUploadedFile | null>(null);
  const [errors, setErrors] = React.useState<IFileValidationError[]>([]);

  React.useEffect(() => {
    if (open) {
      setFile(null);
      setErrors([]);
    }
  }, [open]);

  return (
    <FormModal
      open={open}
      onClose={busy ? () => undefined : onClose}
      onSubmit={() => file && onUpload(file.file)}
      title={`${version?.fileId ? 'Replace' : 'Upload'} the document of version ${version?.versionNumber ?? ''}`}
      size="sm"
      submitLabel={busy ? 'Uploading…' : 'Upload'}
      submitDisabled={!file}
      busy={busy}
    >
      {version?.fileId && (
        <Text className={s.muted}>
          The new file replaces {version.fileName ?? 'the current document'}. If rules were drafted from it, drafting can be started again.
        </Text>
      )}
      <FileUploadZone
        onFilesAccepted={files => {
          setFile(files[files.length - 1] ?? null);
          setErrors([]);
        }}
        onValidationErrors={setErrors}
        validationConfig={{ acceptedExtensions: DOCUMENT_EXTENSIONS, maxFileSizeBytes: NO_CLIENT_SIZE_LIMIT }}
        disabled={busy}
      />
      {file && <Text data-testid="upload-chosen">Chosen: {file.name}</Text>}
      {errors.map(e => (
        <Text key={e.fileName} className={s.error} role="alert">
          {e.fileName}: {e.reason}
        </Text>
      ))}
      {notice && <NoticeBar notice={notice} onRetry={onRetry} />}
    </FormModal>
  );
};

// ─────────────────────────────────────────────────────────────────────────────
// Publish
// ─────────────────────────────────────────────────────────────────────────────

export interface PublishModalProps {
  open: boolean;
  version: ProcedureVersionView | null;
  busy: boolean;
  fieldErrors: FieldError[];
  notice: Notice | null;
  /** Retry the submit (shown only when the notice offers it). */
  onRetry?: () => void;
  onClose: () => void;
  /** `effectiveFrom` null: the version's own effective-from. */
  onPublish: (effectiveFrom: string | null) => void;
  onOpenRules?: () => void;
}

export const PublishModal: React.FC<PublishModalProps> = ({ open, version, busy, fieldErrors, notice, onRetry, onClose, onPublish, onOpenRules }) => {
  const s = useStyles();
  const [date, setDate] = React.useState('');

  React.useEffect(() => {
    if (open) setDate('');
  }, [open]);

  const valid = validDate(date);
  const groups = groupPublishErrors(fieldErrors);
  return (
    <FormModal
      open={open}
      onClose={busy ? () => undefined : onClose}
      onSubmit={() => onPublish(date || null)}
      title={`Publish version ${version?.versionNumber ?? ''}`}
      size="sm"
      submitLabel="Publish"
      submitDisabled={!valid}
      busy={busy}
    >
      <Text>
        Publishing puts this version and its accepted rules in force{version?.effectiveFrom ? ` from ${version.effectiveFrom}` : ''}. The version
        in force before it ends on that date. A published version cannot go back to Draft.
      </Text>
      <Text weight="semibold" data-testid="publish-not-rechecked">
        {PUBLISH_NOT_RECHECKED}
      </Text>
      <Field
        label="Publish from"
        hint="Leave blank to use the version's own effective-from date."
        validationState={valid ? 'none' : 'error'}
        validationMessage={valid ? undefined : 'Enter a date.'}
      >
        <Input type="date" value={date} onChange={(_, d) => setDate(d.value)} data-testid="publish-date" />
      </Field>
      {notice && <NoticeBar notice={notice} onRetry={onRetry} hideFieldErrors />}
      {groups.length > 0 && (
        <div className={s.groups} data-testid="publish-errors">
          {groups.map((g, i) => (
            <div key={`${g.rule ?? 'version'}-${i}`} className={s.group}>
              <Text weight="semibold">{g.rule ?? 'This version'}</Text>
              <ul className={s.list}>
                {g.messages.map((m, j) => (
                  <li key={j}>{m}</li>
                ))}
              </ul>
              {g.proposed && onOpenRules && (
                <div>
                  <Button size="small" onClick={onOpenRules}>
                    Open rules
                  </Button>
                </div>
              )}
            </div>
          ))}
        </div>
      )}
    </FormModal>
  );
};
