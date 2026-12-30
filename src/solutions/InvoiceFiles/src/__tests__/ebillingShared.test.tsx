/**
 * The e-billing pages' shared `toFailure` (`src/solutions/_ebilling-shared/apiFailure.ts`, #2965). Lives here because this page has the jsdom +
 * Testing Library setup; the shared folder has no toolchain of its own. The auth + theme bootstrap the pages also share moved into
 * `@spaarke/ui-components` (#3052), with its tests (`utils/__tests__/codePageBootstrap.test.tsx`).
 */

import { ApiError, AuthError } from '@spaarke/auth';
import { toFailure as sharedToFailure } from '../../../_ebilling-shared/apiFailure';
import { toFailure as invoiceFilesToFailure } from '../services/invoiceFilesApi';

describe('toFailure (the one shared copy)', () => {
  it('is the very function this page exports', () => {
    expect(invoiceFilesToFailure).toBe(sharedToFailure);
  });

  it('maps a non-Error rejection to status 0 with no detail', () => {
    expect(sharedToFailure('boom')).toEqual({ status: 0, errorCode: null, detail: null, signInFailed: false });
  });

  it('keeps the ProblemDetails errorCode and detail of an ApiError, and flags an exhausted sign-in', () => {
    const f = sharedToFailure(new ApiError('HTTP 409', 409, { errorCode: 'file_scan_pending', detail: 'still scanning' } as never));
    expect(f).toMatchObject({ status: 409, errorCode: 'file_scan_pending', detail: 'still scanning', signInFailed: false });
    expect(sharedToFailure(new AuthError('no token'))).toMatchObject({ status: 0, signInFailed: true });
  });
});
