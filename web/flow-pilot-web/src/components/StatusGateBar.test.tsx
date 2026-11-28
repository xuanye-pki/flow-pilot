import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import type { SystemStatusResponse } from '../types/api';
import { StatusGateBar } from './StatusGateBar';

function makeStatus(overrides?: Partial<SystemStatusResponse>): SystemStatusResponse {
  return {
    instrumentId: 'inst-phoenix-1',
    canAcceptNewWork: true,
    serverPermit: {
      canAcceptNewWork: true,
      persistenceConfigured: true,
      gateState: 'Open',
      gateReason: null,
      isStartupReconciled: true,
      isCommunicationHealthy: true,
      requiresOperatorConfirmation: false,
      hasUnknownOperation: false,
      authorityEpoch: 1,
      runtimeVersion: 5,
      activeOperationId: null,
      canSubmitConfirmation: false,
      pendingConfirmationOperations: [],
      latestConfirmation: null,
    },
    deviceHostReadiness: {
      deviceHostId: 'host-1',
      hostSessionId: 'sess-1',
      hostGeneration: 1,
      connectionSessionId: 'conn-1',
      connectionGeneration: 1,
      accessGeneration: 1,
      controlStreamConnected: true,
      spectrumStreamConnected: true,
      controlConnectionId: 'c1',
      spectrumConnectionId: 's1',
      instrumentLinkState: 'CONNECTED',
      instrumentState: 'Idle',
      instrumentErrorCode: 0,
      hardwareIdentity: {
        serialNumber: 'L35-0001',
        model: 'GA',
        firmwareVersion: '0.4.5.18',
        hardwareVersion: '1.0',
      },
      canExecuteNewScan: true,
      pendingSpoolChunks: 0,
      activeOperationId: null,
      blockingReasons: [],
    },
    ...overrides,
  };
}

describe('StatusGateBar', () => {
  it('renders side-by-side Server 业务许可 and DeviceHost 执行就绪 zones when open', () => {
    render(
      <StatusGateBar
        serverReachable={true}
        realtimeState="connected"
        systemStatus={makeStatus()}
        confirming={false}
        confirmError={null}
        onConfirmRecovery={vi.fn()}
        onManualResync={vi.fn()}
      />,
    );

    expect(screen.getByText('Server 业务许可')).toBeInTheDocument();
    expect(screen.getByText('DeviceHost 执行就绪')).toBeInTheDocument();
    expect(screen.getByText('Open (Ready)')).toBeInTheDocument();
    expect(screen.getByText('CONNECTED')).toBeInTheDocument();
  });

  it('submits PreSecurityTechnicalConfirmation with operatorName, reason, and expectedRuntimeVersion', async () => {
    const user = userEvent.setup();
    const onConfirm = vi.fn().mockResolvedValue(undefined);
    const base = makeStatus();
    const status: SystemStatusResponse = {
      ...base,
      canAcceptNewWork: false,
      serverPermit: {
        ...base.serverPermit,
        canAcceptNewWork: false,
        gateState: 'BlockedOperatorConfirmation',
        gateReason: 'DeviceHost reconnected; operator confirmation required.',
        requiresOperatorConfirmation: true,
        canSubmitConfirmation: true,
        runtimeVersion: 9,
      },
    };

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
    const base = makeStatus();
    const status: SystemStatusResponse = {
      ...base,
      canAcceptNewWork: false,
      serverPermit: {
        ...base.serverPermit,
        canAcceptNewWork: false,
        gateState: 'BlockedUnknownOperation',
        gateReason: 'Operation outcome unknown after communication drop.',
        hasUnknownOperation: true,
        requiresOperatorConfirmation: true,
        canSubmitConfirmation: false,
      },
    };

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

  it('shows no-repeat-confirmation prompt and Host blocking next steps when Server permit is open but DeviceHost is blocked', () => {
    const base = makeStatus();
    const status: SystemStatusResponse = {
      ...base,
      canAcceptNewWork: false,
      serverPermit: {
        ...base.serverPermit,
        canAcceptNewWork: true,
        canSubmitConfirmation: false,
        latestConfirmation: {
          confirmationId: 'conf-1',
          operatorName: 'Dr. Lin',
          reason: 'Verified chamber',
          resultingRuntimeVersion: 5,
          confirmedAtUtc: '2026-11-28T03:00:00Z',
        },
      },
      deviceHostReadiness: {
        ...base.deviceHostReadiness,
        instrumentLinkState: 'RECONNECTING_FAST',
        canExecuteNewScan: false,
        blockingReasons: [
          {
            code: 'INSTRUMENT_RECONNECTING',
            summary: 'Instrument TCP link dropped; DeviceHost is attempting fast reconnect.',
            nextStep: 'Wait for the 5-second fast reconnect window to finish.',
          },
          {
            code: 'INSUFFICIENT_STORAGE_SPACE',
            summary: 'Insufficient local storage space on DeviceHost.',
            nextStep: 'Free disk space on the DeviceHost journal/spool volume.',
          },
        ],
      },
    };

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

    expect(
      screen.getByText(/Server 确认已记录，无需重复提交；请按 DeviceHost 下一步处理/),
    ).toBeInTheDocument();
    expect(screen.getByText('RECONNECTING_FAST')).toBeInTheDocument();
    expect(screen.getByText('INSTRUMENT_RECONNECTING')).toBeInTheDocument();
    expect(screen.getByText(/Wait for the 5-second fast reconnect window to finish\./)).toBeInTheDocument();
    expect(screen.getByText('INSUFFICIENT_STORAGE_SPACE')).toBeInTheDocument();
    expect(screen.getByText(/Free disk space on the DeviceHost journal\/spool volume\./)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Submit Confirmation/i })).not.toBeInTheDocument();
  });
});
