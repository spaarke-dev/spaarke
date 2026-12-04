/**
 * Task 150 (spaarkeai-word-add-in-r1, owner 2026-12-03): every link the add-in builds to open an existing record
 * opens it in the full Spaarke app. "for any of the 'open in Spaarke' links, they always open in 'navbar=off' it
 * would be better if the link just opened the record in the full app. this should be for all -- so view Document,
 * view Record, copy Link". One builder serves them all (pane buttons, Copy Link, the Quick Save dialog, Find, To Do,
 * the Email tab, links in sent email), so these tests pin that builder and the opener that uses it.
 */

import { buildOpenRecordUrl, openRecord } from '../openRecordLauncher';
import { buildQuickSaveRecordLink } from '../quickSaveHelpers';

const ORG = 'https://spaarkedev1.crm.dynamics.com';
const ID = '2bcfc5d2-0000-4000-8000-000000000001';

describe('Record links open the full Spaarke app (task 150)', () => {
  it('buildOpenRecordUrl_Document_HasNoNavbarParameter', () => {
    const url = new URL(buildOpenRecordUrl(ORG, 'sprk_document', ID, 'sprk_MatterManagement'));
    expect(url.searchParams.has('navbar')).toBe(false);
    expect(url.searchParams.get('appname')).toBe('sprk_MatterManagement');
    expect(url.searchParams.get('etn')).toBe('sprk_document');
    expect(url.searchParams.get('id')).toBe(ID);
    expect(url.searchParams.get('pagetype')).toBe('entityrecord');
  });

  it('buildOpenRecordUrl_RecordWithoutApp_HasNoNavbarParameter', () => {
    expect(buildOpenRecordUrl(ORG, 'sprk_matter', ID)).toBe(
      `${ORG}/main.aspx?etn=sprk_matter&id=${ID}&pagetype=entityrecord`
    );
  });

  it('openRecord_ViewRecordButton_OpensTheFullAppUrl', () => {
    const opener = jest.fn();
    const result = openRecord(
      { orgUrl: ORG, entityType: 'sprk_matter', recordId: `{${ID.toUpperCase()}}`, appName: 'sprk_MatterManagement' },
      opener
    );
    expect(result.opened).toBe(true);
    expect(opener).toHaveBeenCalledWith(
      `${ORG}/main.aspx?appname=sprk_MatterManagement&etn=sprk_matter&id=${ID}&pagetype=entityrecord`
    );
  });

  it('buildQuickSaveRecordLink_QuickSaveDialogLink_HasNoNavbarParameter', () => {
    const url = buildQuickSaveRecordLink(ORG, 'sprk_MatterManagement', ID);
    expect(url).not.toBeNull();
    expect(url).not.toContain('navbar');
  });
});
