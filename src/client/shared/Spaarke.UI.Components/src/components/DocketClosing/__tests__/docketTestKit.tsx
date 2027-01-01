/** Shared helpers for the DocketClosing tests: a theme wrapper and a fake closing service whose answers each test sets. */

import * as React from 'react';
import { render } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type {
  DocketBulkResult,
  DocketCall,
  DocketCloseResult,
  DocketClosingService,
  DocketConfirmResult,
  DocketFailure,
} from '../docketClosingService';
import type { DocketTaskPreview } from '../../DocketTaskChoice/taskChoiceModel';

export const TASK = '10000000-0000-4000-8000-000000000001';
export const TASK_B = '10000000-0000-4000-8000-000000000002';
export const TASK_C = '10000000-0000-4000-8000-000000000003';
export const RIGHT = '20000000-0000-4000-8000-000000000001';

export const renderWithTheme = (ui: React.ReactElement) =>
  render(<FluentProvider theme={webLightTheme}>{ui}</FluentProvider>);

export const closed = (overrides: Partial<DocketCloseResult> = {}): DocketCloseResult => ({
  taskId: TASK,
  outcome: 'Completed',
  status: 'Completed',
  siblingsClosed: 0,
  siblingsAwaitingConfirmation: 0,
  completion: 'Enqueued',
  completionActionId: null,
  repeated: false,
  ...overrides,
});

export const failed = (status: number | null, errorCode: string | null, message: string): DocketFailure => ({
  ok: false,
  status,
  errorCode,
  message,
});

/** The preview of a close that records no Action. */
export const NOTHING_NEXT: DocketTaskPreview = {
  canLeaveOut: false,
  tasks: [],
  stays: [],
  laterTasks: [],
  unavailableFacts: [],
};

export function makeService(answers: {
  close?: DocketCall<DocketCloseResult>;
  previewClose?: DocketCall<DocketTaskPreview>;
  closeBulk?: DocketCall<DocketBulkResult>;
  confirm?: DocketCall<DocketConfirmResult>;
}): { [K in keyof DocketClosingService]: jest.Mock } {
  return {
    close: jest.fn().mockResolvedValue(answers.close ?? { ok: true, value: closed() }),
    previewClose: jest.fn().mockResolvedValue(answers.previewClose ?? { ok: true, value: NOTHING_NEXT }),
    closeBulk: jest
      .fn()
      .mockResolvedValue(answers.closeBulk ?? { ok: true, value: { items: [], succeeded: 0, failed: 0 } }),
    confirm: jest
      .fn()
      .mockResolvedValue(
        answers.confirm ?? { ok: true, value: { taskId: TASK, confirmationState: 'Confirmed', repeated: false } }
      ),
  };
}
