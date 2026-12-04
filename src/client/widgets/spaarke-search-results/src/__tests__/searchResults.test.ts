/**
 * @jest-environment node
 *
 * The mapping from task 022's tool results to the component's props (spaarkeai-mcp-bff-api-r2 task 035): documents vs records, the one-line
 * excerpt, link safety, the paging contract (`nextOffset`, never `hasMore`), the continuation call, and the notices. Pure; no React, no clock.
 */
import {
  ASK_FOR_MORE,
  DOCUMENT_NOT_OPENABLE,
  GET_DOCUMENT_TOOL,
  MAY_BE_MORE,
  NARROW_ADVICE,
  NO_MORE_AFTER_THESE,
  PAGING_LIMIT,
  nextCallArguments,
  desktopAppOf,
  noticesFor,
  parseDocumentLinks,
  parseSearchResult,
  queryOf,
  safeDesktopLink,
  safeLink,
  toResultItems,
  type SearchPage,
} from '../search/searchResults';

const page = (overrides: Partial<SearchPage> = {}): SearchPage => ({
  kind: 'documents',
  hits: [{ id: 'a', title: 'A', excerpt: '' }],
  limit: 20,
  offset: 0,
  nextOffset: null,
  truncated: false,
  partial: false,
  ...overrides,
});

describe('parseSearchResult', () => {
  it('reads a document page', () => {
    const parsed = parseSearchResult({
      items: [
        {
          id: 'd1',
          name: 'MSA',
          fileType: 'pdf',
          parentType: 'matter',
          parentName: 'Acme',
          snippet: 'text',
          openLink: 'https://x.example/a?b=1',
        },
      ],
      limit: 10,
      nextOffset: 10,
      truncated: true,
      warnings: ['PARTIAL_RESULTS'],
    });

    expect(parsed).toEqual({
      status: 'page',
      page: {
        kind: 'documents',
        hits: [
          {
            id: 'd1',
            title: 'MSA',
            excerpt: 'pdf · in matter Acme — text',
            link: 'https://x.example/a?b=1',
            fileType: 'pdf',
          },
        ],
        limit: 10,
        offset: 0,
        nextOffset: 10,
        truncated: true,
        partial: true,
      },
    });
  });

  it('tells records from documents by the record type, and writes the type and references into the line', () => {
    const parsed = parseSearchResult({
      items: [{ id: 'r1', name: 'Acme', type: 'invoice', referenceNumbers: ['INV-1'] }],
      limit: 20,
    });
    expect(parsed.status === 'page' && parsed.page.kind).toBe('records');
    expect(parsed.status === 'page' && parsed.page.hits[0].excerpt).toBe('Invoice · ref INV-1');
  });

  it('treats hasMore as nothing: only nextOffset continues a list', () => {
    const parsed = parseSearchResult({ items: [{ id: 'd1', name: 'A' }], limit: 1, hasMore: true, nextOffset: null });
    expect(parsed.status === 'page' && parsed.page.nextOffset).toBeNull();
  });

  it.each([[0], [-5], [1.5], ['20'], [null], [undefined]])('ignores a nextOffset of %p', value => {
    const parsed = parseSearchResult({ items: [{ id: 'd1', name: 'A' }], limit: 20, nextOffset: value });
    expect(parsed.status === 'page' && parsed.page.nextOffset).toBeNull();
  });

  it('reads the page offset, 0 when it is missing or not a whole number', () => {
    const offsetOf = (offset: unknown) => {
      const parsed = parseSearchResult({ items: [{ id: 'd1', name: 'A' }], limit: 20, offset });
      return parsed.status === 'page' ? parsed.page.offset : -1;
    };
    expect(offsetOf(40)).toBe(40);
    expect([offsetOf(undefined), offsetOf(-3), offsetOf(1.5), offsetOf('40')]).toEqual([0, 0, 0, 0]);
  });

  it('drops a row with no id, de-duplicates by id and falls back to a title', () => {
    const parsed = parseSearchResult({
      items: [{ name: 'no id' }, { id: 'd1' }, { id: 'd1', name: 'again' }, 'junk', null],
    });
    expect(parsed.status === 'page' && parsed.page.hits).toEqual([
      { id: 'd1', title: 'Untitled document', excerpt: '', link: undefined },
    ]);
  });

  it('turns a failure body into its fixed message', () => {
    expect(parseSearchResult({ reasonCode: 'QUERY_REQUIRED', message: 'Send a query.', status: 400 })).toEqual({
      status: 'error',
      message: 'Send a query.',
    });
  });

  it('uses the transport text when the call produced no body, and a fixed sentence when there is nothing', () => {
    expect(parseSearchResult(undefined, { isError: true, message: 'The host did not answer.' })).toEqual({
      status: 'error',
      message: 'The host did not answer.',
    });
    expect(parseSearchResult(undefined)).toEqual({
      status: 'error',
      message: 'The search results could not be loaded.',
    });
  });

  it('is an error, not a list, when the call failed even if the body has items', () => {
    expect(parseSearchResult({ items: [{ id: 'x', name: 'x' }] }, { isError: true, message: 'failed' }).status).toBe(
      'error'
    );
  });
});

describe('safeLink', () => {
  it.each([
    ['https://org.example/main.aspx?id=1', 'https://org.example/main.aspx?id=1'],
    ['http://org.example/a', 'http://org.example/a'],
  ])('keeps %s', (input, expected) => expect(safeLink(input)).toBe(expected));

  it.each([
    ['javascript:alert(1)'],
    ['data:text/html,x'],
    ['file:///c:/x'],
    ['//org.example/a'],
    ['/relative'],
    ['  '],
    [42],
    [null],
    [undefined],
  ])('refuses %p', value => expect(safeLink(value)).toBeUndefined());
});

describe('toResultItems and queryOf', () => {
  it('maps hits onto the component props with a score of 0 (never shown)', () => {
    expect(toResultItems([{ id: 'a', title: 'T', excerpt: 'E', link: 'https://x.example/' }])).toEqual([
      { id: 'a', title: 'T', excerpt: 'E', score: 0, url: 'https://x.example/' },
    ]);
  });

  it('takes the query from the call, or a neutral phrase', () => {
    expect(queryOf({ query: '  indemnity ' })).toBe('indemnity');
    expect(queryOf({ query: 5 })).toBe('your search');
    expect(queryOf(undefined)).toBe('your search');
  });
});

describe('desktopAppOf', () => {
  it.each([
    ['doc', 'Word'],
    ['docx', 'Word'],
    ['docm', 'Word'],
    ['dotx', 'Word'],
    ['.docx', 'Word'],
    ['DOCX', 'Word'],
    ['.DocX', 'Word'],
    ['xls', 'Excel'],
    ['xlsx', 'Excel'],
    ['xlsm', 'Excel'],
    ['.XLSX', 'Excel'],
    ['ppt', 'PowerPoint'],
    ['pptx', 'PowerPoint'],
    ['pptm', 'PowerPoint'],
    ['.PPTX', 'PowerPoint'],
  ])('%s opens in %s', (fileType, app) => expect(desktopAppOf(fileType)).toBe(app));

  it.each([['pdf'], ['eml'], ['msg'], ['txt'], ['.pdf'], ['docx.pdf'], ['constructor'], ['toString'], [''], ['  ']])(
    'has no desktop app for %p',
    fileType => expect(desktopAppOf(fileType)).toBeNull()
  );

  it.each([[undefined], [null], [42], [{}]])('has no desktop app for the non-string %p', value =>
    expect(desktopAppOf(value)).toBeNull()
  );
});

describe('safeDesktopLink', () => {
  const inner = 'https://contoso.sharepoint.com/sites/x/Shared%20Documents/a.docx';

  it.each([['ms-word'], ['ms-excel'], ['ms-powerpoint']])('accepts %s abbreviated (the server form), with ofe and with ofv', scheme => {
    expect(safeDesktopLink(`${scheme}:${inner}`)).toBe(`${scheme}:${inner}`);
    expect(safeDesktopLink(`${scheme}:ofe|u|${inner}`)).toBe(`${scheme}:ofe|u|${inner}`);
    expect(safeDesktopLink(`${scheme}:ofv|u|${inner}`)).toBe(`${scheme}:ofv|u|${inner}`);
  });

  it('accepts the exact shape DesktopUrlBuilder.FromMime returns for an SPE contentstorage file', () => {
    const server = 'ms-word:https://contoso.sharepoint.com/contentstorage/CSP_1a2b/Document%20Library/Side%20letter.docx';
    expect(safeDesktopLink(server)).toBe(server);
  });

  it('returns the value as sent (no re-encoding), and refuses a space inside', () => {
    expect(safeDesktopLink('ms-word:ofe|u|https://contoso.sharepoint.com/a%20b?x=1&y=2')).toBe(
      'ms-word:ofe|u|https://contoso.sharepoint.com/a%20b?x=1&y=2'
    );
    expect(safeDesktopLink('ms-word:ofe|u|https://contoso.sharepoint.com/a b')).toBeUndefined();
  });

  it.each([
    ['javascript:alert(1)'],
    ['data:text/html,<b>x</b>'],
    ['ms-word:ofe|u|http://contoso.sharepoint.com/a.docx'],
    ['ms-word:ofe|u|javascript:alert(1)'],
    ['ms-word:ofe|u|data:text/html,x'],
    ['ms-word:ofe|u|notaurl'],
    ['ms-word:ofe|u|'],
    ['ms-word:ofe|u|//contoso.sharepoint.com/a.docx'],
    ['ms-word:ofn|u|https://contoso.sharepoint.com/a.docx'],
    ['ms-word:ofe|https://contoso.sharepoint.com/a.docx'],
    ['ms-word:http://contoso.sharepoint.com/a.docx'],
    ['ms-word:javascript:alert(1)'],
    ['ms-word:data:text/html,x'],
    ['ms-word://contoso.sharepoint.com/a.docx'],
    ['ms-word:'],
    ['ms-foo:https://contoso.sharepoint.com/a.docx'],
    ['ms-foo:ofe|u|https://contoso.sharepoint.com/a.docx'],
    ['ms-visio:ofe|u|https://contoso.sharepoint.com/a.docx'],
    ['https://contoso.sharepoint.com/a.docx'],
    ['  '],
    [''],
    ['junk'],
  ])('refuses %p', value => expect(safeDesktopLink(value)).toBeUndefined());

  it.each([[undefined], [null], [42], [{}], [['ms-word:ofe|u|https://x.example/a.docx']]])(
    'refuses the non-string %p',
    value => expect(safeDesktopLink(value)).toBeUndefined()
  );
});

describe('parseDocumentLinks', () => {
  const web = 'https://org.example.crm/Doc.aspx?sourcedoc=1';
  const desktop = 'ms-word:https://contoso.sharepoint.com/a.docx';

  it('names the tool it reads', () => expect(GET_DOCUMENT_TOOL).toBe('spaarke_get_document'));

  it('reads both links of a successful call', () => {
    expect(
      parseDocumentLinks({ document: { id: 'd1' }, links: { desktopUrl: desktop, webUrl: web }, linksError: null })
    ).toEqual({ status: 'links', webUrl: web, desktopUrl: desktop });
  });

  it('reads a call that has only the web link', () => {
    expect(parseDocumentLinks({ links: { webUrl: web } })).toEqual({
      status: 'links',
      webUrl: web,
      desktopUrl: undefined,
    });
  });

  it('drops a link that fails its check, and keeps the other', () => {
    expect(
      parseDocumentLinks({
        links: { webUrl: 'javascript:alert(1)', desktopUrl: 'ms-word:ofe|u|http://x.example/a.docx' },
      })
    ).toEqual({ status: 'links', webUrl: undefined, desktopUrl: undefined });
    expect(parseDocumentLinks({ links: { webUrl: web, desktopUrl: 'ms-foo:ofe|u|https://x.example/a' } })).toEqual({
      status: 'links',
      webUrl: web,
      desktopUrl: undefined,
    });
  });

  it('turns linksError into its message', () => {
    expect(
      parseDocumentLinks({
        document: {},
        links: null,
        linksError: { reasonCode: 'LINKS_UNAVAILABLE', message: 'Try again.' },
      })
    ).toEqual({ status: 'error', message: 'Try again.' });
  });

  it('turns a failure body into its message', () => {
    expect(
      parseDocumentLinks(
        { reasonCode: 'NOT_FOUND', message: 'No such document.', status: 404 },
        { isError: true, message: 'transport text' }
      )
    ).toEqual({ status: 'error', message: 'No such document.' });
  });

  it('never reads links from a call the transport marked as failed', () => {
    expect(
      parseDocumentLinks({ links: { webUrl: web } }, { isError: true, message: 'The host did not answer.' })
    ).toEqual({ status: 'error', message: 'The host did not answer.' });
  });

  it.each([[undefined], [null], ['text'], [42], [[]], [{}], [{ links: null }], [{ links: 'x' }], [{ linksError: {} }]])(
    'says the fixed sentence for garbage %p',
    value => expect(parseDocumentLinks(value)).toEqual({ status: 'error', message: DOCUMENT_NOT_OPENABLE })
  );
});

describe('nextCallArguments', () => {
  it('repeats a document search with only its own arguments and the new offset', () => {
    expect(
      nextCallArguments(
        'documents',
        { query: 'q', entityType: 'matter', entityId: 'id', limit: 5, recordTypes: ['x'], other: 1 },
        5
      )
    ).toEqual({
      tool: 'spaarke_search_documents',
      args: { query: 'q', offset: 5, limit: 5, entityType: 'matter', entityId: 'id' },
    });
  });

  it('repeats a record search with recordTypes', () => {
    expect(nextCallArguments('records', { query: 'q', recordTypes: ['matter'], entityType: 'matter' }, 20)).toEqual({
      tool: 'spaarke_find_records',
      args: { query: 'q', offset: 20, recordTypes: ['matter'] },
    });
  });

  it('is null when the host sent no query', () => {
    expect(nextCallArguments('documents', undefined, 20)).toBeNull();
    expect(nextCallArguments('documents', { limit: 20 }, 20)).toBeNull();
  });

  it('asks for the largest offset the tools accept, and for none above it (they would refuse it)', () => {
    expect(nextCallArguments('documents', { query: 'q' }, 1000)).toEqual({
      tool: 'spaarke_search_documents',
      args: { query: 'q', offset: 1000 },
    });
    expect(nextCallArguments('documents', { query: 'q' }, 1001)).toBeNull();
    expect(nextCallArguments('records', { query: 'q' }, 1003)).toBeNull();
  });
});

describe('noticesFor', () => {
  it('says the list was cut and the index may be incomplete', () => {
    expect(noticesFor(page({ truncated: true }), true, true).incomplete).toEqual([
      'Some results were left out to keep this list short.',
      'These results may be incomplete.',
    ]);
  });

  it('adds no ending when Load more is offered or nothing was found', () => {
    expect(noticesFor(page({ nextOffset: 20 }), false, true).ending).toBeNull();
    expect(noticesFor(page({ hits: [] }), false, false).ending).toBeNull();
  });

  it('advises narrowing for a full or cut page with no offset (a document search over every record)', () => {
    expect(noticesFor(page({ limit: 1 }), false, false).ending).toBe(NARROW_ADVICE);
    expect(noticesFor(page({ truncated: true }), false, false).ending).toBe(NARROW_ADVICE);
  });

  it('does not call a short page the end', () => {
    expect(noticesFor(page(), false, false).ending).toBe(MAY_BE_MORE);
  });

  it('points at the chat when an offset was advised but the widget cannot ask for it', () => {
    expect(noticesFor(page({ nextOffset: 20 }), false, false).ending).toBe(ASK_FOR_MORE);
  });

  it('says to narrow the search, not to ask the chat, when the advised offset is above the tools bound', () => {
    expect(noticesFor(page({ nextOffset: 1001 }), false, false).ending).toBe(PAGING_LIMIT);
    expect(noticesFor(page({ nextOffset: 1000 }), false, false).ending).toBe(ASK_FOR_MORE); // at the bound it is still a page the tools accept
  });

  it('says paging stopped, not "search inside one record", when the tools advised no offset because the next page passes the bound', () => {
    // The server caps: a full page at offset 990 (limit 20) would continue at 1010, so it advises no offset.
    const capped = page({
      kind: 'records',
      hits: Array.from({ length: 20 }, (_, i) => ({ id: `r${i}`, title: 'R', excerpt: '' })),
      offset: 990,
    });
    expect(noticesFor(capped, false, false, 3).ending).toBe(PAGING_LIMIT);
    expect(noticesFor(page({ truncated: true, offset: 980, limit: 50 }), false, false, 2).ending).toBe(PAGING_LIMIT);
    // A page that ends exactly at the bound still had an advised offset, and a whole-scope document page (offset 0) still says to narrow.
    expect(noticesFor(page({ limit: 1, offset: 999 }), false, false, 2).ending).toBe(NARROW_ADVICE);
    expect(noticesFor(page({ limit: 1 }), false, false).ending).toBe(NARROW_ADVICE);
  });

  it('ends a list the reader paged into when the newest page is empty, and never calls an empty first page an end', () => {
    expect(noticesFor(page({ hits: [], offset: 20 }), false, false, 2).ending).toBe(NO_MORE_AFTER_THESE);
    expect(noticesFor(page({ hits: [] }), false, false, 1).ending).toBeNull();
  });

  it('says a first page that opened past the start and found nothing is past the end', () => {
    expect(noticesFor(page({ hits: [], offset: 40 }), false, false, 1).ending).toBe(
      'No more matches after the first 40.'
    );
  });
});
