import '@testing-library/jest-dom';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { IpAdministrationPage } from '../components/IpAdministrationPage';
import { bad, fakeApi, fakeReads } from './testKit';

const renderPage = (api = fakeApi(), reads = fakeReads()) => {
  render(
    <FluentProvider theme={webLightTheme}>
      <IpAdministrationPage api={api} reads={reads} now={new Date(2027, 0, 1)} />
    </FluentProvider>
  );
  return { api, reads };
};

describe('IpAdministrationPage gate', () => {
  it('a non-administrator (403) sees the refusal and no editable control, and nothing is read', async () => {
    const api = fakeApi({ getNumbering: jest.fn(async () => bad({ status: 403, errorCode: 'ip_administrator_required', detail: 'Not permitted' })) });
    const { reads } = renderPage(api);
    expect(await screen.findByTestId('ipadmin-refused')).toHaveTextContent('IP administration is for IP administrators.');
    expect(screen.queryByRole('textbox')).toBeNull();
    expect(screen.queryByRole('switch')).toBeNull();
    expect(screen.queryByRole('tab')).toBeNull();
    expect(screen.queryByRole('button')).toBeNull();
    expect(reads.filingTypes).not.toHaveBeenCalled();
    expect(reads.findRecords).not.toHaveBeenCalled();
    expect(api.changeFilingType).not.toHaveBeenCalled();
  });

  it('a failure that is not a refusal is a retry, never the editing screen', async () => {
    const getNumbering = jest.fn().mockResolvedValueOnce(bad({ status: 503 })).mockResolvedValueOnce({ ok: true, value: { pattern: 'a-{seq:2}', scope: 'firm', problem: null } });
    renderPage(fakeApi({ getNumbering }));
    expect(await screen.findByTestId('ipadmin-error')).toBeInTheDocument();
    expect(screen.queryByRole('tab')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByTestId('ipadmin-page')).toBeInTheDocument();
  });

  it('an administrator gets the four tabs, filing types first, and the numbering the gate read', async () => {
    const { reads } = renderPage();
    expect(await screen.findByTestId('ipadmin-page')).toBeInTheDocument();
    expect(await screen.findByTestId('filing-types-panel')).toBeInTheDocument();
    expect(reads.filingTypes).toHaveBeenCalledTimes(1);

    fireEvent.click(screen.getByRole('tab', { name: 'Numbering' }));
    expect(await screen.findByTestId('numbering-panel')).toBeInTheDocument();
    expect(screen.getByTestId('numbering-pattern')).toHaveValue('{type}{yyyy}-{seq:4}');

    fireEvent.click(screen.getByRole('tab', { name: 'Renumber' }));
    await waitFor(() => expect(screen.getByTestId('renumber-panel')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('tab', { name: 'Unfinished follow-ups' }));
    expect(await screen.findByTestId('unfinished-nothing')).toHaveTextContent('Nothing is unfinished.');
  });
});
