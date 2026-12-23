import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { PassiveScanPanel } from './PassiveScanPanel';
import type { StartAcquisitionPayload } from './acquisitionTypes';

describe('PassiveScanPanel idempotency key stability', () => {
  it('reuses the same idempotencyKey when retrying after an unknown outcome, and rotates on change or definitive outcome', async () => {
    const user = userEvent.setup();
    const submitted: StartAcquisitionPayload[] = [];
    let nextOutcome: 'accepted' | 'rejected' | 'unknown' = 'unknown';
    const onStartScan = vi.fn(async (payload: StartAcquisitionPayload) => {
      submitted.push(payload);
      return nextOutcome;
    });

    render(
      <div>
        <PassiveScanPanel
          formId="scan-form"
          instrumentId="inst-phoenix-1"
          canAcceptNewWork
          activeAcquisition={null}
          starting={false}
          actionError={null}
          actionNotice={null}
          onStartScan={onStartScan}
        />
        <button type="submit" form="scan-form">
          Submit
        </button>
      </div>,
    );

    const submitButton = screen.getByRole('button', { name: 'Submit' });

    // 1. First attempt returns 'unknown' -> key must be preserved for identical retry.
    await user.click(submitButton);
    await waitFor(() => expect(submitted).toHaveLength(1));
    await user.click(submitButton);
    await waitFor(() => expect(submitted).toHaveLength(2));
    expect(submitted[1].idempotencyKey).toBe(submitted[0].idempotencyKey);

    // 2. Changing sample parameters rotates to a fresh idempotencyKey.
    await user.type(screen.getByLabelText(/Sample name/), 'Wine-A');
    await user.click(submitButton);
    await waitFor(() => expect(submitted).toHaveLength(3));
    expect(submitted[2].idempotencyKey).not.toBe(submitted[1].idempotencyKey);

    // 3. After an 'accepted' outcome, a subsequent identical submission uses a fresh key.
    nextOutcome = 'accepted';
    await user.click(submitButton);
    await waitFor(() => expect(submitted).toHaveLength(4));
    expect(submitted[3].idempotencyKey).toBe(submitted[2].idempotencyKey);

    await user.click(submitButton);
    await waitFor(() => expect(submitted).toHaveLength(5));
    expect(submitted[4].idempotencyKey).not.toBe(submitted[3].idempotencyKey);
  });

  it('locks new submissions when pendingUnknownScan is active, allows idempotent retry on 404, and clears old key once resolved', async () => {
    const user = userEvent.setup();
    const submitted: StartAcquisitionPayload[] = [];
    const onStartScan = vi.fn(async (payload: StartAcquisitionPayload) => {
      submitted.push(payload);
      return 'unknown' as const;
    });
    const onReconcile = vi.fn(async () => undefined);
    const onRetry = vi.fn(async () => undefined);

    const baseProps = {
      formId: 'scan-form-locked',
      instrumentId: 'inst-phoenix-1',
      canAcceptNewWork: true,
      activeAcquisition: null,
      starting: false,
      actionError: null,
      actionNotice: null,
      onStartScan,
      onReconcilePendingScan: onReconcile,
      onRetryPendingScan: onRetry,
    };

    const { rerender } = render(
      <div>
        <PassiveScanPanel {...baseProps} pendingUnknownScan={null} />
        <button type="submit" form="scan-form-locked">
          Submit
        </button>
      </div>,
    );

    const submitBtn = screen.getByRole('button', { name: 'Submit' });
    await user.click(submitBtn);
    await waitFor(() => expect(submitted).toHaveLength(1));

    const pendingPayload = submitted[0];
    rerender(
      <div>
        <PassiveScanPanel
          {...baseProps}
          pendingUnknownScan={{
            idempotencyKey: pendingPayload.idempotencyKey!,
            payload: pendingPayload,
            lastLookupStatus: 'not-found',
          }}
        />
        <button type="submit" form="scan-form-locked">
          Submit
        </button>
      </div>,
    );

    expect(screen.getByLabelText(/Start wavelength/)).toBeDisabled();
    expect(screen.getByText(pendingPayload.idempotencyKey!)).toBeInTheDocument();

    await user.click(submitBtn);
    expect(onStartScan).toHaveBeenCalledTimes(1);

    await user.click(screen.getByRole('button', { name: 'Reconcile original request' }));
    expect(onReconcile).toHaveBeenCalledTimes(1);

    await user.click(screen.getByRole('button', { name: 'Retry with original key' }));
    expect(onRetry).toHaveBeenCalledTimes(1);

    // Once pendingUnknownScan clears (resolved), submitting identical parameters generates a fresh key.
    rerender(
      <div>
        <PassiveScanPanel {...baseProps} pendingUnknownScan={null} />
        <button type="submit" form="scan-form-locked">
          Submit
        </button>
      </div>,
    );
    await user.click(submitBtn);
    await waitFor(() => expect(submitted).toHaveLength(2));
    expect(submitted[1].idempotencyKey).not.toBe(submitted[0].idempotencyKey);
  });
});
