/**
 * sessionTabContentRules — the browser's table of what a copy of a tab may hold.
 *
 * The first suite reads the server's table from its source file and compares it member by member, so a change on one side alone
 * fails here. The parser accepts only the shapes the table uses: anything else throws, so it cannot pass by reading nothing.
 */

import * as fs from 'fs';
import * as path from 'path';

import {
  MAX_LABEL_LENGTH,
  MAX_LIST_ITEMS,
  MAX_SEARCH_TEXT_LENGTH,
  PATTERN_FORMS,
  SESSION_TAB_ROWS,
  generalTitleOf,
  isGeneratedType,
  reduceTabData,
  unsavedDraftHtmlOf,
  withDraftHtml,
  type MemberForm,
} from '../sessionTabContentRules';

const SERVER_FILE = path.resolve(
  __dirname,
  '../../../../../../server/api/Sprk.Bff.Api/Services/Ai/Sessions/SessionTabContentRules.cs'
);
const SOURCE = fs.readFileSync(SERVER_FILE, 'utf8');

// ---------------------------------------------------------------------------
// A small reader for the C# expressions of the table
// ---------------------------------------------------------------------------

type Expr = string | number | { text: string } | { call: string; args: Expr[] } | { tuple: Expr[] };

function parseExpression(source: string, start: number): { expr: Expr; end: number } {
  let i = start;
  const skip = (): void => {
    while (/\s/.test(source[i])) i++;
  };
  const args = (close: string): Expr[] => {
    const items: Expr[] = [];
    skip();
    while (source[i] !== close) {
      const next = parseExpression(source, i);
      items.push(next.expr);
      i = next.end;
      skip();
      if (source[i] === ',') i++;
      skip();
    }
    i++;
    return items;
  };

  skip();
  if (source[i] === '"') {
    const end = source.indexOf('"', i + 1);
    return { expr: { text: source.slice(i + 1, end) }, end: end + 1 };
  }
  if (source[i] === '(') {
    i++;
    return { expr: { tuple: args(')') }, end: i };
  }
  const word = /^[A-Za-z0-9_]+/.exec(source.slice(i, i + 80))?.[0];
  if (!word) throw new Error(`Cannot read the server table at: ${source.slice(i, i + 60)}`);
  i += word.length;
  if (/^\d+$/.test(word)) return { expr: Number(word), end: i };
  if (source[i] === '(') {
    i++;
    return { expr: { call: word, args: args(')') }, end: i };
  }
  return { expr: word, end: i };
}

const constants = Object.fromEntries(
  [...SOURCE.matchAll(/const string (\w+) = "([^"]+)";/g)].map((m) => [m[1], m[2]])
);
const NAMED_FORMS = ['Id', 'DriveItemId', 'DriveId', 'LedgerRef', 'RegistryKey', 'SearchText', 'SearchLabel', 'Day', 'Instant', 'Flag'];

const textOf = (expr: Expr): string => {
  if (typeof expr === 'object' && 'text' in expr) return expr.text;
  if (typeof expr === 'string' && constants[expr]) return constants[expr];
  throw new Error(`Expected a text: ${JSON.stringify(expr)}`);
};

/** `private static readonly MemberForm X = <expression>;` for a form that is itself a list or a set of members. */
function definitionOf(name: string): Expr {
  const at = new RegExp(`static readonly MemberForm ${name} = `).exec(SOURCE);
  if (!at) throw new Error(`The server file has no form ${name}`);
  return parseExpression(SOURCE, at.index + at[0].length).expr;
}

function membersOf(tuples: Expr[]): Record<string, MemberForm> {
  return Object.fromEntries(
    tuples.map((t) => {
      if (typeof t !== 'object' || !('tuple' in t) || t.tuple.length !== 2) throw new Error(`Expected a member: ${JSON.stringify(t)}`);
      return [textOf(t.tuple[0]), formOf(t.tuple[1])];
    })
  );
}

function formOf(expr: Expr): MemberForm {
  if (typeof expr === 'string') {
    return NAMED_FORMS.includes(expr) ? (expr as MemberForm) : formOf(definitionOf(expr));
  }
  if (typeof expr === 'object' && 'call' in expr) {
    if (expr.call === 'OneOf') return { oneOf: expr.args.map(textOf) };
    if (expr.call === 'ListOf') return { listOf: formOf(expr.args[0]) };
    if (expr.call === 'WholeNumber') return { wholeNumber: [expr.args[0] as number, expr.args[1] as number] };
    if (expr.call === 'Members') return { members: membersOf(expr.args) };
  }
  throw new Error(`Unknown form: ${JSON.stringify(expr)}`);
}

/** The members `List(...)` and `Wizard(...)` add, read from the bodies of those two methods. */
function membersAddedBy(method: 'List' | 'Wizard'): Record<string, MemberForm> {
  const at = new RegExp(`TabRow ${method}\\([^)]*(?:\\([^)]*\\)[^)]*)?\\) =>\\s*Row\\(title, \\[?`).exec(SOURCE);
  if (!at) throw new Error(`The server file has no method ${method}`);
  const tuples: Expr[] = [];
  let i = at.index + at[0].length;
  while (SOURCE[i] === '(') {
    const next = parseExpression(SOURCE, i);
    tuples.push(next.expr);
    i = next.end;
    while (/[\s,]/.test(SOURCE[i])) i++;
  }
  return membersOf(tuples);
}

function readServerRows(): Record<string, unknown> {
  const from = SOURCE.indexOf('Dictionary<string, TabRow> Rows =');
  const table = SOURCE.slice(from, SOURCE.indexOf('};', from));
  const rows: Record<string, unknown> = {};
  for (const match of table.matchAll(/\["([^"]+)"\] = /g)) {
    const { expr } = parseExpression(table, match.index + match[0].length);
    if (typeof expr !== 'object' || !('call' in expr)) throw new Error(`Expected a row for ${match[1]}`);
    const [title, ...members] = expr.args;
    const added = expr.call === 'List' || expr.call === 'Wizard' ? membersAddedBy(expr.call) : {};
    if (!['Row', 'Generated', 'List', 'Wizard'].includes(expr.call)) throw new Error(`Unknown row kind ${expr.call}`);
    rows[match[1]] = {
      title: textOf(title),
      members: { ...added, ...membersOf(members), kind: formOf('Kind') },
      ...(expr.call === 'Generated' ? { generated: true } : {}),
    };
  }
  return rows;
}

describe('the table is the same as the server file', () => {
  it('has the same types, titles, members and forms', () => {
    const server = readServerRows();
    expect(Object.keys(server).length).toBeGreaterThan(30);
    expect(SESSION_TAB_ROWS).toEqual(server);
  });

  it('has the same patterns and limits', () => {
    const patterns = Object.fromEntries(
      [...SOURCE.matchAll(/MemberForm (\w+) = Pattern\(@"([^"]+)"\)/g)].map((m) => [m[1], m[2].replace(/\\z$/, '$')])
    );
    expect(Object.fromEntries(Object.entries(PATTERN_FORMS).map(([name, form]) => [name, form.source]))).toEqual(patterns);

    const limits = Object.fromEntries([...SOURCE.matchAll(/const int (\w+) = (\d+);/g)].map((m) => [m[1], Number(m[2])]));
    expect(limits).toEqual({
      MaxSearchTextLength: MAX_SEARCH_TEXT_LENGTH,
      MaxLabelLength: MAX_LABEL_LENGTH,
      MaxListItems: MAX_LIST_ITEMS,
    });
  });
});

// ---------------------------------------------------------------------------
// Applying a row
// ---------------------------------------------------------------------------

const ID = '11111111-2222-3333-4444-555555555555';
const DRIVE_ITEM = '01ABCDEFGHIJKLMNOPQRSTUV';

describe('reduceTabData', () => {
  it('keeps ids and settings, and leaves out names, texts and unknown members', () => {
    expect(
      reduceTabData('document-viewer', {
        documentId: ID,
        filename: 'Synthetic.docx',
        textContent: 'text',
        previewUrl: 'https://example.com/x',
      })
    ).toEqual({ documentId: ID });
    expect(
      reduceTabData('compose', {
        filename: 'Synthetic.docx',
        compose: { sprkDocumentId: ID, speDriveItemId: DRIVE_ITEM, fileName: 'Synthetic.docx', draft: { html: '<p>x</p>', fileName: 'n' } },
      })
    ).toEqual({ compose: { sprkDocumentId: ID, speDriveItemId: DRIVE_ITEM } });
  });

  it.each([
    ['a name in an id member', 'document-viewer', { documentId: 'Synthetic Client v Other' }],
    ['the empty id', 'document-viewer', { documentId: '00000000-0000-0000-0000-000000000000' }],
    ['a value outside a list', 'matters-dashboard', { dashboardId: 'Synthetic Client' }],
    ['a number out of range', 'matters-list', { pageSize: 5001 }],
    ['an impossible day', 'search-criteria-result', { dateFrom: '2026-02-31' }],
    ['a generated text', 'structured-output-stream', { schema: {}, text: 'generated' }],
    ['a type without a row', 'some-new-widget', { documentId: ID }],
    ['data that is not an object', 'compose', 'text'],
  ])('leaves out %s', (_name, type, data) => {
    expect(reduceTabData(type, data)).toBeNull();
  });

  it('keeps the permitted items of a list and at most fifty', () => {
    expect(reduceTabData('document-viewer', { documentIds: [ID, 'a name'] })).toEqual({ documentIds: [ID] });
    const kept = reduceTabData('document-viewer', { documentIds: Array(60).fill(ID) }) as { documentIds: string[] };
    expect(kept.documentIds).toHaveLength(50);
  });

  it.each(['docketing', 'docket-review-queue', 'worklist'])('keeps %s, which has no members, without data', (type) => {
    expect(reduceTabData(type, { name: 'Synthetic Client' })).toEqual({});
  });

  it('keeps the one right or family of a docket timeline', () => {
    expect(reduceTabData('docket-timeline', { rightId: ID, name: 'Synthetic' })).toEqual({ rightId: ID });
    expect(reduceTabData('docket-timeline', { familyId: ID })).toEqual({ familyId: ID });
  });

  it('names the title and the generated types', () => {
    expect(generalTitleOf('compose')).toBe('Compose');
    expect(generalTitleOf('toString')).toBeUndefined();
    expect(isGeneratedType('SearchResults')).toBe(true);
    expect(isGeneratedType('compose')).toBe(false);
  });
});

describe('the unsaved draft', () => {
  it('is the draft text of a tab that names no document, storage ids or ledger entry', () => {
    const data = { compose: { draft: { html: '<p>x</p>', fileName: 'Draft response' }, analysisId: ID } };
    expect(unsavedDraftHtmlOf('compose', data)).toBe('<p>x</p>');
    expect(withDraftHtml(reduceTabData('compose', data), '<p>x</p>')).toEqual({
      compose: { analysisId: ID, draft: { html: '<p>x</p>' } },
    });
  });

  it.each([
    [{ sprkDocumentId: ID }],
    [{ speDriveItemId: DRIVE_ITEM }],
    [{ draft: { html: '<p>x</p>', ledgerRef: `${ID}@t1` } }],
  ])('is null for a draft that is saved elsewhere (%j)', (compose) => {
    expect(unsavedDraftHtmlOf('compose', { compose: { draft: { html: '<p>x</p>' }, ...compose } })).toBeNull();
  });

  it('is the text of a draft that names its document by something that is not an id', () => {
    const data = { compose: { sprkDocumentId: 'not-an-id', draft: { html: '<p>x</p>' } } };
    expect(unsavedDraftHtmlOf('compose', data)).toBe('<p>x</p>');
    expect(withDraftHtml(reduceTabData('compose', data), '<p>x</p>')).toEqual({ compose: { draft: { html: '<p>x</p>' } } });
  });

  it('is null for a type that has no Compose data', () => {
    expect(unsavedDraftHtmlOf('email', { compose: { draft: { html: '<p>x</p>' } } })).toBeNull();
  });
});
