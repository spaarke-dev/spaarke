/**
 * EventsCalendar — the Events list of a record, for the Secure Project Workspace SPA.
 *
 * Displays the events of a record, soonest due first, as ONE list on the shared grid (R4 D-25, #2960; R4 task 012, owner 2026-11-14: "we
 * only want Events (which allow for an event type of 'Task')"; external users work only with sprk_event). Every event has a
 * type (owner Q-2, task 015): the row shows its name, status and due date (the opened event shows the type, priority, assignee and description). A caller who
 * may create adds an event via an inline dialog: Title, Event Type (required; exactly the BFF's `creatableEventTypes`), Due Date
 * (required when the chosen type says so), Priority, Assigned To (the record's assignable people) and Description.
 * View Only users see a read-only list.
 *
 * THE GRID. `<ExternalDataGrid configId={RECORD_EVENTS_GRID}>`: the columns and their fixed widths, resize, sort, ellipsis with
 * a tooltip, the loading, empty and incomplete-list states come from the "External record events" grid configuration
 * (`config/external-record-events.gridconfiguration.json`; its id must be in the BFF's `OutsideCounselGridConfigurationIds`). The
 * rows are the events route's DTOs (the grid's `rowSource` is that read) and `sprk_event` has no external module, so the grid's
 * column metadata is the host's (`api/hostGridMetadata.ts`, typed against the DTO). Status and Due are drawn by the SPA
 * (`events/eventGridRows.tsx`, which also draws Type, Priority and Added when a configuration lists them); Delete is a row
 * action. The DEFAULT layout is three columns, Event, Status and Due, plus the Delete column (owner decision 2026-12-06): the
 * list sits in the record's narrow right column, where the table gets 295-326 px and these four columns need 345 (so it still
 * scrolls sideways; the layout is the owner's open choice, see the config description). Type, Priority, Assigned to, Description and
 * Added are not in it (the shared grid has no column chooser); the opened event shows every one of them.
 *
 * Props:
 *   projectId   — Dataverse GUID of the record whose events to list: a sprk_project unless `root` says otherwise
 *   root        — which kind of record that is (task 057): 'projects' (default), 'matters' or 'workassignments'. Reads
 *                 GET /api/v1/external/{root}/{id}/events; Create posts to the same record's route (`createRootEvent`,
 *                 R4 task 006 - every root has one since task 002).
 *   recordTitle — the title of that record ("Matter MAT-001"): names the Regarding value of an event opened from a row.
 *   accessLevel — The caller's `/me` level, passed only for a record `/me` carries a level for (a project): for a caller
 *                 without `writeAccessPerRecord` it must allow create AND agree with the list's `canCreate`. Without one,
 *                 the list's `canCreate` decides and a missing one is "cannot" (FR-06; `createRightOf`, in the record
 *                 template and on the project page alike, D-9).
 *   onCreateActionChange — record template only: the section's Add event is the entry point (tasks 009 / 012); without
 *                 it this list keeps its own Create Event button.
 *   caller      — The signed-in principal (task 054, FR-26): an event the caller CREATED shows Delete (asks first;
 *                 a refusal shows an error and the event stays). Independent of accessLevel; none without `caller`.
 *
 * ADD EVENT IS OFFERED only when the list's create right is true AND `creatableEventTypes` names at least one type (task
 * 015, 014 K3): the right and the rule live in `recordAccess.ts` (`addEventRightOf`). A create posts the new shape and the list
 * then RE-READS (the grid clears and reads page 1 again; a failed re-read shows the error bar, not the old rows): the POST's returned row carries no formatted names and no rights.
 *
 * OPENING A ROW (task 015). Inside a record template (a child-record opener exists), the event's title is a link-style button
 * that opens the event as a child record over the record, from THIS row's data (a seed): the child does not read
 * `GET /events/{id}`, because a multi-parent event can be in a readable list yet 404 there (014 review K5). Its Refresh re-reads
 * this list and finds the row by id; a row no longer listed is the not-found state. Outside a template, and inside a child
 * record (no opener), the title link opens nothing (the grid always draws the name as a link, and its own default, Xrm
 * navigation, must not run in this Xrm-free host).
 *
 * ADR-021: All styles use Fluent UI v9 makeStyles + tokens. No hard-coded colors.
 * ADR-022: React 18 component (bundled, not platform-provided).
 */

import * as React from 'react';
import {
  makeStyles,
  tokens,
  Text,
  Button,
  Field,
  Input,
  Select,
  Textarea,
  MessageBar,
  MessageBarBody,
  MessageBarActions,
} from '@fluentui/react-components';
import { AddRegular, CalendarEmptyRegular, DeleteRegular } from '@fluentui/react-icons';
import { EmptyState } from '@spaarke/ui-components/components/EmptyState';
import { FormModal } from '@spaarke/ui-components/components/SprkModal';
import {
  getRootEvents,
  createRootEvent,
  deleteOwnEvent,
  ODataEvent,
  ODataEventRegarding,
  CreateEventPayload,
  CreatableEventType,
  EVENTS_ROOT_NOUN,
  type EventsRoot,
} from '../api/web-api-client';
import { rowDeleteAllowed, type CallerIdentity } from '../api/delete-own';
import { useDeleteOwn, DeleteOwnConfirm, DeleteFailureNotice } from './DeleteOwn';
import { useChildDialog, useOfferCreateAction, type CreateActionReporter } from './createAction';
import { useChildRecordOpener } from './record/childRecord';
import { addEventRightOf, levelVerdictOf, listCreateRightOf } from './record/recordAccess';
import { RecordNotFoundError } from './record/recordReads';
import { eventsRootOfRegarding, toEventDetailRecord } from './events/eventDetail';
import { DEFAULT_EVENT_PRIORITY, EVENT_PRIORITY_OPTIONS } from './events/eventFields';
import { EVENT_COLUMN_RENDERERS, eventGridRowOf, eventOfRow, eventRowDeleteVisible } from './events/eventGridRows';
import { useChildRecordRowTags } from './record/useChildRecordRowTags';
import { gridDataverseClient } from '../services/gridDataverseClient';
import { ExternalDataGrid } from '../widgets/ExternalDataGrid';
import { useAmbientTheme } from '../widgets/useAmbientTheme';
import { useGridSettings } from '../widgets/useGridSettings';
import { useAssignablePeople } from './events/useAssignablePeople';
import { BffAccessState, accessFailureOf, type BffAccessFailure } from './auth/BffAccessState';
import { AccessLevel, ApiError } from '../types';
import { problemMessage } from '../auth/bff-client';

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
  },
  // The list: its heading (with its own create button outside the record template) and the grid.
  group: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
  },
  toolbar: {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
    justifyContent: 'space-between',
    paddingBottom: tokens.spacingVerticalS,
  },
  toolbarTitle: {
    color: tokens.colorNeutralForeground1,
  },
  // The shared EmptyState leaves the icon's colour to its caller (R4 task 024, FR-17).
  emptyIcon: {
    color: tokens.colorNeutralForeground4,
  },
  // The shared grid fills its parent (height 100%, its rows scroll inside). A list in a record card has no height of its own,
  // so this host gives the grid a ceiling: with a few rows the grid is as tall as its rows, with many it scrolls.
  gridHost: {
    display: 'flex',
    flexDirection: 'column',
    width: '100%',
    minWidth: 0,
    maxHeight: 'min(70vh, 720px)',
  },
  errorBar: {
    marginBottom: tokens.spacingVerticalS,
  },
  // Dialog form layout
  dialogForm: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    paddingTop: tokens.spacingVerticalS,
  },
});

/** The words of the one create dialog and its button. */
const CREATE_TEXT = {
  title: 'Create Event',
  create: 'Create Event',
  required: 'Event title is required.',
  placeholder: 'Enter event title',
} as const;

/** The longest description the BFF accepts. */
const DESCRIPTION_MAX = 2000;

// ---------------------------------------------------------------------------
// Sub-component: Create Event dialog
// ---------------------------------------------------------------------------

interface CreateEventDialogProps {
  /** Which kind of record the event is created under, and its id (POST /api/v1/external/{root}/{id}/events). */
  root: EventsRoot;
  recordId: string;
  /** The event types the caller may pick: exactly the list's `creatableEventTypes` (never a client list). */
  eventTypes: readonly CreatableEventType[];
  open: boolean;
  /** A new value per opening, so the people list is asked again each time. */
  opening: number;
  onClose: () => void;
  /** The create answered 2xx: the list re-reads (the returned row has no names or rights, so it is not inserted). */
  onCreated: () => void;
  /** Called with `true` while the create is in flight and `false` otherwise (and on unmount), so a host can hold. */
  onBusyChange?: (busy: boolean) => void;
}

const CreateEventDialog: React.FC<CreateEventDialogProps> = ({
  root,
  recordId,
  eventTypes,
  open,
  opening,
  onClose,
  onCreated,
  onBusyChange,
}) => {
  const styles = useStyles();
  const text = CREATE_TEXT;

  const [title, setTitle] = React.useState<string>('');
  const [typeId, setTypeId] = React.useState<string>('');
  const [dueDate, setDueDate] = React.useState<string>('');
  const [priority, setPriority] = React.useState<string>(String(DEFAULT_EVENT_PRIORITY));
  const [assignee, setAssignee] = React.useState<string>('');
  const [description, setDescription] = React.useState<string>('');
  const [submitting, setSubmitting] = React.useState<boolean>(false);
  const [submitError, setSubmitError] = React.useState<string | null>(null);

  // Validation state
  const [titleError, setTitleError] = React.useState<string>('');

  // The record template holds browsing, Close and Refresh while the post is in flight (task 004). The latest callback is
  // read through a ref so a new function identity never re-fires the effect, and unmount always reports "not busy".
  const onBusyChangeRef = React.useRef(onBusyChange);
  onBusyChangeRef.current = onBusyChange;
  React.useEffect(() => {
    onBusyChangeRef.current?.(submitting);
  }, [submitting]);
  React.useEffect(
    () => () => {
      onBusyChangeRef.current?.(false);
    },
    []
  );

  // Reset form when dialog opens
  React.useEffect(() => {
    if (open) {
      setTitle('');
      setTypeId('');
      setDueDate('');
      setPriority(String(DEFAULT_EVENT_PRIORITY));
      setAssignee('');
      setDescription('');
      setSubmitting(false);
      setSubmitError(null);
      setTitleError('');
    }
  }, [open]);

  // Assigned To: the record's assignable people, asked when the dialog opens (never before). A failed read hides the field
  // and says so; it never blocks the create (FR-37).
  const people = useAssignablePeople(root, recordId, open, opening);
  const showAssignee = people.status === 'ready' && people.people.length > 0;

  // A chosen type the list no longer offers (it was re-read) is no choice at all: never posts a type the BFF did not name.
  const chosenType = eventTypes.find(t => t.id === typeId);
  const dueRequired = chosenType?.requiresDueDate === true;
  const dueMissing = dueRequired && !dueDate;
  const ready = !!title.trim() && !!chosenType && !dueMissing;

  const validate = (): boolean => {
    if (!title.trim()) {
      setTitleError(text.required);
      return false;
    }
    setTitleError('');
    return !!chosenType && !dueMissing;
  };

  const handleSubmit = async () => {
    if (!validate() || !chosenType) return;

    setSubmitting(true);
    setSubmitError(null);

    try {
      const payload: CreateEventPayload = {
        sprk_name: title.trim(),
        eventTypeId: chosenType.id,
        sprk_priority: Number(priority),
        // Task 098: the date input's own "yyyy-MM-dd" — the column is Date Only and Dataverse refuses a timestamp
        // (the former toISOString() also turned the picked day into a UTC instant).
        ...(dueDate ? { sprk_duedate: dueDate } : {}),
        ...(description.trim() ? { sprk_description: description.trim() } : {}),
        ...(showAssignee && assignee ? { assignedToContactId: assignee } : {}),
        // sprk_status omitted: the BFF creates the event Open (statuscode 659490001) — task 097 review F9.
        // The parent comes from the route (task 006); `createRootEvent` keeps the project route's body as it was.
      };

      await createRootEvent(root, recordId, payload);
      onCreated();
      onClose();
    } catch (err) {
      if (err instanceof ApiError) {
        // The server's own message for a 400 (a stable `errorCode` per field); the generic line only when it wrote none.
        setSubmitError(problemMessage(err, `Failed to create event: ${err.message}`));
      } else {
        setSubmitError('An unexpected error occurred. Please try again.');
      }
    } finally {
      setSubmitting(false);
    }
  };

  // Never closes mid-post (Cancel and the FormModal's busy state already refuse it; the × and Esc route here too).
  const handleClose = () => {
    if (submitting) return;
    onClose();
  };

  // A FormModal (task 004, FR-03): Cancel in the left footer slot, Create Event on the right. Esc does nothing (modal
  // standard: an explicit dialog keeps a draft).
  return (
    <FormModal
      open={open}
      onClose={handleClose}
      onSubmit={() => void handleSubmit()}
      title={text.title}
      submitLabel={submitting ? 'Creating...' : text.create}
      submitDisabled={!ready}
      busy={submitting}
    >
      <div className={styles.dialogForm}>
        {/* Submit error */}
        {submitError && (
          <MessageBar intent="error" className={styles.errorBar}>
            <MessageBarBody>{submitError}</MessageBarBody>
          </MessageBar>
        )}

        {/* Title (required) */}
        <Field
          label="Title"
          required
          validationMessage={titleError || undefined}
          validationState={titleError ? 'error' : 'none'}
        >
          <Input
            value={title}
            onChange={(_ev, data) => setTitle(data.value)}
            placeholder={text.placeholder}
            disabled={submitting}
            maxLength={200}
          />
        </Field>

        {/* Event Type (required): exactly the BFF's `creatableEventTypes`, no client list, no id literal. */}
        <Field label="Event Type" required>
          <Select value={typeId} onChange={(_ev, data) => setTypeId(data.value)} disabled={submitting}>
            <option value="">Select a type</option>
            {eventTypes.map(t => (
              <option key={t.id} value={t.id}>
                {t.name}
              </option>
            ))}
          </Select>
        </Field>

        {/* Due date: required when the chosen type says so. */}
        <Field
          label="Due Date"
          required={dueRequired}
          validationMessage={
            dueMissing ? `A due date is required for ${chosenType?.name ?? 'this'} events.` : undefined
          }
          validationState={dueMissing ? 'error' : 'none'}
        >
          <Input type="date" value={dueDate} onChange={(_ev, data) => setDueDate(data.value)} disabled={submitting} />
        </Field>

        <Field label="Priority">
          <Select value={priority} onChange={(_ev, data) => setPriority(data.value)} disabled={submitting}>
            {EVENT_PRIORITY_OPTIONS.map(o => (
              <option key={o.value} value={String(o.value)}>
                {o.label}
              </option>
            ))}
          </Select>
        </Field>

        {/* Assigned To: only the people the BFF lists for this record, "Me" first; nobody by default. */}
        {showAssignee && people.status === 'ready' && (
          <Field label="Assigned To">
            <Select value={assignee} onChange={(_ev, data) => setAssignee(data.value)} disabled={submitting}>
              <option value="">Nobody</option>
              {people.people.map(p => (
                <option key={p.contactId} value={p.contactId}>
                  {p.isMe ? `${p.name} (Me)` : p.name}
                </option>
              ))}
            </Select>
          </Field>
        )}
        {people.status === 'failed' && (
          <Text size={200} data-testid="event-assignee-unavailable">
            The people you can assign this to could not be loaded, so Assigned To is not shown. You can still create the
            event.
          </Text>
        )}

        <Field label="Description">
          <Textarea
            value={description}
            onChange={(_ev, data) => setDescription(data.value)}
            maxLength={DESCRIPTION_MAX}
            resize="vertical"
            disabled={submitting}
          />
        </Field>
      </div>
    </FormModal>
  );
};

// ---------------------------------------------------------------------------
// Main component: EventsCalendar
// ---------------------------------------------------------------------------

export interface EventsCalendarProps {
  /** Dataverse GUID of the record whose events to list (a sprk_project unless `root` says otherwise). */
  projectId: string;
  /** Which kind of record `projectId` is (task 057). Defaults to a project. */
  root?: EventsRoot;
  /**
   * The title of that record ("Matter MAT-001", task 015): what an event opened from a row names as its Regarding record.
   * Absent = the record is named by its kind ("matter").
   */
  recordTitle?: string;
  /**
   * The caller's `/me` level for this record. A level DECIDES a create only for a project caller without
   * `writeAccessPerRecord`: pass it for that case and omit it otherwise. A matter or work assignment never passes one
   * (its `/me` `records` level is display only, task 011): Add event follows the list's `canCreate` and its
   * `creatableEventTypes` (task 006 / 015).
   */
  accessLevel?: AccessLevel;
  /**
   * The caller's write access is decided per record (`/me` `writeAccessPerRecord`, task 036 fix round 1): "create" then
   * follows the BFF's `canCreate` on the project's event list instead of `accessLevel`.
   */
  writeAccessPerRecord?: boolean;
  /** The signed-in principal. With it, events the caller created show Delete (task 054); without it, none do. */
  caller?: CallerIdentity | null;
  /**
   * Record template only (task 004, FR-03; task 009). When given, the Add event in the section's header is the entry
   * point: this list shows no "Create Event" button of its own, offers its action through this callback (shown exactly
   * when its own button would have been) and renders the create dialog itself, so the dialog is a descendant of the host.
   * Omit it everywhere else (the project page keeps its button).
   */
  onCreateActionChange?: CreateActionReporter;
  /**
   * Called with `true` while a create is in flight and `false` otherwise (and on unmount), so the host can hold. The list
   * has one create dialog (task 012), so one flag.
   */
  onBusyChange?: (busy: boolean) => void;
}

/**
 * The `sprk_gridconfiguration` record the record Events list renders with ("External record events": Event, Status, Due;
 * `config/external-record-events.gridconfiguration.json`). The ONE place the SPA names it.
 */
export const RECORD_EVENTS_GRID = '2783b41c-d54c-43e2-82f4-52d2d18ca5fa';

/** The grid's props read off the wrapper (`typeof` is the one non-JSX use the grid guard allows). */
type EventsRowSource = NonNullable<React.ComponentProps<typeof ExternalDataGrid>['rowSource']>;
type EventsRecordOpen = NonNullable<React.ComponentProps<typeof ExternalDataGrid>['onRecordOpen']>;
type EventsRecordAction = NonNullable<React.ComponentProps<typeof ExternalDataGrid>['onRecordAction']>;

/** The grid's noun for its rows (its incomplete-list notice says "only 1 event could be shown"). */
const EVENT_NOUN = { one: 'event', other: 'events' } as const;

/** Host renderers (a module constant: no re-resolve per render). */
const EVENT_LIST_OVERRIDES = { columnRenderers: EVENT_COLUMN_RENDERERS };

/** The id of the Delete row action (what the grid reports to `onRecordAction`). */
const ACTION_DELETE = 'delete';

/** No rows (a module constant: the tagging effect does not re-run on a new empty array). */
const NO_ROWS: ReadonlyArray<Record<string, unknown>> = [];

/** What the grid's own banner says when the list could not be read (this list shows the detailed message itself). */
const LIST_LOAD_FAILED = 'Events could not be loaded just now.';

/** What a failed re-read says right after a successful delete: the event is gone, only the list could not be refreshed. */
const DELETED_RELOAD_FAILED = 'The event was deleted, but the list could not be reloaded.';

const REGARDING_KIND_OF_ROOT: Readonly<Record<EventsRoot, ODataEventRegarding['kind']>> = {
  projects: 'project',
  matters: 'matter',
  workassignments: 'workassignment',
};

/**
 * EventsCalendar — the Events list of a record for external participants.
 *
 * Reads the record's events (GET /api/v1/external/{root}/{id}/events), ordered by due date ascending (soonest first), and
 * shows them on the shared grid (R4 D-25, #2960): the grid's rowSource is that read, so a row shows exactly when the route
 * lists it. The columns, widths, sort, resize, ellipsis and tooltip, loading, empty and incomplete-list states are the
 * grid's, from the "External record events" configuration; the rows are route DTOs, so their column metadata is the host's
 * (`api/hostGridMetadata.ts`).
 *
 * - View Only users: read-only list
 * - Collaborate / Full Access users: "Create Event" button and dialog (Event Type from the list's `creatableEventTypes`);
 *   inside the record template the button is the section's "Add event" header action.
 * - Delete is a row action, shown by one gate (`eventRowDeleteVisible`, in `events/eventGridRows.tsx`).
 */
export const EventsCalendar: React.FC<EventsCalendarProps> = ({
  projectId,
  root = 'projects',
  recordTitle,
  accessLevel,
  caller,
  writeAccessPerRecord = false,
  onCreateActionChange,
  onBusyChange,
}) => {
  const styles = useStyles();
  const theme = useAmbientTheme();
  const gridHostRef = React.useRef<HTMLDivElement | null>(null);

  // -------------------------------------------------------------------------
  // State
  // -------------------------------------------------------------------------

  const createDialog = useChildDialog();
  // A counter per opening of the create dialog (its people list is asked again each time).
  const [createSeq, setCreateSeq] = React.useState<number>(0);
  // The dialog stays mounted once it has been opened (see failureView below); createSeq > 0 says it has.
  const showCreate = React.useCallback(() => {
    setCreateSeq(n => n + 1);
    createDialog.show();
  }, [createDialog.show]); // eslint-disable-line react-hooks/exhaustive-deps

  // A 401/403 on the list is the shared sign-in / denied state; a failed read a retryable error; "Try again" re-runs the read
  // (task 057). Either one replaces the grid.
  const [accessFailure, setAccessFailure] = React.useState<BffAccessFailure | null>(null);
  const [loadError, setLoadError] = React.useState<string | null>(null);
  const [attempt, setAttempt] = React.useState<number>(0);
  // Bumped after a create or a delete: the grid re-reads page 1 (`rowSourceKey`).
  const [reloadSeq, setReloadSeq] = React.useState<number>(0);
  // True once a read has answered; a failure after that is a failed RE-read (a create did succeed).
  const [loadedOnce, setLoadedOnce] = React.useState<boolean>(false);
  // The rows the last read returned, for marking the title links (focus returns to the row that opened a child).
  const [listed, setListed] = React.useState<ReadonlyArray<Record<string, unknown>>>([]);
  const noun = EVENTS_ROOT_NOUN[root];

  // A different record starts clean.
  React.useEffect(() => {
    setAccessFailure(null);
    setLoadError(null);
  }, [root, projectId]);

  // -------------------------------------------------------------------------
  // Access level check
  // -------------------------------------------------------------------------

  // Every root has an event create route (task 002). Task 006 (FR-06): the create rule lives in recordAccess.ts
  // (`listCreateRightOf`, shared with DocumentLibrary). Offered only when the right is known `true`: the
  // list has answered, its `canCreate` allows (task 036 fix round 1), and a `/me` level that decides (a level the host has
  // - a project - for a caller whose write access is not per record) allows too. The same rule in the record template and
  // on the project page (D-9 #2716: the page used to offer on the level alone, which a role ceiling refuses with 403).
  const [listCanCreate, setListCanCreate] = React.useState<boolean | null>(null);
  // The event types the caller may pick (`creatableEventTypes`); null = the BFF said nothing (an older BFF: no Add event).
  const [eventTypes, setEventTypes] = React.useState<CreatableEventType[] | null>(null);
  const inRecordTemplate = onCreateActionChange !== undefined;
  const loaded = loadedOnce && !accessFailure && !loadError;
  const levelAllows = levelVerdictOf(accessLevel, writeAccessPerRecord);
  const { right: eventRight } = listCreateRightOf({ loaded, listCanCreate, levelAllows });
  // "Add event" exists when the caller may create AND at least one type may be picked (task 015, 014 K3).
  const addEventRight = addEventRightOf(eventRight, eventTypes);
  const canAddEvent = addEventRight === true;
  // In the record template the section's Add event replaces this list's button (task 004 / 009 / 012): offered exactly
  // when the right is known to be `true` (the main view is showing), and the dialog stays here. The right goes with the
  // offer.
  const ownCreateButton = !inRecordTemplate;
  useOfferCreateAction(onCreateActionChange, canAddEvent && loaded, showCreate, addEventRight);

  // Delete-own (task 054): the event leaves the list on the server's 204 (the grid re-reads); any refusal keeps it and is shown.
  // True from a successful delete until a read answers: a failed re-read must not read as if the event were still there.
  const deletedAwaitingReload = React.useRef(false);
  const delEvent = useDeleteOwn<ODataEvent>({
    noun: 'event',
    remove: event => deleteOwnEvent(event.sprk_eventid),
    onRemoved: (): void => {
      deletedAwaitingReload.current = true;
      setReloadSeq(n => n + 1);
    },
  });
  const askDelete = delEvent.ask;

  // -------------------------------------------------------------------------
  // Rows: the grid's row source is the record route's list read (one call per load or refresh)
  // -------------------------------------------------------------------------

  const loadRows = React.useCallback<EventsRowSource>(
    async ({ signal }) => {
      try {
        // The BFF returns every event up to its row cap and says `truncated` when it stops short (task 105).
        const data = await getRootEvents(root, projectId, { $orderby: 'sprk_duedate asc' });
        // The BFF's `canDelete` on this record's event list (R4 review F1, FR-06/07) is stamped on each row together with the
        // row's own `canDelete` (#3433): `eventGridRowOf`. A null (not said, an older BFF) and a false hide Delete.
        const rows = data.items.map(event => eventGridRowOf(event, data.canDelete ?? null));
        if (!signal.aborted) {
          setListCanCreate(data.canCreate ?? null);
          setEventTypes(data.creatableEventTypes ?? null);
          setListed(rows);
          setLoadedOnce(true);
          setAccessFailure(null);
          setLoadError(null);
          // Only a read that is still wanted answers for the delete: a late, aborted one must not clear the message a later
          // failed reload still needs.
          deletedAwaitingReload.current = false;
        }
        return { rows, hasMore: false, truncated: data.truncated };
      } catch (err) {
        if (!signal.aborted) {
          const failure = accessFailureOf(err);
          if (failure) {
            setAccessFailure(failure);
          } else {
            // The server's ProblemDetails `detail` when it wrote one; never the raw response body.
            setLoadError(deletedAwaitingReload.current ? DELETED_RELOAD_FAILED : problemMessage(err, LIST_LOAD_FAILED));
          }
        }
        throw new Error(LIST_LOAD_FAILED);
      }
    },
    [root, projectId]
  );
  const rowSourceKey = `${root}:${projectId}:${attempt}:${reloadSeq}`;

  // The POST's returned row has no formatted names (type, assignee, creator) and no rights, so the list is read again rather
  // than given the returned row.
  const reload = React.useCallback(() => setReloadSeq(n => n + 1), []);

  // -------------------------------------------------------------------------
  // Opening a row (task 015)
  // -------------------------------------------------------------------------

  const openChild = useChildRecordOpener();
  const regarding = React.useMemo<ODataEventRegarding>(
    () => ({ kind: REGARDING_KIND_OF_ROOT[root], id: projectId, name: recordTitle ?? null }),
    [root, projectId, recordTitle]
  );
  // How an opened event is read again (Refresh, after a save): this list, finding the row by id. A row no longer listed is
  // "not found". The child never reads `GET /events/{id}` (014 review K5).
  const readFromList = React.useCallback(
    async (id: string) => {
      const data = await getRootEvents(root, projectId, { $orderby: 'sprk_duedate asc' });
      const row = data.items.find(e => e.sprk_eventid.toLowerCase() === id.toLowerCase());
      if (!row) throw new RecordNotFoundError('event not in the list');
      // The opened event takes the list's delete answer with it, ANDed with the row's own answer (#3433, D-58 #3744: on every row;
      // absent hides Delete).
      return toEventDetailRecord({ ...row, canDelete: data.canDelete === true && rowDeleteAllowed(row) }, regarding);
    },
    [root, projectId, regarding]
  );
  // The title is the grid's name link. In the record template it opens the event as a child record over the record, from THIS
  // row's data (a seed; its `canDelete` is the stamped answer). Outside a template, and inside a child record (no opener), the
  // click is a no-op: the grid cannot draw the name as plain text, and its own default (Xrm navigation) must not run in this
  // Xrm-free host, so a handler is always passed.
  const handleRecordOpen = React.useCallback<EventsRecordOpen>(
    (_eventId, row) => {
      if (!openChild || !row || !eventsRootOfRegarding(regarding)) return;
      const event = eventOfRow(row);
      const active = document.activeElement;
      openChild(
        'sprk_event',
        event.sprk_eventid,
        active instanceof HTMLElement && active !== document.body ? active : null,
        'tasksEvents',
        {
          seed: toEventDetailRecord(event, regarding),
          read: readFromList,
        }
      );
    },
    [openChild, regarding, readFromList]
  );

  // Only where a child may open (there is no opener inside a child record): no marker on a row that opens nothing.
  useChildRecordRowTags(gridHostRef, 'sprk_event', openChild ? listed : NO_ROWS, 'sprk_eventid', row =>
    String(row.sprk_name ?? '')
  );

  // -------------------------------------------------------------------------
  // Row actions (the grid's seams)
  // -------------------------------------------------------------------------

  // Hide, don't disable (FR-06): Delete is a row action only for a caller whose identity is known, and `isVisible` shows it on
  // the rows `eventRowDeleteVisible` allows (the row's own explicit `canDelete`, and an event the caller created). The server
  // re-checks every delete.
  const rowActions = React.useMemo(
    () =>
      caller
        ? [
            {
              id: ACTION_DELETE,
              label: 'Delete',
              ariaLabel: (row: Record<string, unknown>) =>
                eventOfRow(row).sprk_name ? `Delete event ${eventOfRow(row).sprk_name}` : 'Delete',
              icon: <DeleteRegular />,
              isVisible: (row: Record<string, unknown>) => eventRowDeleteVisible(row, caller),
            },
          ]
        : [],
    [caller]
  );

  const handleRecordAction = React.useCallback<EventsRecordAction>(
    (actionId, _recordId, row) => {
      if (actionId !== ACTION_DELETE) return;
      const event = eventOfRow(row);
      askDelete(event, event.sprk_name);
    },
    [askDelete]
  );

  // The grid's column widths and sort are remembered per browser and "Clear all" (which also clears the column filters) is a command of its toolbar (FR-19, task 032).
  const { gridProps: gridSettingsProps, resetCommand } = useGridSettings(RECORD_EVENTS_GRID);
  const gridCommands = React.useMemo(() => [resetCommand], [resetCommand]);

  // -------------------------------------------------------------------------
  // Render: access failure and error replace the grid
  // -------------------------------------------------------------------------

  // An element, not an early return: the create dialog and the delete confirmation stay mounted, so a dialog that is closing when
  // a re-read fails closes through its own path (unmounting it mid-close leaves the page behind it hidden from assistive tech).
  let failureView: React.ReactElement | null = null;
  if (accessFailure) {
    failureView = (
      <BffAccessState
        failure={accessFailure}
        deniedMessage={`You do not have permission to view events on this ${noun}.`}
      />
    );
  } else if (loadError) {
    failureView = (
      <MessageBar
        intent="error"
        className={styles.errorBar}
        data-testid={loadedOnce ? 'events-refresh-error' : undefined}
      >
        <MessageBarBody>{loadError}</MessageBarBody>
        <MessageBarActions>
          <Button
            appearance="secondary"
            size="small"
            onClick={() => {
              setLoadError(null);
              setAttempt(n => n + 1);
            }}
          >
            Try again
          </Button>
        </MessageBarActions>
      </MessageBar>
    );
  }

  // -------------------------------------------------------------------------
  // Render: main view
  // -------------------------------------------------------------------------

  return (
    <div className={styles.root}>
      {failureView}
      {!failureView && <DeleteFailureNotice del={delEvent} />}

      {!failureView && (
        <div className={styles.group} data-testid="events-list">
          {/* The record template's section card already titles the list "Events"; the page's own list brings its heading and button. */}
          {ownCreateButton && (
            <div className={styles.toolbar}>
              <Text size={400} weight="semibold" className={styles.toolbarTitle}>
                Events
              </Text>

              {canAddEvent && (
                <Button appearance="primary" icon={<AddRegular />} onClick={showCreate} size="small">
                  {CREATE_TEXT.create}
                </Button>
              )}
            </div>
          )}

          {/* Event grid: columns, resize, ellipsis + tooltip, loading and the incomplete-list notice are the shared grid's. */}
          <div className={styles.gridHost} ref={gridHostRef}>
            <ExternalDataGrid
              configId={RECORD_EVENTS_GRID}
              dataverseClient={gridDataverseClient}
              theme={theme}
              rowSource={loadRows}
              rowSourceKey={rowSourceKey}
              rowActions={rowActions}
              onRecordAction={handleRecordAction}
              onRecordOpen={handleRecordOpen}
              overrides={EVENT_LIST_OVERRIDES}
              truncateWithTooltip
              hostCommands={gridCommands}
              {...gridSettingsProps}
              rowNoun={EVENT_NOUN}
              emptyState={
                <EmptyState
                  size="compact"
                  icon={<CalendarEmptyRegular className={styles.emptyIcon} />}
                  heading="No events yet"
                  description={
                    canAddEvent
                      ? ownCreateButton
                        ? `No events have been added to this ${noun}. Use the ${CREATE_TEXT.create} button to add the first event.`
                        : `No events have been added to this ${noun}. Use Add event above to add the first event.`
                      : `No events have been added to this ${noun} yet.`
                  }
                />
              }
            />
          </div>
        </div>
      )}

      <DeleteOwnConfirm del={delEvent} />

      {/* The one create dialog - rendered only while the caller may create an event here (`addEventRightOf`: the list's
          `canCreate`, the `/me` level where it decides, and at least one creatable type). */}
      {(canAddEvent || createSeq > 0) && eventTypes && (
        <CreateEventDialog
          root={root}
          recordId={projectId}
          eventTypes={eventTypes}
          open={createDialog.open}
          opening={createSeq}
          onClose={createDialog.hide}
          onCreated={reload}
          onBusyChange={onBusyChange}
        />
      )}
    </div>
  );
};

export default EventsCalendar;
