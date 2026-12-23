import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { InstrumentTelemetry } from '../features/measurement/recoveryTypes';
import { TelemetryReadings } from './TelemetryReadings';

class FakeResizeObserver {
  static instances: FakeResizeObserver[] = [];
  private callback: ResizeObserverCallback;
  constructor(callback: ResizeObserverCallback) {
    this.callback = callback;
    FakeResizeObserver.instances.push(this);
  }
  observe() {}
  unobserve() {}
  disconnect() {}
  trigger(width: number) {
    this.callback(
      [{ contentRect: { width } as DOMRectReadOnly } as ResizeObserverEntry],
      this as unknown as ResizeObserver,
    );
  }
}

const originalResizeObserver = globalThis.ResizeObserver;

afterEach(() => {
  FakeResizeObserver.instances = [];
  globalThis.ResizeObserver = originalResizeObserver;
});

function emitWidth(width: number) {
  act(() => {
    for (const observer of FakeResizeObserver.instances) {
      observer.trigger(width);
    }
  });
}

function makeTelemetry(overrides?: Partial<InstrumentTelemetry>): InstrumentTelemetry {
  return {
    wavelengthNm: 260,
    measurementValue: 0.4285,
    ordinateUnit: 'A',
    sampleAdc: 12000,
    referenceAdc: 32000,
    slitWidthNm: 1,
    slitUnit: 'nm',
    uvLampOn: true,
    visibleLampOn: false,
    accessories: {
      cellChanger: { position: 3, model: '8+1' },
    },
    observedAtUtc: '2026-12-23T01:00:00Z',
    ...overrides,
  };
}

describe('TelemetryReadings', () => {
  it('shows dashes and hides secondary readings when disconnected', () => {
    globalThis.ResizeObserver = FakeResizeObserver as unknown as typeof ResizeObserver;
    render(<TelemetryReadings telemetry={makeTelemetry()} connected={false} />);
    emitWidth(900);

    const status = screen.getByRole('status', { name: 'Instrument status' });
    expect(within(status).getAllByText('—')).toHaveLength(2);
    expect(within(status).queryByText('260.00')).not.toBeInTheDocument();
    expect(within(status).queryByText('0.4285')).not.toBeInTheDocument();
    expect(within(status).queryByRole('button', { name: 'Accessory details' })).not.toBeInTheDocument();
    expect(within(status).queryByText('Slit')).not.toBeInTheDocument();
    expect(within(status).queryByRole('img', { name: /UV lamp/ })).not.toBeInTheDocument();
  });

  it('renders primary readings, slit, lamp status icons, and cell changer details when connected', async () => {
    const user = userEvent.setup();
    globalThis.ResizeObserver = FakeResizeObserver as unknown as typeof ResizeObserver;
    render(<TelemetryReadings telemetry={makeTelemetry()} connected />);
    emitWidth(900);

    expect(screen.getByText('260.00')).toBeInTheDocument();
    expect(screen.getByText('0.4285')).toBeInTheDocument();
    expect(screen.getByText('1.00')).toBeInTheDocument();

    const uvLamp = screen.getByRole('img', { name: 'UV lamp (deuterium): On' });
    const visLamp = screen.getByRole('img', { name: 'Visible lamp (tungsten): Off' });
    expect(uvLamp).toHaveAttribute('title', 'UV lamp (deuterium): On');
    expect(visLamp).toHaveAttribute('title', 'Visible lamp (tungsten): Off');

    const detailsButton = screen.getByRole('button', { name: 'Accessory details' });
    expect(detailsButton).toHaveTextContent('Cell3');
    await user.click(detailsButton);

    const dialog = await screen.findByRole('dialog', { name: 'Accessory details' });
    expect(within(dialog).getByText('Cell changer model')).toBeInTheDocument();
    expect(within(dialog).getByText('8+1')).toBeInTheDocument();
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('dialog', { name: 'Accessory details' })).not.toBeInTheDocument();
  });

  it('prioritizes warning accessories and collapses overflow into +N when space is narrow', () => {
    globalThis.ResizeObserver = FakeResizeObserver as unknown as typeof ResizeObserver;
    render(
      <TelemetryReadings
        telemetry={makeTelemetry()}
        connected
        accessories={{
          peltier: {
            controllerKind: 'PTCK',
            monitor: 'Probe 1',
            statusDesc: 'Holding',
            targetTempC: 37,
            isBlockOn: true,
            blockTempC: 36.98,
            isProbe1On: true,
            probe1TempC: 36.85,
            isProbe2On: false,
            probe2TempC: null,
            unit: '°C',
          },
          autoSampler: { state: 'Running', position: 12, probeDepthMm: 8 },
          stirrer: { state: 'On' },
          sipper: { state: 'Fault' },
        }}
      />,
    );
    emitWidth(260);

    const detailsButton = screen.getByRole('button', { name: 'Accessory details' });
    expect(detailsButton).toHaveTextContent('Fault');
    expect(detailsButton).toHaveTextContent(/\+\d+/);
    expect(screen.queryByText('Slit')).not.toBeInTheDocument();
  });

  it('keeps null optical readings honest as dashes instead of zero', () => {
    globalThis.ResizeObserver = FakeResizeObserver as unknown as typeof ResizeObserver;
    const { rerender } = render(
      <TelemetryReadings
        telemetry={makeTelemetry({
          wavelengthNm: null,
          measurementValue: null,
          slitWidthNm: null,
          uvLampOn: null,
          visibleLampOn: null,
          accessories: null,
        })}
        connected
      />,
    );
    emitWidth(900);

    expect(screen.getAllByText('—')).toHaveLength(2);
    expect(screen.queryByText('Slit')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Accessory details' })).not.toBeInTheDocument();
    expect(screen.queryByRole('img', { name: /lamp/i })).not.toBeInTheDocument();

    rerender(<TelemetryReadings telemetry={makeTelemetry({ measurementValue: 0 })} connected />);
    emitWidth(900);
    expect(screen.getByText('0.0000')).toBeInTheDocument();
    vi.restoreAllMocks();
  });
});
