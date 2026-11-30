/**
 * RecordFormHeader tests — ebilling-r1 DEF-074 (#3367, task 2).
 *
 * Title, subtitle, status badge, ordered value-over-label fields, test ids,
 * children, and a dark-theme render.
 */

import * as React from 'react';
import { render, screen, within } from '@testing-library/react';
import { FluentProvider, webDarkTheme, webLightTheme, type Theme } from '@fluentui/react-components';

import { RecordFormHeader, type IRecordFormHeaderProps } from '../RecordFormHeader';

const renderHeader = (props: IRecordFormHeaderProps, theme: Theme = webLightTheme) =>
  render(
    <FluentProvider theme={theme}>
      <RecordFormHeader {...props} />
    </FluentProvider>
  );

const FIELDS: IRecordFormHeaderProps['fields'] = [
  { id: 'matter', label: 'Matter', value: <a href="#m">Acme v. Globex</a>, testId: 'core-link' },
  { id: 'period', label: 'Period', value: '1 Oct - 31 Oct 2026' },
  { id: 'date', label: 'Invoice date', value: '3 Nov 2026', testId: 'invoice-date' },
];

describe('RecordFormHeader', () => {
  it('render_Title_IsAnH1', () => {
    renderHeader({ title: 'Smith & Co · Invoice 1042', fields: [] });

    expect(screen.getByRole('heading', { level: 1, name: 'Smith & Co · Invoice 1042' })).toBeInTheDocument();
  });

  it('render_TitleTestId_LandsOnTheTitle', () => {
    renderHeader({ title: 'Invoice 7', titleTestId: 'review-title', fields: [] });

    expect(screen.getByTestId('review-title')).toHaveTextContent('Invoice 7');
    expect(screen.getByTestId('review-title').tagName).toBe('H1');
  });

  it('render_NoTitleTestId_HasNoTestIdAttribute', () => {
    renderHeader({ title: 'Invoice 7', fields: [] });

    expect(screen.getByRole('heading', { level: 1 })).not.toHaveAttribute('data-testid');
  });

  it('render_Subtitle_RendersWhenGivenAndNotOtherwise', () => {
    const { unmount } = renderHeader({ title: 'Invoice 7', subtitle: 'Tracking 1042.1', fields: [] });
    expect(screen.getByText('Tracking 1042.1')).toBeInTheDocument();
    unmount();

    renderHeader({ title: 'Invoice 7', fields: [] });
    expect(screen.queryByTestId('record-form-header-subtitle')).not.toBeInTheDocument();
  });

  it('render_Status_RendersAStatusBadgeWithTheTone', () => {
    renderHeader({ title: 'Invoice 7', status: { label: 'In review', tone: 'warning' }, fields: [] });

    const badge = screen.getByTestId('status-badge');
    expect(badge).toHaveTextContent('In review');
    expect(badge).toHaveAttribute('data-tone', 'warning');
  });

  it('render_NoStatus_HasNoBadge', () => {
    renderHeader({ title: 'Invoice 7', fields: [] });

    expect(screen.queryByTestId('status-badge')).not.toBeInTheDocument();
  });

  it('render_Fields_ShowValueAndLabelInOrder', () => {
    renderHeader({ title: 'Invoice 7', fields: FIELDS });

    const list = screen.getByTestId('record-form-header-fields');
    const cells = within(list).getAllByTestId(/^record-form-header-field-/);
    expect(cells.map(cell => cell.getAttribute('data-testid'))).toEqual([
      'record-form-header-field-matter',
      'record-form-header-field-period',
      'record-form-header-field-date',
    ]);

    // Each cell holds its label (dt) and value (dd); the value is drawn above the label.
    expect(within(cells[0]).getByText('Matter').tagName).toBe('DT');
    expect(within(cells[0]).getByRole('link', { name: 'Acme v. Globex' })).toBeInTheDocument();
    expect(within(cells[1]).getByText('Period')).toBeInTheDocument();
    expect(within(cells[1]).getByText('1 Oct - 31 Oct 2026').tagName).toBe('DD');
    expect(within(cells[2]).getByText('Invoice date')).toBeInTheDocument();
    expect(within(cells[2]).getByText('3 Nov 2026')).toBeInTheDocument();
  });

  it('render_FieldTestIds_LandOnTheValueElements', () => {
    renderHeader({ title: 'Invoice 7', fields: FIELDS });

    expect(screen.getByTestId('core-link')).toContainElement(screen.getByRole('link', { name: 'Acme v. Globex' }));
    expect(screen.getByTestId('invoice-date')).toHaveTextContent('3 Nov 2026');
    expect(screen.getByTestId('invoice-date').tagName).toBe('DD');
  });

  it('render_NoFields_RendersNoFieldList', () => {
    renderHeader({ title: 'Invoice 7', fields: [] });

    expect(screen.queryByTestId('record-form-header-fields')).not.toBeInTheDocument();
  });

  it('render_Children_RenderUnderTheTitle', () => {
    renderHeader({
      title: 'Invoice 7',
      fields: [],
      children: <div data-testid="firm-row">Firm: Smith & Co</div>,
    });

    const row = screen.getByTestId('firm-row');
    expect(row).toHaveTextContent('Firm: Smith & Co');
    const title = screen.getByRole('heading', { level: 1 });
    // Document order: the title comes before the rows under it.
    expect(title.compareDocumentPosition(row) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('render_NoChildren_RendersNoBody', () => {
    const { container } = renderHeader({ title: 'Invoice 7', fields: [] });

    expect(container.querySelectorAll('header > div')).toHaveLength(1);
  });

  it('render_DarkTheme_RendersWithoutConsoleErrors', () => {
    const consoleError = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    try {
      renderHeader(
        {
          title: 'Invoice 7',
          status: { label: 'Approved', tone: 'success' },
          subtitle: 'Tracking 1042.1',
          fields: FIELDS,
          children: <span>row</span>,
        },
        webDarkTheme
      );

      expect(screen.getByRole('heading', { level: 1, name: 'Invoice 7' })).toBeInTheDocument();
      expect(screen.getByTestId('record-form-header-fields')).toBeInTheDocument();
      expect(consoleError).not.toHaveBeenCalled();
    } finally {
      consoleError.mockRestore();
    }
  });
});
