/** ComposeDirectWidget — what the tab learns from the editor: the loaded document's name, and the document a draft became. */

import * as React from 'react';
import { render } from '@testing-library/react';

const editorProps: { current: Record<string, unknown> } = { current: {} };
const mockCaptureEditorProps = (props: Record<string, unknown>): void => {
  editorProps.current = props;
};

let mounts = 0;
const mockCountMount = (): void => {
  mounts += 1;
};

jest.mock('@spaarke/compose-components', () => {
  const ReactLib = jest.requireActual('react') as typeof React;
  const ComposeLaunchContext = ReactLib.createContext<unknown>(null);
  return {
    ComposeLaunchContext,
    ComposeWorkspace: (props: Record<string, unknown>) => {
      mockCaptureEditorProps(props);
      ReactLib.useEffect(() => mockCountMount(), []);
      return null;
    },
    useComposeLaunch: () => ReactLib.useContext(ComposeLaunchContext),
    useComposeActionBridge: () => null,
    useComposeToolbarActivation: () => undefined,
  };
});
jest.mock('@spaarke/ai-widgets', () => ({
  useAiSession: () => ({ bffBaseUrl: 'https://bff.example.test', authenticatedFetch: jest.fn() }),
}));
jest.mock('@spaarke/auth', () => ({ resolveTenantIdSync: () => 'tenant-1' }));
jest.mock('@spaarke/ui-components', () => ({ EntityCreationService: {}, cleanGuid: String, getXrm: () => undefined }));
jest.mock('../useReviewedDocumentAnalysis', () => ({ useReviewedDocumentAnalysis: () => jest.fn() }));

// eslint-disable-next-line import/first
import { ComposeLaunchContext } from '@spaarke/compose-components';
// eslint-disable-next-line import/first
import { ComposeDirectWidget } from '../ComposeDirectWidget';

const DOCUMENT = { sprkDocumentId: 'doc-1', speDriveItemId: 'item-1', speDriveId: 'drive-1', fileName: 'Synthetic.docx' };

it('puts the ids of the saved document in the place of the draft text', () => {
  const onDataChange = jest.fn();
  render(
    <ComposeDirectWidget
      widgetType="compose"
      data={{ compose: { draft: { html: '<p>x</p>' }, activeWorkType: 'agreement-analysis' } }}
      onDataChange={onDataChange}
    />
  );
  (editorProps.current.onDraftSaved as (d: typeof DOCUMENT) => void)(DOCUMENT);
  expect(onDataChange).toHaveBeenCalledWith({ compose: { ...DOCUMENT, activeWorkType: 'agreement-analysis' } });
});

it.each([
  ['an upload', { upload: { sessionId: 'session-1', sessionFileId: 'file-1' }, subDomain: 'nda' }, { subDomain: 'nda', composeSessionId: 'session-1' }],
  ['a drafted answer of the session', { draft: { ledgerRef: 'loop@t1', sessionId: 'session-1' } }, { composeSessionId: 'session-1' }],
  ['a stored document', { speDriveItemId: 'item-0', speDriveId: 'drive-0', composeSessionId: 'session-2' }, { composeSessionId: 'session-2' }],
  ['nothing', undefined, {}],
])('puts the ids of the saved document in the place of %s', (_name, compose, kept) => {
  const onDataChange = jest.fn();
  render(<ComposeDirectWidget widgetType="compose" data={{ compose }} onDataChange={onDataChange} />);
  (editorProps.current.onDraftSaved as (d: typeof DOCUMENT) => void)(DOCUMENT);
  expect(onDataChange).toHaveBeenCalledWith({ compose: { ...DOCUMENT, ...kept } });
});

it('keeps the editor of a blank tab mounted, with the follow-up of a first save, when the tab gets a document', () => {
  const onCreateOnSaveComplete = jest.fn();
  const tab = (data: object): React.JSX.Element => (
    <ComposeLaunchContext.Provider value={{ composeMode: 'editor', document: null, driveId: '', onCreateOnSaveComplete }}>
      <ComposeDirectWidget widgetType="compose" data={data} onDataChange={jest.fn()} />
    </ComposeLaunchContext.Provider>
  );
  mounts = 0;
  const { rerender } = render(tab({}));
  rerender(tab({ compose: DOCUMENT }));
  expect(mounts).toBe(1);
  expect(editorProps.current.initialDocumentRef).toMatchObject({ speDriveItemId: 'item-1' });
  expect(editorProps.current.onCreateOnSaveComplete).toBe(onCreateOnSaveComplete);
});

it('reports the name of the loaded document as the title of the tab', () => {
  const onTitleChange = jest.fn();
  render(<ComposeDirectWidget widgetType="compose" data={{ compose: DOCUMENT }} onTitleChange={onTitleChange} />);
  (editorProps.current.onDocumentLoaded as (name: string) => void)('Synthetic.docx');
  expect(onTitleChange).toHaveBeenCalledWith('Synthetic.docx');
});
