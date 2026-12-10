import '@testing-library/jest-dom';
import { render, screen, within, fireEvent, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { FilingTypesPanel, changeOf, draftProblem } from '../components/FilingTypesPanel';
import { bad, fakeApi, fakeReads, filingTypes, ok } from './testKit';

const renderPanel = (api = fakeApi(), reads = fakeReads()) => {
  render(
    <FluentProvider theme={webLightTheme}>
      <FilingTypesPanel api={api} reads={reads} />
    </FluentProvider>
  );
  return { api, reads };
};

const rowOf = async (code: string) => within(await screen.findByTestId(`filing-type-${code}`));

describe('FilingTypesPanel', () => {
  it('lists every filing type, hidden ones included, with the code and Spaarke columns as text', async () => {
    renderPanel();
    const con = await rowOf('US-PAT-CON');
    const prv = await rowOf('US-PAT-PRV');
    expect(con.getByText('Continuation')).toBeInTheDocument();
    expect(prv.getByText('Provisional')).toBeInTheDocument();
    // The only controls of a row are the firm's two text boxes, its hidden switch and Save: nothing for code, offices, parent rule or Spaarke's name.
    for (const row of [con, prv]) {
      expect(row.getAllByRole('textbox')).toHaveLength(2);
      expect(row.getAllByRole('switch')).toHaveLength(1);
      expect(row.getAllByRole('button')).toHaveLength(1);
    }
    expect(prv.getByRole('switch')).toBeChecked();
    expect(prv.getByLabelText('Your name for US-PAT-PRV')).toHaveValue('Our provisional');
  });

  it('Save is off until something changes, and sends only the firm columns that changed', async () => {
    const { api } = renderPanel();
    const con = await rowOf('US-PAT-CON');
    const save = con.getByRole('button', { name: 'Save for US-PAT-CON' });
    expect(save).toBeDisabled();

    fireEvent.change(con.getByLabelText('Your name for US-PAT-CON'), { target: { value: '  Our continuation ' } });
    fireEvent.change(con.getByLabelText('Your suffix for US-PAT-CON'), { target: { value: 'CX' } });
    expect(save).toBeEnabled();
    fireEvent.click(save);

    await waitFor(() => expect(api.changeFilingType).toHaveBeenCalledTimes(1));
    expect(api.changeFilingType).toHaveBeenCalledWith('11111111-1111-4111-8111-111111111111', { firmName: 'Our continuation', firmSuffix: 'CX' });
    expect(await screen.findByTestId('filing-types-success')).toHaveTextContent('US-PAT-CON saved.');
    // Saved: the row is clean again.
    await waitFor(() => expect(con.getByRole('button', { name: 'Save for US-PAT-CON' })).toBeDisabled());
    expect(con.getByLabelText('Your name for US-PAT-CON')).toHaveValue('Our continuation');
  });

  it('hiding sends hidden alone; clearing a name sends null', async () => {
    const { api } = renderPanel();
    const prv = await rowOf('US-PAT-PRV');
    fireEvent.click(prv.getByRole('switch'));
    fireEvent.change(prv.getByLabelText('Your name for US-PAT-PRV'), { target: { value: '   ' } });
    fireEvent.click(prv.getByRole('button', { name: 'Save for US-PAT-PRV' }));
    await waitFor(() => expect(api.changeFilingType).toHaveBeenCalledWith('22222222-2222-4222-8222-222222222222', { firmName: null, hidden: false }));
  });

  it("the BFF's refusal is shown with the row's code, and the row stays dirty", async () => {
    const api = fakeApi({ changeFilingType: jest.fn(async () => bad({ status: 400, errorCode: 'ip_reference_row_protected', detail: "'sprk_code' is Spaarke reference data." })) });
    renderPanel(api);
    const con = await rowOf('US-PAT-CON');
    fireEvent.change(con.getByLabelText('Your name for US-PAT-CON'), { target: { value: 'X' } });
    fireEvent.click(con.getByRole('button', { name: 'Save for US-PAT-CON' }));
    expect(await screen.findByTestId('filing-types-error')).toHaveTextContent("US-PAT-CON: 'sprk_code' is Spaarke reference data.");
    expect(con.getByRole('button', { name: 'Save for US-PAT-CON' })).toBeEnabled();
  });

  it('a suffix with a symbol cannot be saved and nothing is sent', async () => {
    const { api } = renderPanel();
    const con = await rowOf('US-PAT-CON');
    fireEvent.change(con.getByLabelText('Your suffix for US-PAT-CON'), { target: { value: 'C-1' } });
    expect(con.getByRole('button', { name: 'Save for US-PAT-CON' })).toBeDisabled();
    expect(api.changeFilingType).not.toHaveBeenCalled();
  });

  it('a failed read is an error with Retry, not an empty list', async () => {
    const reads = fakeReads({ filingTypes: jest.fn().mockResolvedValueOnce({ ok: false }).mockResolvedValueOnce({ ok: true, value: filingTypes, complete: true }) });
    renderPanel(fakeApi(), reads);
    expect(await screen.findByTestId('filing-types-load-failed')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByTestId('filing-type-US-PAT-CON')).toBeInTheDocument();
  });

  it('the filter narrows the list', async () => {
    renderPanel();
    await screen.findByTestId('filing-type-US-PAT-CON');
    fireEvent.change(screen.getByLabelText('Filter filing types'), { target: { value: 'provisional' } });
    expect(screen.queryByTestId('filing-type-US-PAT-CON')).toBeNull();
    expect(screen.getByTestId('filing-type-US-PAT-PRV')).toBeInTheDocument();
  });
});

describe('changeOf and draftProblem', () => {
  const row = filingTypes[1];
  it('no change is null; a blank clears; trimmed values compare', () => {
    expect(changeOf(row, { firmName: 'Our provisional', firmSuffix: 'PV', hidden: true })).toBeNull();
    expect(changeOf(row, { firmName: ' Our provisional ', firmSuffix: 'PV', hidden: true })).toBeNull();
    expect(changeOf(row, { firmName: '', firmSuffix: 'PV', hidden: true })).toEqual({ firmName: null });
    expect(changeOf(row, { firmName: 'Our provisional', firmSuffix: '', hidden: false })).toEqual({ firmSuffix: null, hidden: false });
  });
  it('limits', () => {
    expect(draftProblem({ firmName: 'x'.repeat(201), firmSuffix: '', hidden: false })).toMatch(/200/);
    expect(draftProblem({ firmName: '', firmSuffix: 'ABCDEFGHIJK', hidden: false })).toMatch(/10/);
    expect(draftProblem({ firmName: 'ok', firmSuffix: 'A1', hidden: false })).toBeNull();
    void ok;
  });
});
