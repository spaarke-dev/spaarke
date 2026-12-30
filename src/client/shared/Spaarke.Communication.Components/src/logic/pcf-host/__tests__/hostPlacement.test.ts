import {
  resolveRegardingContext,
  resolveThreadId,
  resolveThreadIsPrivate,
  REGARDING_FAMILY_ENTITIES,
  THREAD_PRIVACY_PRIVATE,
} from '../hostContext';

describe('resolveRegardingContext', () => {
  it('placed on a supported regarding-family entity (sprk_matter) → returns entityType + id', () => {
    const result = resolveRegardingContext('sprk_matter', 'matter-guid-1');
    expect(result).toEqual({ entityType: 'sprk_matter', id: 'matter-guid-1' });
  });

  it.each(REGARDING_FAMILY_ENTITIES)('placed on %s (all 11 families) → returns entityType + id', entity => {
    const result = resolveRegardingContext(entity, 'record-guid');
    expect(result).toEqual({ entityType: entity, id: 'record-guid' });
  });

  it('placed on an unsupported entity → undefined (no second regarding mechanism)', () => {
    const result = resolveRegardingContext('sprk_communication', 'comm-guid-1');
    expect(result).toBeUndefined();
  });

  it('no host record id → undefined', () => {
    const result = resolveRegardingContext('sprk_matter', undefined);
    expect(result).toBeUndefined();
  });

  it('host entity undefined (Xrm frame-walk failed) → undefined', () => {
    const result = resolveRegardingContext(undefined, undefined);
    expect(result).toBeUndefined();
  });

  it('REGARDING_FAMILY_ENTITIES has exactly the 11 ADR-024 families', () => {
    expect(REGARDING_FAMILY_ENTITIES).toHaveLength(11);
  });
});

describe('resolveThreadId', () => {
  it('placed on sprk_communicationthread → returns the host record id', () => {
    const result = resolveThreadId('sprk_communicationthread', 'thread-guid-1', null);
    expect(result).toBe('thread-guid-1');
  });

  it('placed on sprk_communicationthread with no host record id → undefined', () => {
    const result = resolveThreadId('sprk_communicationthread', undefined, null);
    expect(result).toBeUndefined();
  });

  it('placed on sprk_communication with a thread lookup → returns the thread lookup id', () => {
    const result = resolveThreadId('sprk_communication', 'comm-guid-1', 'thread-guid-2');
    expect(result).toBe('thread-guid-2');
  });

  it('placed on sprk_communication with no thread lookup yet → undefined (not null)', () => {
    const result = resolveThreadId('sprk_communication', 'comm-guid-1', null);
    expect(result).toBeUndefined();
  });

  it('placed on an unrecognized entity → undefined', () => {
    const result = resolveThreadId('sprk_matter', 'matter-guid-1', null);
    expect(result).toBeUndefined();
  });

  it('host entity undefined (Xrm frame-walk failed) → undefined', () => {
    const result = resolveThreadId(undefined, undefined, null);
    expect(result).toBeUndefined();
  });
});

describe('resolveThreadIsPrivate (task 068 - "Internal Only" lock)', () => {
  it('thread form that says Private -> true (the compose switch shows on and disabled)', () => {
    expect(resolveThreadIsPrivate('sprk_communicationthread', THREAD_PRIVACY_PRIVATE)).toBe(true);
  });

  it('thread form that says Open, or does not carry the field -> false', () => {
    expect(resolveThreadIsPrivate('sprk_communicationthread', 100000000)).toBe(false);
    expect(resolveThreadIsPrivate('sprk_communicationthread', undefined)).toBe(false);
    expect(resolveThreadIsPrivate('sprk_communicationthread', null)).toBe(false);
  });

  it('sprk_communication placement never locks (the thread privacy is not known there)', () => {
    expect(resolveThreadIsPrivate('sprk_communication', THREAD_PRIVACY_PRIVATE)).toBe(false);
  });

  it('unknown host entity -> false', () => {
    expect(resolveThreadIsPrivate(undefined, THREAD_PRIVACY_PRIVATE)).toBe(false);
  });
});
