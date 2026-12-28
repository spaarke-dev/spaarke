/**
 * The version dialogs (ebilling-r1 task 196, design note 3.3), all `@spaarke/ui-components` presets (ADR-050):
 *
 * - {@link VersionDatesModal} (`FormModal`): add a version (`POST .../versions`, both dates optional) or change a version's dates
 *   (`PATCH .../versions/{vid}`, with "no end date").
 * - {@link UploadModal} (`FormModal` + `FileUploadZone`): store or replace a Draft version's document (`PUT .../versions/{vid}/file`).
 * - {@link RateImportModal} (`FormModal` + `FileUploadZone`): import a rate workbook into a Draft version of a Rate card Procedure
 *   (`POST /api/finance/ratecards/import`, #4465); a refused workbook lists its rows.
 * - {@link PublishModal} (`FormModal`): publish a Draft version (`POST .../versions/{vid}/publish`), optional "publish from" date; says
 *   existing invoices are not re-checked; a 400 `procedure.publish_invalid` lists the errors grouped by rule, with "Open rules" for a rule
 *   still Proposed (ontology-r1 point 4). On a Rate card Procedure it warns about Draft rates left out, and is off until the version has
 *   published rates; when some rates are hidden from the caller it says the server checks them, and stays on (#4465). It also names the version's document,
 *   which may be the workbook of other rates (#4602).
 */

import * as React from 'react';
import { Button, Checkbox, Field, Input, Link, MessageBar, MessageBarBody, Text, makeStyles, tokens } from '@fluentui/react-components';
import { FileUploadZone, FormModal, type IFileValidationError, type IUploadedFile } from '@spaarke/ui-components';
import { NoticeBar } from './Notices';
import type { FieldError, ProcedureVersionView, RateRowError } from '../services/procedureApi';
import {
  NO_RATES_CHECK,
  PUBLISH_NOT_RECHECKED,
  PUBLISH_RATES_FIRST,
  PUBLISH_RATES_HIDDEN,
  RATE_NAME_MAX,
  checkDocumentLine,
  defaultRateName,
  dialogRetryAction,
  draftLeftOutLine,
  fieldMessage,
  groupPublishErrors,
  rateNameProblem,
  rowErrorText,
  windowText,
  type Notice,
  type PublishRatesCheck,
} from '../services/procedureActions';
import { validDate, type DatesFormValues } from '../services/procedureForm';

const useStyles = makeStyles({
  muted: { color: tokens.colorNeutralForeground3 },
  groups: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
  group: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalXXS },
  list: { margin: 0, paddingLeft: tokens.spacingHorizontalL },
  error: { color: tokens.colorStatusDangerForeground1 },
  line: { display: 'block' },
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
  const submit = () => {
    if (fromOk && toOk) onSubmit(values);
  };
  const toMessage = fieldMessage(fieldErrors, 'effectiveTo') ?? (toOk ? undefined : 'Enter a date.');

  return (
    <FormModal
      open={open}
      onClose={busy ? () => undefined : onClose}
      onSubmit={submit}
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
      {notice && <NoticeBar notice={notice} onRetry={dialogRetryAction(notice, busy ? undefined : onRetry, submit)} hideFieldErrors />}
    </FormModal>
  );
};

// ─────────────────────────────────────────────────────────────────────────────
// Upload
// ─────────────────────────────────────────────────────────────────────────────

/** The extensions the server stores with a known type (`RuleSetService.MimeTypeOf`). The size limit is the server's (413 says it), so none is shown. */
export const DOCUMENT_EXTENSIONS = ['.pdf', '.docx', '.xlsx', '.txt'];
export const RATE_WORKBOOK_EXTENSIONS = ['.xlsx'];
const NO_CLIENT_SIZE_LIMIT = Infinity;

export interface UploadModalProps {
  open: boolean;
  version: ProcedureVersionView | null;
  busy: boolean;
  notice: Notice | null;
  /** Retry the submit (shown only when the notice offers it). */
  onRetry?: () => void;
  onClose: () => void;
  /** A file was chosen: the answer about the file before it no longer applies. */
  onFileChosen: () => void;
  onUpload: (file: File) => void;
}

export const UploadModal: React.FC<UploadModalProps> = ({ open, version, busy, notice, onRetry, onClose, onFileChosen, onUpload }) => {
  const s = useStyles();
  const [file, setFile] = React.useState<IUploadedFile | null>(null);
  const [errors, setErrors] = React.useState<IFileValidationError[]>([]);

  React.useEffect(() => {
    if (open) {
      setFile(null);
      setErrors([]);
    }
  }, [open]);

  const submit = () => {
    if (file) onUpload(file.file);
  };

  return (
    <FormModal
      open={open}
      onClose={busy ? () => undefined : onClose}
      onSubmit={submit}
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
          onFileChosen();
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
      {notice && <NoticeBar notice={notice} onRetry={dialogRetryAction(notice, busy ? undefined : onRetry, submit)} />}
    </FormModal>
  );
};

// ─────────────────────────────────────────────────────────────────────────────
// Import rates
// ─────────────────────────────────────────────────────────────────────────────

export interface RateImportModalProps {
  open: boolean;
  version: ProcedureVersionView | null;
  busy: boolean;
  /** The rows of a refused workbook. */
  rowErrors: RateRowError[];
  notice: Notice | null;
  /** Retry the submit (shown only when the notice offers it). */
  onRetry?: () => void;
  onClose: () => void;
  /** A file was chosen: the answer about the file before it no longer applies. */
  onFileChosen: () => void;
  onImport: (name: string, file: File) => void;
  onDownloadTemplate: () => void;
}

export const RateImportModal: React.FC<RateImportModalProps> = ({
  open, version, busy, rowErrors, notice, onRetry, onClose, onFileChosen, onImport, onDownloadTemplate,
}) => {
  const s = useStyles();
  const [file, setFile] = React.useState<IUploadedFile | null>(null);
  const [name, setName] = React.useState('');
  const [errors, setErrors] = React.useState<IFileValidationError[]>([]);
  // The name last offered from a file name: it is replaced by the next file's; a name the admin typed is kept.
  const offered = React.useRef('');

  React.useEffect(() => {
    if (open) {
      setFile(null);
      setName('');
      setErrors([]);
      offered.current = '';
    }
  }, [open]);

  const problem = rateNameProblem(name);
  const shownProblem = file || name ? problem : undefined;
  const submit = () => {
    if (file && !problem) onImport(name.trim(), file.file);
  };

  return (
    <FormModal
      open={open}
      onClose={busy ? () => undefined : onClose}
      onSubmit={submit}
      title={`Import rates into version ${version?.versionNumber ?? ''}`}
      size="sm"
      submitLabel={busy ? 'Importing…' : 'Import rates'}
      submitDisabled={!file || !!problem}
      busy={busy}
    >
      <Text className={s.muted}>
        The rates are saved as a draft, and the workbook becomes the document of this version.
      </Text>
      <div>
        <Link as="button" onClick={onDownloadTemplate} data-testid="rates-template">
          Download the template
        </Link>
      </div>
      <FileUploadZone
        onFilesAccepted={files => {
          // The zone calls this only with at least one file.
          const chosen = files[files.length - 1];
          setFile(chosen);
          setErrors([]);
          onFileChosen();
          const before = offered.current;
          const next = defaultRateName(chosen.name);
          offered.current = next;
          setName(prev => (prev.trim() === '' || prev === before ? next : prev));
        }}
        onValidationErrors={setErrors}
        validationConfig={{ acceptedExtensions: RATE_WORKBOOK_EXTENSIONS, maxFileSizeBytes: NO_CLIENT_SIZE_LIMIT }}
        disabled={busy}
      />
      {file && <Text data-testid="rates-chosen">Chosen: {file.name}</Text>}
      {errors.map(e => (
        <Text key={e.fileName} className={s.error} role="alert">
          {e.fileName}: {e.reason}
        </Text>
      ))}
      <Field label="Name" required validationState={shownProblem ? 'error' : 'none'} validationMessage={shownProblem}>
        <Input value={name} maxLength={RATE_NAME_MAX} disabled={busy} onChange={(_, d) => setName(d.value)} data-testid="rates-name" />
      </Field>
      {notice && <NoticeBar notice={notice} onRetry={dialogRetryAction(notice, busy ? undefined : onRetry, submit)} hideFieldErrors />}
      {rowErrors.length > 0 && (
        <ul className={s.list} data-testid="rates-row-errors">
          {rowErrors.map((e, i) => (
            <li key={i}>{rowErrorText(e)}</li>
          ))}
        </ul>
      )}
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
  /** The version's rates, on a Rate card Procedure (`publishRatesCheck`). */
  rates?: PublishRatesCheck;
}

export const PublishModal: React.FC<PublishModalProps> = ({
  open, version, busy, fieldErrors, notice, onRetry, onClose, onPublish, onOpenRules, rates = NO_RATES_CHECK,
}) => {
  const s = useStyles();
  const [date, setDate] = React.useState('');

  React.useEffect(() => {
    if (open) setDate('');
  }, [open]);

  const valid = validDate(date);
  const groups = groupPublishErrors(fieldErrors);
  const submit = () => {
    if (valid && !rates.ratesMissing) onPublish(date || null);
  };
  return (
    <FormModal
      open={open}
      onClose={busy ? () => undefined : onClose}
      onSubmit={submit}
      title={`Publish version ${version?.versionNumber ?? ''}`}
      size="sm"
      submitLabel="Publish"
      submitDisabled={!valid || rates.ratesMissing}
      busy={busy}
    >
      <Text>
        Publishing puts this version and its accepted rules in force{version?.effectiveFrom ? ` from ${version.effectiveFrom}` : ''}. The version
        in force before it ends on that date. A published version cannot go back to Draft.
      </Text>
      <Text weight="semibold" data-testid="publish-not-rechecked">
        {PUBLISH_NOT_RECHECKED}
      </Text>
      {rates.hidden && (
        <MessageBar intent="info" layout="multiline" data-testid="publish-rates-hidden">
          <MessageBarBody>{PUBLISH_RATES_HIDDEN}</MessageBarBody>
        </MessageBar>
      )}
      {rates.ratesMissing && (
        <MessageBar intent="warning" layout="multiline" data-testid="publish-rates-missing">
          <MessageBarBody>{PUBLISH_RATES_FIRST}</MessageBarBody>
        </MessageBar>
      )}
      {rates.draftNames.length > 0 && (
        <MessageBar intent="warning" layout="multiline" data-testid="publish-draft-rates">
          <MessageBarBody>
            {rates.draftNames.map((n, i) => (
              <span key={i} className={s.line}>
                {draftLeftOutLine(n)}
              </span>
            ))}
          </MessageBarBody>
        </MessageBar>
      )}
      {rates.document && !rates.ratesMissing && (
        <MessageBar intent="info" layout="multiline" data-testid="publish-check-document">
          <MessageBarBody>{checkDocumentLine(rates.document)}</MessageBarBody>
        </MessageBar>
      )}
      <Field
        label="Publish from"
        hint="Leave blank to use the version's own effective-from date."
        validationState={valid ? 'none' : 'error'}
        validationMessage={valid ? undefined : 'Enter a date.'}
      >
        <Input type="date" value={date} onChange={(_, d) => setDate(d.value)} data-testid="publish-date" />
      </Field>
      {notice && <NoticeBar notice={notice} onRetry={dialogRetryAction(notice, busy ? undefined : onRetry, submit)} hideFieldErrors />}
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
