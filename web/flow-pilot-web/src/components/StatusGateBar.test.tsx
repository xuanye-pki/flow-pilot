import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import type { SystemStatusResponse } from '../types/api';
import { StatusGateBar } from './StatusGateBar';

function makeStatus(overrides?: Partial<SystemStatusResponse>): SystemStatusResponse {
  return {
    instrumentId: 'inst-phoenix-1',
    canAcceptNewWork: true,
    processGate: {
      canAcceptNewWork: true,
      isStartupReconciled: true,
      isCommunicationHealthy: true,
      requiresOperatorConfirmation: false,
      isExclusivityLost: false,
      exclusivityLossReason: null,
      communicationGateReason: null,
      lastConfirmedBy: null,
      lastConfirmedAtUtc: null,
    },
    deviceHostSession: {
      deviceHostId: 'host-1',
      hostSessionId: 'sess-1',
      hostGeneration: 1,
      connectionSessionId: 'conn-1',
      connectionGeneration: 1,
      accessGeneration: 1,
      authorityEpoch: 1,
      controlStreamConnected: true,
      spectrumStreamConnected: true,
      controlConnectionId: 'c1',
      spectrumConnectionId: 's1',
      canAcceptNewOrdinaryWork: true,
      requiresReconciliation: false,
      requiresOperatorConfirmation: false,
      hardwareIdentity: {
        serialNumber: 'L35-0001',
        model: 'GA',
        firmwareVersion: '0.4.5.18',
        hardwareVersion: '1.0',
      },
      lastGateReason: null,
    },
    instrumentRuntime: {
      instrumentId: 'inst-phoenix-1',
      deviceHostId: 'host-1',
      authorityEpoch: 1,
      hostGeneration: 1,
      connectionGeneration: 1,
      activeOperationId: null,
      gateState: 'Open',
      gateReason: null,
      requiresOperatorConfirmation: false,
      hasUnknownOperation: false,
      isExclusivityLost: false,
      version: 5,
      updatedAtUtc: '2026-11-26T00:00:00Z',
      canAcceptNewWork: true,
    },
    ...overrides,
  };
}

describe('StatusGateBar', () => {
  it('submits PreSecurityTechnicalConfirmation with operatorName, reason, and expectedRuntimeVersion', async () => {
    const user = userEvent.setup();
    const onConfirm = vi.fn().mockResolvedValue(undefined);
    const status = makeStatus({
      canAcceptNewWork: false,
      instrumentRuntime: {
        ...makeStatus().instrumentRuntime!,
        gateState: 'BlockedOperatorConfirmation',
        gateReason: 'DeviceHost reconnected; operator confirmation required.',
        requiresOperatorConfirmation: true,
        canAcceptNewWork: false,
        version: 9,
      },
    });

    render(
      <StatusGateBar
        serverReachable={true}
        realtimeState="connected"
        systemStatus={status}
        confirming={false}
        confirmError={null}
        onConfirmRecovery={onConfirm}
        onManualResync={vi.fn()}
      />,
    );

    expect(screen.getByText(/PreSecurityTechnicalConfirmation/i)).toBeInTheDocument();
    expect(screen.getByText(/Runtime Version: 9/i)).toBeInTheDocument();

    await user.type(screen.getByLabelText(/Operator Name/i), 'Dr. Lin');
    await user.type(screen.getByLabelText(/Confirmation Reason/i), 'Verified chamber empty and safe');
    await user.click(screen.getByRole('button', { name: /Submit Confirmation/i }));

    expect(onConfirm).toHaveBeenCalledTimes(1);
    expect(onConfirm).toHaveBeenCalledWith({
      instrumentId: 'inst-phoenix-1',
      operatorName: 'Dr. Lin',
      reason: 'Verified chamber empty and safe',
      expectedRuntimeVersion: 9,
    });
  });

  it('blocks and hides confirmation form when Unknown operation is active', () => {
    const status = makeStatus({
      canAcceptNewWork: false,
      instrumentRuntime: {
        ...makeStatus().instrumentRuntime!,
        gateState: 'BlockedUnknownOperation',
        gateReason: 'Operation outcome unknown after communication drop.',
        hasUnknownOperation: true,
        requiresOperatorConfirmation: true,
        canAcceptNewWork: false,
      },
    });

    render(
      <StatusGateBar
        serverReachable={true}
        realtimeState="connected"
        systemStatus={status}
        confirming={false}
        confirmError={null}
        onConfirmRecovery={vi.fn()}
        onManualResync={vi.fn()}
      />,
    );

    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent(/Unknown/i);
    expect(alert).toHaveTextContent(/cannot be bypassed/i);
    expect(screen.queryByRole('button', { name: /Submit Confirmation/i })).not.toBeInTheDocument();
  });

  it('blocks and hides confirmation form when exclusivity-loss latch is active', () => {
    const status = makeStatus({
      canAcceptNewWork: false,
      processGate: {
        ...makeStatus().processGate,
        canAcceptNewWork: false,
        isExclusivityLost: true,
        exclusivityLossReason: 'Lock file replaced externally.',
      },
      instrumentRuntime: {
        ...makeStatus().instrumentRuntime!,
        gateState: 'BlockedExclusivityLost',
        gateReason: 'Lock file replaced externally.',
        isExclusivityLost: true,
        requiresOperatorConfirmation: true,
        canAcceptNewWork: false,
      },
    });

    render(
      <StatusGateBar
        serverReachable={true}
        realtimeState="connected"
        systemStatus={status}
        confirming={false}
        confirmError={null}
        onConfirmRecovery={vi.fn()}
        onManualResync={vi.fn()}
      />,
    );

    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent(/Exclusivity/i);
    expect(alert).toHaveTextContent(/cannot be bypassed/i);
    expect(alert).toHaveTextContent(/restart/i);
    expect(screen.queryByRole('button', { name: /Submit Confirmation/i })).not.toBeInTheDocument();
  });
});
