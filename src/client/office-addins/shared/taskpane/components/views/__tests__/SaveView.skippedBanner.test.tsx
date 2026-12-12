/**
 * Task 145 (follow-up): `SaveView` provides the capture function the save uses and shows, in its own warning banner, what
 * an EMAIL save left out. A caller that reports what it left out itself (the add's hashing read, `reportSkipped: false`)
 * must not also raise that banner — the attachment was shown twice, there and in the outcome banner.
 */
import { useContext } from 'react';
import { act, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { SaveView } from '../SaveView';
import { SaveFlow } from '../../SaveFlow';
import { EmailContentCaptureContext, type CaptureEmailContent } from '../../../hooks/emailContentCaptureContext';
import type { IHostAdapter } from '@shared/adapters/IHostAdapter';
import type { AttachmentInfo, HostCapabilities } from '@shared/adapters/types';

let providedCapture: CaptureEmailContent | undefined;

jest.mock('../../SaveFlow', () => ({ SaveFlow: jest.fn(() => null) }));
const mockedSaveFlow = SaveFlow as unknown as jest.Mock;

const CAPABILITIES = {
  canGetAttachments: true,
  canGetRecipients: true,
  canGetSender: true,
  canGetDocumentContent: false,
  canGetDocumentUrl: false,
  canReadDocumentStamp: false,
  canWriteDocumentStamp: false,
  canSaveAsPdf: false,
  canSaveAsEml: true,
  canInsertLink: false,
  canAttachFile: false,
  canOpenBrowserWindow: false,
  canComposeEmail: false,
  canEmailFromPane: false,
  canShowLinkedTodos: true,
  canSuggestRelatedRecords: true,
  canProvideDocumentName: false,
  canDetectDocumentChanges: false,
  canOpenDesktopWord: false,
  minApiVersion: '1.5',
  supportedRequirementSet: 'Mailbox 1.8',
} as HostCapabilities;

const CLOUD: AttachmentInfo = {
  id: 'c',
  name: 'Plan.docx',
  contentType: 'application/octet-stream',
  size: 3,
  isInline: false,
  attachmentType: 'cloud',
};

function adapter(): IHostAdapter {
  return {
    getHostType: () => 'outlook',
    getItemId: jest.fn().mockResolvedValue('<msg@contoso.com>'),
    getItemType: () => 'email',
    getSubject: jest.fn().mockResolvedValue('Re: Filing'),
    getBody: jest.fn().mockResolvedValue({ content: '<p>Hi</p>', type: 'html' }),
    getAttachments: jest.fn().mockResolvedValue([CLOUD]),
    getAttachmentContent: jest.fn(),
    getSenderEmail: jest.fn().mockResolvedValue('counsel@contoso.com'),
    getRecipients: jest.fn().mockResolvedValue([]),
    getDocumentContent: jest.fn(),
    getDocumentUrl: jest.fn().mockResolvedValue(null),
    readDocumentStamp: jest.fn().mockResolvedValue(null),
    writeDocumentStamp: jest.fn(),
    getCapabilities: () => CAPABILITIES,
    initialize: jest.fn().mockResolvedValue(undefined),
    isInitialized: () => true,
    insertLink: jest.fn(),
    attachFile: jest.fn(),
    composeNewEmail: jest.fn(),
    registerDocumentChangeHandler: jest.fn().mockResolvedValue(() => undefined),
  };
}

beforeEach(() => {
  providedCapture = undefined;
  mockedSaveFlow.mockReset();
  mockedSaveFlow.mockImplementation(() => {
    // eslint-disable-next-line react-hooks/rules-of-hooks -- this mock IS a component; React calls it as one
    providedCapture = useContext(EmailContentCaptureContext);
    return null;
  });
  render(
    <FluentProvider theme={webLightTheme}>
      <SaveView
        hostAdapter={adapter()}
        getAccessToken={jest.fn().mockResolvedValue('token')}
        apiBaseUrl="https://bff"
      />
    </FluentProvider>
  );
});

describe('SaveView — who reports an attachment the capture left out (task 145)', () => {
  it('an email save (no option) shows it in the "not saved" banner, as before', async () => {
    await waitFor(() => expect(providedCapture).toBeDefined());

    await act(async () => {
      await providedCapture!([CLOUD], new Set(['c']));
    });

    expect(await screen.findByTestId('save-skipped-attachments')).toHaveTextContent('"Plan.docx" was not saved');
  });

  it("the add's hashing read (reportSkipped: false) leaves the banner alone, and returns the skipped one for the caller", async () => {
    await waitFor(() => expect(providedCapture).toBeDefined());

    let captured: Awaited<ReturnType<CaptureEmailContent>> | undefined;
    await act(async () => {
      captured = await providedCapture!([CLOUD], new Set(['c']), { reportSkipped: false });
    });

    expect(captured?.skipped.map(s => s.name)).toEqual(['Plan.docx']);
    expect(screen.queryByTestId('save-skipped-attachments')).toBeNull();
  });

  it("it also leaves an email save's banner as it was (neither cleared nor replaced)", async () => {
    await waitFor(() => expect(providedCapture).toBeDefined());

    await act(async () => {
      await providedCapture!([CLOUD], new Set(['c']));
    });
    await screen.findByTestId('save-skipped-attachments');
    await act(async () => {
      await providedCapture!([], new Set(), { reportSkipped: false });
    });

    expect(screen.getByTestId('save-skipped-attachments')).toHaveTextContent('"Plan.docx" was not saved');
  });
});
