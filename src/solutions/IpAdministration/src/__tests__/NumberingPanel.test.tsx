import '@testing-library/jest-dom';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { NumberingPanel } from '../components/NumberingPanel';
import { bad, fakeApi, numbering } from './testKit';

const NOW = new Date(2027, 2, 1);
const renderPanel = (api = fakeApi(), initial = numbering) => {
  render(
    <FluentProvider theme={webLightTheme}>
      <NumberingPanel api={api} initial={initial} now={NOW} />
    </FluentProvider>
  );
  return api;
};
const typePattern = (value: string) => fireEvent.change(screen.getByTestId('numbering-pattern'), { target: { value } });

describe('NumberingPanel', () => {
  it('shows the saved pattern and an example, and the example follows each keystroke', () => {
    renderPanel();
    expect(screen.getByTestId('numbering-pattern')).toHaveValue('{type}{yyyy}-{seq:4}');
    expect(screen.getByTestId('numbering-example')).toHaveTextContent('P2027-0012');
    typePattern('{client}-{type}{yy}-{seq:5}');
    expect(screen.getByTestId('numbering-example')).toHaveTextContent('ACME-P27-00012');
  });

  it('an unusable pattern shows a reason in place of the example, and is not blocked from the BFF', async () => {
    const api = renderPanel(fakeApi({ setNumbering: jest.fn(async () => bad({ status: 400, errorCode: 'ip_key_change_invalid', detail: 'Nothing was changed: the numbering pattern has no {seq:n} token' })) }));
    typePattern('{type}');
    expect(screen.getByTestId('numbering-example')).toHaveTextContent(/needs one \{seq:n\}/);
    fireEvent.click(screen.getByTestId('numbering-save'));
    // The BFF's sentence, as it came.
    expect(await screen.findByTestId('numbering-error')).toHaveTextContent('Nothing was changed: the numbering pattern has no {seq:n} token');
    expect(api.setNumbering).toHaveBeenCalledWith('{type}', 'firm');
    expect(screen.queryByTestId('numbering-success')).toBeNull();
  });

  it('Save sends the pattern and scope, then says only later families are affected', async () => {
    const api = renderPanel();
    expect(screen.getByTestId('numbering-save')).toBeDisabled();
    typePattern('{client}-{seq:4}');
    fireEvent.click(screen.getByLabelText(/^Client: one sequence per client/));
    fireEvent.click(screen.getByTestId('numbering-save'));
    await waitFor(() => expect(api.setNumbering).toHaveBeenCalledWith('{client}-{seq:4}', 'client'));
    expect(await screen.findByTestId('numbering-success')).toHaveTextContent('Existing numbers are unchanged');
    expect(screen.getByTestId('numbering-save')).toBeDisabled();
  });

  it('a stored pattern that does not parse is reported and the editor starts empty', () => {
    renderPanel(fakeApi(), { pattern: null, scope: null, problem: 'the numbering pattern is empty' });
    expect(screen.getByTestId('numbering-stored-problem')).toHaveTextContent('the numbering pattern is empty');
    expect(screen.getByTestId('numbering-pattern')).toHaveValue('');
    expect(screen.getByTestId('numbering-save')).toBeDisabled();
  });
});
