import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { InstrumentManagementPanel } from './InstrumentManagementPanel';
import type { InstrumentApiClient, RegisteredInstrument } from './instrumentApi';

const simulator: RegisteredInstrument = {
  instrumentId: 'sim-a', displayName: 'Phoenix Simulator', model: 'Lambda 35 Peak',
  serialNumber: null,
  host: '127.0.0.1', port: 7000, isEnabled: true, deviceSource: 'simulator',
  hasConnectionDetails: true, canConnect: false,
};

function renderPanel(api: InstrumentApiClient, activeInstrumentId: string | null = null) {
  function Harness() {
    const [instruments, setInstruments] = useState<RegisteredInstrument[]>([]);
    return <InstrumentManagementPanel api={api} selection={{ activeInstrumentId, lastInstrumentId: null }}
      instruments={instruments} onInstrumentsChanged={setInstruments} onSelectionChanged={async () => {}} />;
  }
  return render(<Harness />);
}

describe('instrument directory', () => {
  it('fills the serial from a successful test and saves an edited connection as unverified', async () => {
    const api = {
      list: vi.fn<InstrumentApiClient['list']>()
        .mockResolvedValueOnce([]).mockResolvedValue([simulator]),
      register: vi.fn<InstrumentApiClient['register']>().mockResolvedValue(simulator),
      testConnection: vi.fn<InstrumentApiClient['testConnection']>()
        .mockResolvedValue({ verificationId: 'proof-a', model: 'Lambda 35 Peak', protocolModel: 'GA',
          serialNumber: 'SIM-A', firmwareVersion: '0.4.5.18', hardwareVersion: '1.0' }),
      select: vi.fn(), update: vi.fn(), setDefault: vi.fn(), archive: vi.fn(),
    };
    const user = userEvent.setup();
    renderPanel(api);
    await user.click(screen.getByRole('button', { name: 'Add instrument' }));
    const dialog = within(screen.getByRole('dialog', { name: 'Add instrument' }));
    expect(dialog.getByRole('button', { name: 'COM' })).toBeDisabled();
    expect(dialog.getByRole('combobox', { name: 'Instrument model' })).toHaveValue('Lambda 35 Peak');
    expect(dialog.getAllByRole('option')).toHaveLength(1);
    expect(dialog.queryByRole('group', { name: 'Instrument tier' })).not.toBeInTheDocument();
    const simulatorCheckbox = dialog.getByRole('checkbox', { name: 'Simulator' });
    expect(simulatorCheckbox).not.toBeChecked();
    expect(dialog.getAllByRole('checkbox')).toHaveLength(1);
    await user.type(dialog.getByRole('textbox', { name: /Host address/ }), '127.0.0.1');
    const port = dialog.getByRole('spinbutton', { name: /Port/ });
    await user.type(port, '7000');
    await user.type(dialog.getByRole('textbox', { name: /Instrument name/ }), 'Phoenix Simulator');
    await user.click(dialog.getByRole('button', { name: 'Test connection' }));
    expect(await dialog.findByDisplayValue('SIM-A')).toHaveAttribute('readonly');
    expect(api.testConnection).toHaveBeenCalledWith({
      host: '127.0.0.1', port: 7000, deviceSource: 'physical', model: 'Lambda 35 Peak',
    });
    await user.click(simulatorCheckbox);
    expect(dialog.queryByDisplayValue('SIM-A')).not.toBeInTheDocument();
    await user.click(dialog.getByRole('button', { name: 'Test connection' }));
    expect(await dialog.findByDisplayValue('SIM-A')).toBeInTheDocument();
    expect(api.testConnection).toHaveBeenLastCalledWith({
      host: '127.0.0.1', port: 7000, deviceSource: 'simulator', model: 'Lambda 35 Peak',
    });
    await user.clear(port);
    await user.type(port, '7001');
    expect(dialog.queryByDisplayValue('SIM-A')).not.toBeInTheDocument();
    expect(dialog.getByRole('status')).toHaveTextContent('Connection parameters changed');
    await user.click(dialog.getByRole('button', { name: 'Add instrument' }));
    await waitFor(() => expect(api.register).toHaveBeenCalledWith(expect.objectContaining({
      model: 'Lambda 35 Peak', tier: 'mid-range', displayName: 'Phoenix Simulator',
      port: 7001, deviceSource: 'simulator', verificationId: undefined,
    })));
    expect(await screen.findByRole('button', { name: 'Verify connection Phoenix Simulator' })).toBeEnabled();
  });

  it('requires disconnecting the current instrument before opening a test connection', async () => {
    const api = {
      list: vi.fn<InstrumentApiClient['list']>().mockResolvedValue([]),
      select: vi.fn(), register: vi.fn(), update: vi.fn(), testConnection: vi.fn(), setDefault: vi.fn(), archive: vi.fn(),
    };
    const user = userEvent.setup();
    renderPanel(api, 'another-instrument');
    await user.click(screen.getByRole('button', { name: 'Add instrument' }));
    const dialog = within(screen.getByRole('dialog'));
    expect(dialog.getByRole('button', { name: 'Test connection' })).toBeDisabled();
    expect(dialog.getByRole('status')).toHaveTextContent('Disconnect the current instrument');
  });

  it('edits a registration without exposing or submitting its enabled state', async () => {
    const api = {
      list: vi.fn<InstrumentApiClient['list']>().mockResolvedValue([{ ...simulator, isEnabled: false }]),
      update: vi.fn<InstrumentApiClient['update']>().mockResolvedValue(simulator),
      select: vi.fn(), register: vi.fn(), testConnection: vi.fn(), setDefault: vi.fn(), archive: vi.fn(),
    };
    const user = userEvent.setup();
    renderPanel(api);
    await user.click(await screen.findByRole('button', { name: /More actions/ }));
    await user.click(screen.getByRole('menuitem', { name: 'Edit' }));
    const dialog = within(screen.getByRole('dialog', { name: 'Edit instrument' }));
    expect(dialog.queryByRole('checkbox', { name: 'Enabled' })).not.toBeInTheDocument();
    expect(dialog.getByRole('checkbox', { name: 'Simulator' })).toBeChecked();
    await user.click(dialog.getByRole('button', { name: 'Save instrument' }));
    await waitFor(() => expect(api.update).toHaveBeenCalledOnce());
    expect(api.update.mock.calls[0][1]).not.toHaveProperty('isEnabled');
  });
});
