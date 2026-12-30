/**
 * useCallerContext - the signed-in caller's `/me` context, read on demand (spaarke-SPA-external-access-platform-r3
 * task 054, FR-24 / FR-26).
 *
 * The record detail view needs two facts the lists do not carry: WHO the caller is (to offer Delete only on rows they
 * created) and, for a project, THEIR LEVEL (to offer Upload only with Create). Both come from `GET /api/v1/external/me`
 * through `getExternalUserContext` (`bffApiCall`: active backend, active token acquirer).
 *
 * `enabled` defers the read until the view has something to show (the modal is mounted while closed). A sign-in fault
 * (a 503 naming a binder-fault code, FR-28) is retried three times (1 s, 2 s, 4 s) like the record read beside it. A failed
 * read leaves `context` null: Delete, Upload, Add event and Invite user then stay hidden (the safe default), never shown
 * on a guess; the server re-checks every action either way. Unlike `useExternalContext`, a failure here is silent: the
 * detail view works without it.
 *
 * `attempt` is the view's Try again / Refresh counter: when it changes AND the last read failed, `/me` is read again (a
 * read that succeeded is not repeated). `enabled` turning on reads too, but an answer less than a minute old is reused
 * (`recentCallerContext`, #4817), so opening several records in a row asks `/me` once. Each opening gets its own object: `SubmitInvoiceAction` keeps one set
 * of firm reads per object, and reopening a record must read them again. A new `attempt` also drops the kept answer, so the
 * next window opened after Refresh asks the server.
 */
import { useEffect, useRef, useState } from 'react';
import { withBinderFaultRetry } from '../api/me-client';
import { getExternalUserContext } from '../auth/bff-client';
import { forgetCallerContext, recentCallerContext } from '../auth/recentCallerContext';
import type { ExternalUserContextResponse } from '../auth/bff-client';

export function useCallerContext(enabled: boolean, attempt = 0): ExternalUserContextResponse | null {
  const [context, setContext] = useState<ExternalUserContextResponse | null>(null);
  const [failed, setFailed] = useState(false);
  // Bumped by a new `attempt` only while the last read failed; the read below runs again on it.
  const [rereads, setRereads] = useState(0);

  const lastAttempt = useRef(attempt);

  useEffect(() => {
    if (lastAttempt.current !== attempt) {
      lastAttempt.current = attempt;
      forgetCallerContext();
    }
    if (failed) setRereads(n => n + 1);
    // Only `attempt` triggers this: `failed` is read at the moment the view asks again.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [attempt]);

  useEffect(() => {
    if (!enabled) return;
    let cancelled = false;
    withBinderFaultRetry(() => recentCallerContext(getExternalUserContext)).then(
      data => {
        if (cancelled) return;
        setContext(data && { ...data }); // an empty body stays "unknown", not a caller without facts
        setFailed(false);
      },
      () => {
        if (cancelled) return;
        setContext(null);
        setFailed(true);
      }
    );
    return () => {
      cancelled = true;
    };
  }, [enabled, rereads]);

  return context;
}
