import '@testing-library/jest-dom';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { RenumberPanel } from '../components/RenumberPanel';
import { bad, fakeApi, fakeReads, RIGHT_ID } from './testKit';

const renderPanel = (api = fakeApi(), reads = fakeReads()) => {
  render(
    <FluentProvider theme={webLightTheme}>
      <RenumberPanel api={api} reads={reads} />
    </FluentProvider>
  );
  return { api, reads };
};

async function openCard() {
  fireEvent.change(screen.getByTestId('renumber-search'), { target: { value: 'FAM-0001' } });
  fireEvent.click(screen.getByTestId('renumber-search-button'));
  fireEvent.click(await screen.findByRole('button', { name: 'Renumber FAM-0001-US01C' }));
  return screen.findByTestId('renumber-card');
}

describe('RenumberPanel', () => {
  it('finds a record by number, shows its number and earlier numbers', async () => {
    const { reads } = renderPanel();
    const card = await openCard();
    expect(reads.findRecords).toHaveBeenCalledWith('right', 'FAM-0001');
    expect(within(card).getByTestId('renumber-current')).toHaveTextContent('FAM-0001-US01C');
    expect(within(card).getByTestId('renumber-aliases')).toHaveTextContent('OLD-1');
  });

  it('nothing is written before Confirm: the modal shows old and new and Cancel changes nothing', async () => {
    const { api } = renderPanel();
    await openCard();
    fireEvent.change(screen.getByTestId('renumber-new'), { target: { value: ' FAM-0001-US09C ' } });
    fireEvent.click(screen.getByTestId('renumber-start'));

    expect(await screen.findByTestId('renumber-confirm-old')).toHaveTextContent('FAM-0001-US01C');
    expect(screen.getByTestId('renumber-confirm-new')).toHaveTextContent('FAM-0001-US09C');
    expect(screen.getByTestId('renumber-confirm')).toHaveTextContent('kept as an alias');
    expect(api.renumber).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByTestId('renumber-confirm')).toBeNull());
    expect(api.renumber).not.toHaveBeenCalled();
  });

  it('Confirm renumbers once and then shows the new number with the old one as an alias', async () => {
    const { api } = renderPanel();
    await openCard();
    fireEvent.change(screen.getByTestId('renumber-new'), { target: { value: 'FAM-0001-US09C' } });
    fireEvent.click(screen.getByTestId('renumber-start'));
    await screen.findByTestId('renumber-confirm');
    fireEvent.click(screen.getByRole('button', { name: 'Renumber' }));

    await waitFor(() => expect(api.renumber).toHaveBeenCalledTimes(1));
    expect(api.renumber).toHaveBeenCalledWith('right', RIGHT_ID, 'FAM-0001-US09C');
    expect(await screen.findByTestId('renumber-success')).toHaveTextContent('Renumbered. The right is now FAM-0001-US09C, and FAM-0001-US01C is kept as an alias.');
    expect(screen.getByTestId('renumber-current')).toHaveTextContent('FAM-0001-US09C');
    expect(screen.getByTestId('renumber-aliases')).toHaveTextContent('OLD-1, FAM-0001-US01C');
  });

  it('a number another record holds is the BFF refusal, shown, and the number stays', async () => {
    const api = fakeApi({ renumber: jest.fn(async () => bad({ status: 409, errorCode: 'ip_number_collision', detail: 'Another IP right already has that reference number, so nothing was changed.' })) });
    renderPanel(api);
    await openCard();
    fireEvent.change(screen.getByTestId('renumber-new'), { target: { value: 'TAKEN-1' } });
    fireEvent.click(screen.getByTestId('renumber-start'));
    await screen.findByTestId('renumber-confirm');
    fireEvent.click(screen.getByRole('button', { name: 'Renumber' }));
    expect(await screen.findByTestId('renumber-error')).toHaveTextContent('Another IP right already has that reference number');
    expect(screen.getByTestId('renumber-current')).toHaveTextContent('FAM-0001-US01C');
  });

  it('the same number, or none, cannot be started', async () => {
    renderPanel();
    await openCard();
    expect(screen.getByTestId('renumber-start')).toBeDisabled();
    fireEvent.change(screen.getByTestId('renumber-new'), { target: { value: 'FAM-0001-US01C' } });
    expect(screen.getByTestId('renumber-start')).toBeDisabled();
  });

  it('switching to families searches families; a failed search is an error, a short term no call', async () => {
    const reads = fakeReads({ findRecords: jest.fn().mockResolvedValueOnce({ ok: false }) });
    renderPanel(fakeApi(), reads);
    fireEvent.click(screen.getByLabelText('An IP family'));
    expect(screen.getByTestId('renumber-search-button')).toBeDisabled();
    fireEvent.change(screen.getByTestId('renumber-search'), { target: { value: 'FA' } });
    fireEvent.click(screen.getByTestId('renumber-search-button'));
    expect(await screen.findByTestId('renumber-search-failed')).toBeInTheDocument();
    expect(reads.findRecords).toHaveBeenCalledWith('family', 'FA');
  });
});
