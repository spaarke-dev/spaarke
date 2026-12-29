/**
 * personalStorage — the browser's storage for the signed-in person.
 *
 * Several people can use one browser profile, one after the other. What the browser keeps of a person's work can hold document
 * text, so each person has their own copies: the person's id is part of the key. While the person is not known, nothing is read
 * or written.
 */

import { cleanGuid } from './guid';
import { getCurrentUserId } from './xrmContext';

export interface PersonalStorage extends Pick<Storage, 'getItem' | 'setItem' | 'removeItem'> {
  /** The keys this person has, as given to `setItem`. */
  keys(): string[];
}

/** The key under which person `personId` has `key`. */
export function personalKey(key: string, personId: string): string {
  return `${key}__u:${cleanGuid(personId)}`;
}

/**
 * The signed-in person's storage, or null when the person is not known or the browser has no storage. `sessionStorage` lasts as
 * long as the browser tab.
 */
export function personalStorage(area: 'localStorage' | 'sessionStorage' = 'localStorage'): PersonalStorage | null {
  const personId = getCurrentUserId();
  if (!personId) return null;
  try {
    const storage = window[area] as Storage | undefined;
    if (!storage) return null;
    const suffix = personalKey('', personId);
    return {
      getItem: key => storage.getItem(personalKey(key, personId)),
      setItem: (key, value) => storage.setItem(personalKey(key, personId), value),
      removeItem: key => storage.removeItem(personalKey(key, personId)),
      keys: () =>
        Array.from({ length: storage.length }, (_, index) => storage.key(index) ?? '')
          .filter(key => key.endsWith(suffix))
          .map(key => key.slice(0, -suffix.length)),
    };
  } catch {
    return null;
  }
}
