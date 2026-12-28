/**
 * DocketingNoticesModel - what the Docketing screen's Notices view shows for a rules notice (spaarke-rules-engine-r1 task 609).
 *
 * A notice carries ids and codes only: the words for each outcome kind are here, and the name and dates of the record it names are read
 * AS THE SIGNED-IN USER. A record that cannot be read is null: the view then says so without its name and offers no way to it.
 *
 * One rule keeps this view and the Suggested Actions view apart: this one shows every rules notice that `candidateNotices` does not
 * take. So each notice is in exactly one of them, and a kind this screen does not know still shows, with a neutral sentence.
 */
import { parseDueDate } from '@spaarke/ui-components';
import { candidateNotices, type PendingNoticeItem } from './DocketReviewQueueWidgetModel';

export interface DocketingNotice {
  outboxRowId: string;
  text: string;
  /** The record the notice names; null when it names none. */
  record: { table: string; id: string } | null;
}

export interface NoticeRecord {
  name: string | null;
  /** An event's due dates, as the calendar days Dataverse holds. */
  dueDate: string | null;
  finalDueDate: string | null;
}

/** The one read this uses; `Xrm.WebApi` satisfies it. */
export interface NoticeRecordSource {
  retrieveRecord(entityName: string, id: string, options?: string): Promise<Record<string, unknown>>;
}

export const RECORD_NOT_READ_TEXT = 'The record this notice is about could not be read.';
const UNKNOWN_KIND_TEXT = 'You have a docketing notice. Please check it with your docketing team.';

const TEXT: ReadonlyMap<string, string> = new Map([
  ['Notify', 'A docketing rule sent you a notice about this record. Please check it.'],
  ['task-missed', 'Date passed: this Task was still open after its due date. Please check it.'],
  // Word for word RulesNoticeEnvelope.TaskUnverifiedText.
  [
    'task-unverified',
    'This Task appears to be overdue, but its record could not be verified. Please check it with your docketing team.',
  ],
  ['reminder', 'Reminder: please check this Task and its due date.'],
]);

/** The tables a notice can name, with the column that holds the record's name. */
const TABLES: ReadonlyMap<string, { noun: string; nameColumn: string }> = new Map([
  ['sprk_event', { noun: 'Task or Action', nameColumn: 'sprk_eventname' }],
  ['sprk_matter', { noun: 'Matter', nameColumn: 'sprk_mattername' }],
  ['sprk_project', { noun: 'Project', nameColumn: 'sprk_projectname' }],
  ['sprk_workassignment', { noun: 'Work Assignment', nameColumn: 'sprk_name' }],
  ['sprk_ipright', { noun: 'IP right', nameColumn: 'sprk_name' }],
]);

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const filled = (value: unknown): string | null => (typeof value === 'string' && value.length > 0 ? value : null);

/** Every rules notice, each once. */
export function rulesNotices(items: PendingNoticeItem[]): PendingNoticeItem[] {
  const seen = new Set<string>();
  return items.filter(item => {
    if (item.kind !== 'rules-notice' || seen.has(item.outboxRowId)) return false;
    seen.add(item.outboxRowId);
    return true;
  });
}

export function docketingNotices(items: PendingNoticeItem[]): DocketingNotice[] {
  const elsewhere = new Set(candidateNotices(items).map(n => n.outboxRowId));
  return rulesNotices(items)
    .filter(item => !elsewhere.has(item.outboxRowId))
    .map(item => {
      const envelope = (typeof item.envelope === 'object' && item.envelope !== null ? item.envelope : {}) as Record<
        string,
        unknown
      >;
      const table = filled(envelope.regardingRecordType);
      const id = filled(envelope.regardingRecordId);
      return {
        outboxRowId: item.outboxRowId,
        text: TEXT.get(filled(envelope.outcomeKind) ?? '') ?? UNKNOWN_KIND_TEXT,
        record: table && id ? { table, id } : null,
      };
    });
}

/** What stands for a record that has no name. */
export const recordNoun = (table: string): string => TABLES.get(table)?.noun ?? 'Record';

/** Null when the person cannot read it, when it does not exist and when it is of a table no notice names. */
export async function readNoticeRecord(
  source: NoticeRecordSource | undefined,
  { table, id }: { table: string; id: string }
): Promise<NoticeRecord | null> {
  const known = TABLES.get(table);
  if (!source || !known || !GUID.test(id)) return null;
  const columns = table === 'sprk_event' ? [known.nameColumn, 'sprk_duedate', 'sprk_finalduedate'] : [known.nameColumn];
  try {
    const row = await source.retrieveRecord(table, id, `?$select=${columns.join(',')}`);
    return {
      name: filled(row[known.nameColumn]),
      dueDate: filled(row.sprk_duedate),
      finalDueDate: filled(row.sprk_finalduedate),
    };
  } catch {
    console.warn('[docketing.notices] the record of a notice could not be read', { table, id });
    return null;
  }
}

const day = (value: string | null): string | null =>
  parseDueDate(value)?.toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' }) ?? null;

/** "Due Jan 5, 2027 · Final due date Apr 5, 2027", or null when the record has neither date. */
export function dueText({ dueDate, finalDueDate }: NoticeRecord): string | null {
  const due = day(dueDate);
  const final = day(finalDueDate);
  return [due ? `Due ${due}` : null, final ? `Final due date ${final}` : null].filter(Boolean).join(' · ') || null;
}
