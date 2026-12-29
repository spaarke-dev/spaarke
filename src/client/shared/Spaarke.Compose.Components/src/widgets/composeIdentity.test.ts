// Tests for FR-07(b) (spaarkeai-compose-r7, task 010): the non-rotating logical document id,
// its client-only persistence, the identity accessor, and reducer persist-through.
import {
  COMPOSE_ACTIVE_DRAFT_ID_KEY,
  mintComposeLogicalId,
  startNewComposeLogicalId,
  keepDraftNoted,
  composeSeedKey,
  draftsOfTab,
  draftToReopen,
  ledgerSourceOf,
  persistActiveComposeLogicalId,
  clearActiveComposeLogicalId,
  uniquifyForkFileName,
} from './composeIdentity';
import { personalStorage } from '@spaarke/ui-components';
import { composeDraftKey, saveComposeDraft } from './composeDraftStore';
import { NO_DRAFT_TAB } from '../context/composeDraftTab';
import { signInAs } from '../__tests__/helpers/signedInPerson';
import { getComposeLogicalIdentity } from '../types/compose-contracts';
import { composeWorkspaceReducer, INITIAL_STATE } from './ComposeWorkspace.types';

const notesInLocalStorage = (): string[] =>
  Object.keys(window.localStorage).filter(key => key.startsWith(COMPOSE_ACTIVE_DRAFT_ID_KEY));

/** The id of the draft a blank `tab` gets back. */
const idIn = (tab: string | null): string | null => draftToReopen(tab, '')?.logicalId ?? null;

/** A new document in `tab`, with text. */
function start(tab: string | null, seed?: string): string {
  const id = startNewComposeLogicalId(tab, seed);
  saveComposeDraft(id, `<p>${id}</p>`);
  return id;
}

describe('composeIdentity — mint + persistence (FR-07b)', () => {
  beforeEach(() => {
    window.localStorage.clear();
    window.sessionStorage.clear();
    signInAs('person-1');
  });

  it('mints distinct, non-empty ids', () => {
    const a = mintComposeLogicalId();
    const b = mintComposeLogicalId();
    expect(a).toBeTruthy();
    expect(b).toBeTruthy();
    expect(a).not.toEqual(b);
  });

  it('gives a tab the draft that was written last in it, and keeps the others of the tab', () => {
    const first = start('tab-1');
    const second = start('tab-1');
    expect(idIn('tab-1')).toEqual(second);
    expect(draftsOfTab('tab-1').map(draft => draft.logicalId)).toEqual([second, first]);
  });

  it('gives a tab that is opened with an upload or a draft only what was started from the same', () => {
    const uploaded = composeSeedKey({ upload: { sessionId: 's-1', sessionFileId: 'f-1' } });
    const drafted = composeSeedKey({ draft: { html: '<p>one</p>' } });
    const fromUpload = start('tab-1', uploaded);
    const fromDraft = start('tab-1', drafted);
    expect(draftToReopen('tab-1', uploaded)?.logicalId).toEqual(fromUpload);
    expect(draftToReopen('tab-1', drafted)?.logicalId).toEqual(fromDraft);
    expect(draftToReopen('tab-1', composeSeedKey({ draft: { html: '<p>two</p>' } }))).toBeNull();
    expect(draftToReopen('tab-2', uploaded)).toBeNull();
  });

  it('gives a tab that is opened with nothing no text that was started from an answer of a session', () => {
    const ledgerRef = 'loop@t1';
    const seed = composeSeedKey({ draft: { sessionId: 'session-1', ledgerRef } });
    persistActiveComposeLogicalId('blank', 'tab-1');
    saveComposeDraft('blank', '<p>blank</p>');
    persistActiveComposeLogicalId('answer', 'tab-1', seed);
    saveComposeDraft('answer', '<p>answer</p>');
    expect(ledgerSourceOf(seed)).toEqual({ sessionId: 'session-1', ledgerRef });
    expect(draftToReopen('tab-1', '')?.logicalId).toBe('blank');
    expect(draftToReopen('tab-1', seed)?.logicalId).toBe('answer');
    for (const other of [
      '',
      'file',
      'upload:session-1:file-1',
      composeSeedKey({ draft: { html: '<p>ledger:a:b</p>' } }),
    ])
      expect(ledgerSourceOf(other)).toBeNull();
  });

  it('tells what tabs are opened with apart, without the text of a draft', () => {
    const keys = [
      composeSeedKey({}),
      composeSeedKey({ upload: { sessionId: 's-1', sessionFileId: 'f-1' } }),
      composeSeedKey({ upload: { sessionId: 's-1', sessionFileId: 'f-2' } }),
      composeSeedKey({ draft: { ledgerRef: 'b1@t1', sessionId: 's-1' } }),
      composeSeedKey({ draft: { ledgerRef: 'b1@t2', sessionId: 's-1' } }),
      composeSeedKey({ draft: { html: '<p>one</p>' } }),
      composeSeedKey({ draft: { html: '<p>two</p>' } }),
    ];
    expect(new Set(keys).size).toBe(keys.length);
    expect(keys[0]).toBe('');
    expect(keys[5]).not.toContain('one');
  });

  it('leaves out a document in which nothing was written', () => {
    startNewComposeLogicalId('tab-1');
    expect(draftsOfTab('tab-1')).toEqual([]);
    const written = start('tab-1');
    startNewComposeLogicalId('tab-1');
    expect(idIn('tab-1')).toEqual(written);
  });

  it('gives a tab nothing when the draft was started in another tab, however recent', () => {
    const first = start('tab-1');
    start('tab-2');
    start(null);
    expect(idIn('tab-3')).toBeNull();
    expect(idIn('tab-1')).toEqual(first);
  });

  it('gives another person nothing', () => {
    const id = start('tab-1');
    signInAs('person-2');
    expect(idIn('tab-1')).toBeNull();
    clearActiveComposeLogicalId(id, 'tab-1');
    signInAs('person-1');
    expect(idIn('tab-1')).toEqual(id);
  });

  it('notes nothing while the person is not known, and does not open a note that names no person', () => {
    signInAs(null);
    start('tab-1');
    expect(window.localStorage).toHaveLength(0);
    window.localStorage.setItem('spaarke.compose.activeDraftId', 'unnamed-id');
    expect(idIn('tab-1')).toBeNull();
    signInAs('person-1');
    expect(idIn('tab-1')).toBeNull();
  });

  it('notes a draft that has no note yet, with what its tab was opened with, and leaves a note that is there', () => {
    signInAs(null);
    const id = startNewComposeLogicalId('tab-1', 'upload:s-1:f-1');
    signInAs('person-1');
    saveComposeDraft(id, '<p>text</p>');
    expect(draftsOfTab('tab-1')).toEqual([]);

    keepDraftNoted(id, 'tab-1');
    expect(draftsOfTab('tab-1').map(({ logicalId, seed }) => [logicalId, seed])).toEqual([[id, 'upload:s-1:f-1']]);

    const write = jest.spyOn(Storage.prototype, 'setItem');
    try {
      keepDraftNoted(id, 'tab-1');
      expect(write).not.toHaveBeenCalled();
    } finally {
      write.mockRestore();
    }
    keepDraftNoted(id, NO_DRAFT_TAB);
    expect(idIn('tab-1')).toEqual(id);
  });

  it('notes nothing for a tab that cannot be told apart from others', () => {
    start(NO_DRAFT_TAB);
    expect(idIn(NO_DRAFT_TAB)).toBeNull();
    expect(notesInLocalStorage()).toEqual([]);
  });

  it('keeps the draft of a host without tabs to the browser tab', () => {
    const id = start(null);
    expect(notesInLocalStorage()).toEqual([]);
    expect(idIn(null)).toEqual(id);
    window.sessionStorage.clear();
    expect(idIn(null)).toBeNull();
  });

  it('clearActiveComposeLogicalId forgets that draft only (promotion → no recovery)', () => {
    const first = start('tab-1');
    const second = start('tab-1');
    const other = start('tab-2');
    clearActiveComposeLogicalId(second, 'tab-1');
    expect(idIn('tab-1')).toEqual(first);
    expect(idIn('tab-2')).toEqual(other);
  });

  it('persistActiveComposeLogicalId round-trips an explicit id (recovery re-mount)', () => {
    persistActiveComposeLogicalId('explicit-logical-id', 'tab-1');
    saveComposeDraft('explicit-logical-id', '<p>text</p>');
    expect(idIn('tab-1')).toEqual('explicit-logical-id');
  });

  it('keeps a bounded number of notes: those without a text go first, and those of this window stay', () => {
    const storage = personalStorage()!;
    const ids = Array.from({ length: 60 }, (_, i) => `other-${i}`);
    storage.setItem(COMPOSE_ACTIVE_DRAFT_ID_KEY, JSON.stringify(ids.map(id => [`tab-of-${id}`, id, ''])));
    // The last ten have no text.
    ids
      .slice(0, 50)
      .forEach(logicalId =>
        storage.setItem(composeDraftKey(logicalId), JSON.stringify({ logicalId, html: 'x', savedAt: '' }))
      );
    expect(idIn('tab-of-other-1')).toEqual('other-1');
    startNewComposeLogicalId('tab-here');

    const noted = (JSON.parse(storage.getItem(COMPOSE_ACTIVE_DRAFT_ID_KEY)!) as string[][]).map(([, id]) => id);
    expect(noted).toHaveLength(50);
    expect(ids.filter(id => !noted.includes(id))).toEqual(
      ['0', '50', '51', '52', '53', '54', '55', '56', '57', '58', '59'].map(n => `other-${n}`)
    );
  });

  it('helpers never throw when storage is unavailable', () => {
    const original = Object.getOwnPropertyDescriptor(window, 'localStorage');
    Object.defineProperty(window, 'localStorage', {
      configurable: true,
      get() {
        throw new Error('localStorage blocked');
      },
    });
    try {
      expect(() => start('tab-1')).not.toThrow();
      expect(idIn('tab-1')).toBeNull();
      expect(() => clearActiveComposeLogicalId('id', 'tab-1')).not.toThrow();
    } finally {
      if (original) Object.defineProperty(window, 'localStorage', original);
    }
  });
});

describe('getComposeLogicalIdentity — accessor derivation (FR-07b)', () => {
  it('prefers sprkDocumentId', () => {
    expect(
      getComposeLogicalIdentity({ sprkDocumentId: 'doc-1', speDriveItemId: 'drive-1', composeLogicalId: 'lid-1' })
    ).toEqual('doc-1');
  });

  it('falls to speDriveItemId when sprkDocumentId is absent', () => {
    expect(getComposeLogicalIdentity({ speDriveItemId: 'drive-1', composeLogicalId: 'lid-1' })).toEqual('drive-1');
  });

  it('guards the transient "" speDriveItemId sentinel and falls to composeLogicalId', () => {
    // Transient mounts set speDriveItemId:'' — a bare ?? would wrongly return ''.
    expect(getComposeLogicalIdentity({ speDriveItemId: '', composeLogicalId: 'lid-1' })).toEqual('lid-1');
  });

  it('returns undefined when no identity is present', () => {
    expect(getComposeLogicalIdentity({ speDriveItemId: '' })).toBeUndefined();
    expect(getComposeLogicalIdentity(null)).toBeUndefined();
    expect(getComposeLogicalIdentity(undefined)).toBeUndefined();
  });
});

describe('uniquifyForkFileName — Save As real fork (FR-07a)', () => {
  it('inserts a token before the extension', () => {
    const out = uniquifyForkFileName('Contract.docx', 'abcdef12-3456-7890');
    expect(out).toEqual('Contract (copy abcdef).docx');
  });

  it('produces DISTINCT names for distinct fork keys (collision-safe by construction)', () => {
    const a = uniquifyForkFileName('Contract.docx', 'aaaaaa11-0000');
    const b = uniquifyForkFileName('Contract.docx', 'bbbbbb22-0000');
    expect(a).not.toEqual(b);
    // and neither equals the original → the SPE PUT-by-path lands a distinct item, never a re-version
    expect(a).not.toEqual('Contract.docx');
    expect(b).not.toEqual('Contract.docx');
  });

  it('handles a name with no extension', () => {
    expect(uniquifyForkFileName('Contract', 'abcdef99')).toEqual('Contract (copy abcdef)');
  });

  it('falls back to a default base name when empty', () => {
    expect(uniquifyForkFileName('', 'abcdef99')).toEqual('Untitled document (copy abcdef).docx');
    expect(uniquifyForkFileName(undefined, 'abcdef99')).toEqual('Untitled document (copy abcdef).docx');
  });

  it('strips non-alphanumerics from the token (stable across UUID punctuation)', () => {
    // A UUID with dashes yields a clean 6-char alnum token.
    expect(uniquifyForkFileName('X.docx', '3f2a-1b9c')).toEqual('X (copy 3f2a1b).docx');
  });
});

describe('reducer — Save As fork adopts new name + logical id (FR-07a)', () => {
  it('saveSucceeded with fork fileName + composeLogicalId re-targets the forked ref', () => {
    // A mounted (loaded) original document.
    const loaded = composeWorkspaceReducer(INITIAL_STATE, {
      kind: 'mountTransient',
      docxBytes: new ArrayBuffer(8),
      fileName: 'Contract.docx',
      transientKey: 'tk-orig',
      composeLogicalId: 'lid-orig',
    });
    // Save As fork → server minted a new record; the fork carries the uniquified name + fresh logical id.
    const forked = composeWorkspaceReducer(loaded, {
      kind: 'saveSucceeded',
      sprkDocumentId: 'doc-fork',
      documentSpeId: 'spe-fork',
      etag: 'e1',
      driveId: 'd1',
      versionId: 'v1',
      fileName: 'Contract (copy 3f2a1b).docx',
      composeLogicalId: 'lid-fork',
    });
    expect(forked.documentRef?.fileName).toEqual('Contract (copy 3f2a1b).docx');
    expect(forked.documentRef?.composeLogicalId).toEqual('lid-fork'); // NEW logical id, not the original's
    expect(getComposeLogicalIdentity(forked.documentRef)).toEqual('doc-fork'); // promoted identity is distinct
  });
});

describe('reducer persist-through of composeLogicalId (FR-07b)', () => {
  it('mountTransient stamps composeLogicalId onto documentRef', () => {
    const next = composeWorkspaceReducer(INITIAL_STATE, {
      kind: 'mountTransient',
      docxBytes: new ArrayBuffer(8),
      fileName: 'x.docx',
      transientKey: 'tk-1',
      composeLogicalId: 'lid-1',
    });
    expect(next.documentRef?.composeLogicalId).toEqual('lid-1');
    expect(next.documentRef?.speDriveItemId).toEqual(''); // still transient
    expect(getComposeLogicalIdentity(next.documentRef)).toEqual('lid-1');
  });

  it('mountDraftHtml stamps composeLogicalId onto documentRef', () => {
    const next = composeWorkspaceReducer(INITIAL_STATE, {
      kind: 'mountDraftHtml',
      html: '<p>hi</p>',
      fileName: 'x.docx',
      transientKey: 'tk-1',
      composeLogicalId: 'lid-2',
    });
    expect(next.documentRef?.composeLogicalId).toEqual('lid-2');
    expect(getComposeLogicalIdentity(next.documentRef)).toEqual('lid-2');
  });

  it('FR-07c: a pendingAssistantInsert carrying an id-less-but-logical ref keeps a dedup identity', () => {
    // The task-011 call site replaces the empty `{ speDriveItemId: '' }` sentinel with a ref that
    // carries a composeLogicalId (inherited from the mounted doc, or freshly minted). Once staged
    // through the reducer, that ref still yields a non-empty dedup identity via the accessor — so the
    // id-less assistant-insert door no longer enters the save path with an empty identity.
    const staged = composeWorkspaceReducer(INITIAL_STATE, {
      kind: 'pendingAssistantInsert',
      payload: {
        type: 'compose_assistant_insert',
        documentRef: { speDriveItemId: '', composeLogicalId: 'lid-idless' },
        sourceNodeId: '',
        sourcePlaybookId: '',
        contentHtml: '<p>x</p>',
        format: 'html',
        insertMode: 'insert-at-cursor',
        requireUserConfirm: true,
        sessionId: '',
        timestamp: '2026-08-15T00:00:00.000Z',
      },
    });
    expect(staged.pendingAssistantInsert?.documentRef.composeLogicalId).toEqual('lid-idless');
    expect(getComposeLogicalIdentity(staged.pendingAssistantInsert?.documentRef)).toEqual('lid-idless');
  });

  it('saveSucceeded preserves composeLogicalId and the accessor promotes to sprkDocumentId', () => {
    const mounted = composeWorkspaceReducer(INITIAL_STATE, {
      kind: 'mountDraftHtml',
      html: '<p>hi</p>',
      fileName: 'x.docx',
      transientKey: 'tk-1',
      composeLogicalId: 'lid-3',
    });
    const saved = composeWorkspaceReducer(mounted, {
      kind: 'saveSucceeded',
      sprkDocumentId: 'doc-99',
      documentSpeId: 'spe-99',
      etag: 'etag-1',
      driveId: 'drive-9',
      versionId: 'v1',
    });
    // composeLogicalId is retained on the ref (record of prior transient identity)...
    expect(saved.documentRef?.composeLogicalId).toEqual('lid-3');
    // ...but the accessor now prefers the promoted sprkDocumentId.
    expect(getComposeLogicalIdentity(saved.documentRef)).toEqual('doc-99');
  });
});
