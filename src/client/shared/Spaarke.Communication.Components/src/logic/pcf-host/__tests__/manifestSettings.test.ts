import { readPcfManifestSettings } from '../manifestSettings';

describe('readPcfManifestSettings', () => {
  it('returns the trimmed auth inputs and shows the footer when the input is true', () => {
    expect(
      readPcfManifestSettings({
        clientAppId: { raw: '  client-id ' },
        bffAppId: { raw: 'bff-id\n' },
        apiBaseUrl: { raw: ' https://bff.example ' },
        showVersionFooter: { raw: true },
      })
    ).toEqual({
      manifestClientAppId: 'client-id',
      manifestBffAppId: 'bff-id',
      manifestApiBaseUrl: 'https://bff.example',
      showVersionFooter: true,
    });
  });

  it('returns empty auth inputs (so the bootstrap falls back to environment variables) and shows the footer when inputs are unset or null', () => {
    const expected = { manifestClientAppId: '', manifestBffAppId: '', manifestApiBaseUrl: '', showVersionFooter: true };
    expect(readPcfManifestSettings({})).toEqual(expected);
    expect(
      readPcfManifestSettings({
        clientAppId: { raw: null },
        bffAppId: { raw: null },
        apiBaseUrl: { raw: null },
        showVersionFooter: { raw: null },
      })
    ).toEqual(expected);
  });

  it('hides the footer only when the input is explicitly false', () => {
    expect(readPcfManifestSettings({ showVersionFooter: { raw: false } }).showVersionFooter).toBe(false);
  });
});
