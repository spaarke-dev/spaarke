/**
 * Choice lists and labels the page shows. They are the agent-positions schema's enums
 * (`src/accelerators/core/schemas/agent-positions.schema.json`), offered so a user picks instead of typing; the server still decides what is
 * valid, so a value outside them is never rejected here.
 */

import type { EditableKind, LayerKind } from './profileApi';

export const SIDES: readonly string[] = [
  'mutual',
  'disclosing',
  'receiving',
  'customer',
  'supplier',
  'provider',
  'licensor',
  'licensee',
  'controller',
  'processor',
];

export const GATE_TIERS: readonly string[] = ['Tier0', 'Tier1', 'Tier2a', 'Tier2b', 'Tier2c', 'Tier3', 'Tier4'];

export const MODEL_TIERS: readonly string[] = ['Fast', 'Standard', 'Reasoning'];

export const LAYER_LABELS: Readonly<Partial<Record<string, string>>> = {
  firm: 'Firm',
  role: 'Role',
  person: 'Person',
  matter: 'Matter',
};

/** The words for a position's change against the firm layer (`FirmDiffPosition.change`). */
export const CHANGE_LABELS: Readonly<Record<string, string>> = {
  added: 'Added (the firm states nothing here)',
  'overrides-firm': 'Overrides the firm position',
  'blocked-by-lock': 'Ignored: the firm position is locked',
  'same-as-firm': 'Same as the firm',
};

/** The words for a gate floor against the firm's (`FirmDiff.gateFloorEffect`). */
export const GATE_EFFECT_LABELS: Readonly<Record<string, string>> = {
  'not-stated': 'Not stated; the firm floor stands',
  same: 'Same as the firm floor',
  raises: 'Raises the firm floor',
  'below-firm-ignored': 'Below the firm floor, so ignored',
};

export const label = (layer: LayerKind | EditableKind | string): string => LAYER_LABELS[layer] ?? layer;

/** "mutual" as the page shows a side. */
export const sideLabel = (side: string): string => side.charAt(0).toUpperCase() + side.slice(1);
