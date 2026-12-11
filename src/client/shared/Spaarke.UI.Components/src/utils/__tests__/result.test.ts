/**
 * The ONE test of the shared Result helpers (#3100). The same `ok` / `fail` / `tryCatch` used to be
 * declared in LegalWorkspace (`types/result.ts`) and in `@spaarke/daily-briefing-components`
 * (`types/notifications.ts`); both now re-export `utils/result`, so this is the only place the behaviour is pinned.
 */

import * as fs from 'fs';
import * as path from 'path';
import { ok, fail, tryCatch } from '../result';
import type { IResult } from '../result';

describe('ok / fail', () => {
  it('ok wraps data in a success result', () => {
    expect(ok(42)).toEqual({ success: true, data: 42 });
  });

  it('fail builds a failure result with code, message and raw', () => {
    const raw = { status: 404 };
    expect(fail('NOT_FOUND', 'No such record', raw)).toEqual({
      success: false,
      error: { code: 'NOT_FOUND', message: 'No such record', raw },
    });
  });

  it('fail leaves raw undefined when none is given', () => {
    expect(fail('X', 'y').error.raw).toBeUndefined();
  });

  it('narrows on the success discriminant', () => {
    const result: IResult<string> = ok('a');
    if (result.success) {
      expect(result.data).toBe('a');
    } else {
      throw new Error('expected a success result');
    }
  });
});

describe('tryCatch', () => {
  it('returns a success result with the resolved value', async () => {
    await expect(tryCatch(async () => ({ id: '1' }))).resolves.toEqual({ success: true, data: { id: '1' } });
  });

  it('uses the Error message and keeps the rejection in raw', async () => {
    const boom = new Error('boom');
    const result = await tryCatch(() => Promise.reject(boom), 'READ_FAILED');
    expect(result).toEqual({ success: false, error: { code: 'READ_FAILED', message: 'boom', raw: boom } });
  });

  it('reads the message of a plain Xrm.WebApi-style rejection object', async () => {
    const rejection = { errorCode: -2147220969, message: 'Entity does not exist' };
    const result = await tryCatch(() => Promise.reject(rejection));
    expect(result).toEqual({
      success: false,
      error: { code: 'UNKNOWN_ERROR', message: 'Entity does not exist', raw: rejection },
    });
  });

  it('uses a string rejection as the message', async () => {
    const result = await tryCatch(() => Promise.reject('plain text'), 'E');
    expect(result).toEqual({ success: false, error: { code: 'E', message: 'plain text', raw: 'plain text' } });
  });

  it.each([
    ['an object with a non-string message', { message: 7 }],
    ['a non-string message beside a numeric errorCode', { errorCode: 1, message: 7 }],
    [
      'a getter that returns a non-string message',
      {
        get message() {
          return 7;
        },
      },
    ],
    ['an empty object', {}],
    ['undefined', undefined],
    ['null', null],
    ['a number', 12],
  ])('falls back to the generic message for %s', async (_label, rejection) => {
    const result = await tryCatch(() => Promise.reject(rejection));
    expect(result).toEqual({
      success: false,
      error: { code: 'UNKNOWN_ERROR', message: 'An unexpected error occurred.', raw: rejection },
    });
  });

  it('turns a synchronous throw inside the callback into a failure result', async () => {
    const result = await tryCatch(() => {
      throw new Error('sync');
    }, 'SYNC');
    expect(result).toMatchObject({ success: false, error: { code: 'SYNC', message: 'sync' } });
  });
});

describe('pcf-safe entry (static: loading the whole pcf-safe barrel needs @spaarke/auth built)', () => {
  const read = (rel: string) => fs.readFileSync(path.join(__dirname, rel), 'utf8');

  it('pcf-safe.ts re-exports the result helpers and types from this module', () => {
    const pcfSafeSource = read('../../pcf-safe.ts');
    expect(pcfSafeSource).toMatch(/export \{ ok, fail, tryCatch \} from '\.\/utils\/result';/);
    const typeBlock = /export type \{([^}]*)\} from '\.\/utils\/result';/.exec(pcfSafeSource);
    expect(typeBlock).not.toBeNull();
    const exported = typeBlock![1]
      .split(',')
      .map(s => s.trim())
      .filter(Boolean)
      .sort();
    expect(exported).toEqual(['IFailureResult', 'IResult', 'IResultError', 'ISuccessResult']);
  });

  it('pcf-safe.ts re-exports the minimal Web API types', () => {
    const pcfSafeSource = read('../../pcf-safe.ts');
    const typeBlock = /export type \{([^}]*)\} from '\.\/types\/WebApiLike';/.exec(pcfSafeSource);
    expect(typeBlock).not.toBeNull();
    const exported = typeBlock![1]
      .split(',')
      .map(s => s.trim())
      .filter(Boolean)
      .sort();
    expect(exported).toEqual(['IWebApi', 'WebApiEntity', 'WebApiRetrieveMultipleResult']);
  });

  it('result.ts and WebApiLike.ts import nothing (no React, no Fluent, no host API), so they are React 16/17-safe', () => {
    expect(read('../result.ts')).not.toMatch(/^\s*import\s/m);
    expect(read('../../types/WebApiLike.ts')).not.toMatch(/^\s*import\s/m);
  });
});
