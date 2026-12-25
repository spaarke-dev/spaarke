import {
  BRIDGE_REDIRECT_WEB_RESOURCE,
  PASSIVE_REDIRECT_WEB_RESOURCE,
  msalMajorVersion,
  redirectWebResourceFor,
  resolveRedirectUri,
} from '../src/redirectPage';

const ORG = 'https://contoso.crm.dynamics.com';

describe('redirectPage (#3691)', () => {
  it.each([
    ['3.27.0', 3],
    ['4.30.0', 4],
    ['5.12.0', 5],
    [' 6.0.0-beta.1', 6],
    ['x.1', null],
    ['', null],
    [undefined, null],
    [5, null],
  ])('msalMajorVersion(%p) is %p', (input, expected) => {
    expect(msalMajorVersion(input)).toBe(expected);
  });

  it('uses the passive page for 3.x and 4.x and the bridge for 5.x, later and unknown', () => {
    expect(redirectWebResourceFor('3.30.0')).toBe(PASSIVE_REDIRECT_WEB_RESOURCE);
    expect(redirectWebResourceFor('4.28.2')).toBe(PASSIVE_REDIRECT_WEB_RESOURCE);
    expect(redirectWebResourceFor('5.6.2')).toBe(BRIDGE_REDIRECT_WEB_RESOURCE);
    expect(redirectWebResourceFor('6.1.0')).toBe(BRIDGE_REDIRECT_WEB_RESOURCE);
    expect(redirectWebResourceFor(undefined)).toBe(BRIDGE_REDIRECT_WEB_RESOURCE);
  });

  it.each([ORG, `${ORG}/`, 'https://CONTOSO.crm.dynamics.com'])(
    'replaces the bare org origin %p inside Dataverse',
    configured => {
      expect(resolveRedirectUri(configured, '4.30.0', true, ORG).toLowerCase()).toBe(
        `${ORG}/WebResources/${PASSIVE_REDIRECT_WEB_RESOURCE}`.toLowerCase()
      );
      expect(resolveRedirectUri(configured, '5.12.0', true, ORG).toLowerCase()).toBe(
        `${ORG}/WebResources/${BRIDGE_REDIRECT_WEB_RESOURCE}`.toLowerCase()
      );
    }
  );

  it.each([
    ['outside Dataverse', ORG, false, ORG],
    ['a page with a path', `${ORG}/WebResources/custom.html`, true, ORG],
    ['a query', `${ORG}/?x=1`, true, ORG],
    ['a fragment', `${ORG}/#x`, true, ORG],
    ['another origin', 'https://other.crm.dynamics.com', true, ORG],
    ['not a URL', 'not a url', true, ORG],
    ['empty', '', true, ORG],
    ['no window origin', ORG, true, ''],
  ])('leaves the configured value alone for %s', (_label, configured, inDataverse, origin) => {
    expect(resolveRedirectUri(configured as string, '5.12.0', inDataverse as boolean, origin as string)).toBe(
      configured
    );
  });
});
