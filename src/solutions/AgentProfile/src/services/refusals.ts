/**
 * What the page says about a refusal. The server decides (schema, ratchet, versions, access); this module only maps the closed set of
 * `errorCode`s of `AgentProfileWriteCodes` and `AgentProfileResolutionCodes` (plus the body-size and access answers) to a plain message,
 * and the ten ratchet violation kinds to one line each. Nothing here checks a layer: an unknown code gets a generic message that carries
 * the code, never a guess.
 */

import type { ApiFailure } from './profileApi';

export type FailureKind = 'conflict' | 'refusal' | 'sign-in' | 'unavailable';

export interface FailureMessage {
  kind: FailureKind;
  title: string;
  body: string;
}

/** Codes that mean the layer moved under the edit: reload and redo. */
export const CONFLICT_CODES: readonly string[] = ['VERSION_CONFLICT', 'PROFILE_CHANGED'];

export const isConflict = (failure: ApiFailure): boolean => failure.errorCode !== null && CONFLICT_CODES.includes(failure.errorCode);

const MESSAGES: Readonly<Partial<Record<string, FailureMessage>>> = {
  RATCHET_REFUSED: {
    kind: 'refusal',
    title: 'The firm rules do not allow this change',
    body: 'A lower layer can only tighten what the firm layer sets. Nothing was saved. Change the items listed below and save again.',
  },
  SCHEMA_INVALID: {
    kind: 'refusal',
    title: 'The layer is not valid',
    body: 'The server could not accept the layer as written (a topic id, a side, a position text or a setting is not allowed). Nothing was saved.',
  },
  TOO_MANY_POSITIONS: {
    kind: 'refusal',
    title: 'Too many positions',
    body: 'The profile would state more positions for one agreement type than a review can return. Remove some positions and save again.',
  },
  LAYER_READ_ONLY: {
    kind: 'refusal',
    title: 'This layer is read-only',
    body: 'The firm and role layers cannot be changed here.',
  },
  LAYER_MISMATCH: {
    kind: 'refusal',
    title: 'Wrong layer',
    body: 'The layer being saved does not match the layer it was sent to. Reload the page and try again.',
  },
  VERSION_CONFLICT: {
    kind: 'conflict',
    title: 'This layer changed since you opened it',
    body: 'Someone saved a newer version. Reload to see it, then make your change again. Nothing was saved.',
  },
  PROFILE_CHANGED: {
    kind: 'conflict',
    title: 'The profile changed while you were saving',
    body: 'Another change reached the profile at the same time. Reload to see the current state, then try again. Nothing was saved.',
  },
  VERSION_NOT_FOUND: {
    kind: 'refusal',
    title: 'That version no longer exists',
    body: 'The version to roll back to was not found for this layer. Reload the page to see the current versions.',
  },
  VERSION_LIMIT: {
    kind: 'refusal',
    title: 'Version limit reached',
    body: 'This layer holds the most versions it can. No new version was written.',
  },
  PROFILE_INACTIVE: {
    kind: 'refusal',
    title: 'This profile is switched off',
    body: 'The profile row is inactive, so it cannot be changed. Ask an administrator.',
  },
  IMPORT_INVALID: {
    kind: 'refusal',
    title: 'The import could not be used',
    body: 'Choose a side and give a legal-profile.md that has a "House positions" section with at least one position for a known topic. Nothing was saved.',
  },
  BODY_TOO_LARGE: {
    kind: 'refusal',
    title: 'Too large',
    body: 'What you sent is larger than the server accepts. Nothing was saved.',
  },
  CALLER_UNRESOLVED: {
    kind: 'refusal',
    title: 'Your account is not set up for profiles',
    body: 'The server could not match your sign-in to a Spaarke user. Ask an administrator.',
  },
  NO_PROFILE: {
    kind: 'refusal',
    title: 'No firm profile is in force',
    body: 'Your firm has no active firm profile, so there is nothing to compile or edit yet. Ask an administrator.',
  },
  PROFILE_INVALID: {
    kind: 'refusal',
    title: 'A stored profile cannot be used',
    body: 'A stored layer could not be read as a valid profile. Ask an administrator; nothing was changed.',
  },
  PROFILE_UNAVAILABLE: {
    kind: 'unavailable',
    title: 'The profile store is not available',
    body: 'The profile could not be read or written just now. Try again in a moment.',
  },
  PROFILE_WRITE_UNKNOWN: {
    kind: 'unavailable',
    title: 'The save may not have completed',
    body: 'The server could not confirm whether the save was written. Reload to see the current state before you try again.',
  },
};

/** One plain line per ratchet violation kind (`RatchetViolationKind`). */
export const VIOLATION_MESSAGES: Readonly<Record<string, string>> = {
  GateFloorLowered: 'Lowers the gate floor below the one in force.',
  ToolsWidened: 'Lists tools the firm does not allow.',
  ModelTiersWidened: 'Lists model tiers the firm does not allow.',
  DefaultModelTierOutsideAllowed: 'The default model tier is outside the allowed tiers.',
  LockedPositionOverride: 'Overrides a position the firm has locked.',
  LockOutsideFirmLayer: 'Marks a position locked; only the firm layer can lock.',
  SourceMismatch: 'A position names a different layer as its source.',
  InvalidPosition: 'A position is malformed.',
  DuplicatePosition: 'The same topic and side is stated more than once.',
  InvalidValue: 'A setting has a value that is not allowed.',
};

export const violationMessage = (kind: string): string => VIOLATION_MESSAGES[kind] ?? `Refused (${kind}).`;

/** The message for a failed call. */
export function describeFailure(failure: ApiFailure): FailureMessage {
  if (failure.signInFailed) {
    return {
      kind: 'sign-in',
      title: 'Sign-in could not be verified',
      body: 'Your session could not be confirmed. Reopen this page from Spaarke navigation, or reload it.',
    };
  }
  const known = failure.errorCode ? MESSAGES[failure.errorCode] : undefined;
  if (known) return known;
  // Access answers carry no profile code: the matter route's own check answers 404 (no Read: the same answer as a missing matter) or 403 (Read without Write).
  if (failure.status === 404) {
    return { kind: 'refusal', title: 'Not found', body: 'The matter was not found, or you do not have access to it.' };
  }
  if (failure.status === 403) {
    return { kind: 'refusal', title: 'Not allowed', body: 'You do not have permission to change this matter. Nothing was saved.' };
  }
  if (failure.status === 429) {
    return { kind: 'unavailable', title: 'Too many requests', body: 'Wait a moment and try again.' };
  }
  const code = failure.errorCode ? ` (${failure.errorCode})` : '';
  return {
    kind: failure.status >= 500 || failure.status === 0 ? 'unavailable' : 'refusal',
    title: 'The request was not completed',
    body: `The server did not accept the request${code}. Nothing was saved.`,
  };
}

