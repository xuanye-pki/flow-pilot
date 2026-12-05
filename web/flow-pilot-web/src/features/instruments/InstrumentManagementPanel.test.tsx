import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { InstrumentManagementPanel } from './InstrumentManagementPanel';
import type { InstrumentApiClient, RegisteredInstrument } from './instrumentApi';

const simulator: RegisteredInstrument = {
  instrumentId: 'sim-a', displayName: 'Phoenix 模拟器', model: 'Lambda 35 Peak',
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
    await user.click(screen.getByRole('button', { name: '新增仪器' }));
    const dialog = within(screen.getByRole('dialog', { name: '新增仪器' }));
    expect(dialog.getByRole('button', { name: 'COM' })).toBeDisabled();
    expect(dialog.getByRole('combobox', { name: '仪器型号' })).toHaveValue('Lambda 35 Peak');
    expect(dialog.getAllByRole('option')).toHaveLength(1);
    expect(dialog.queryByRole('group', { name: '仪器档次' })).not.toBeInTheDocument();
    const simulatorCheckbox = dialog.getByRole('checkbox', { name: '模拟器' });
    expect(simulatorCheckbox).not.toBeChecked();
    expect(dialog.getAllByRole('checkbox')).toHaveLength(1);
    await user.type(dialog.getByRole('textbox', { name: /主机地址/ }), '127.0.0.1');
    const port = dialog.getByRole('spinbutton', { name: /端口/ });
    await user.type(port, '7000');
    await user.type(dialog.getByRole('textbox', { name: /仪器名称/ }), 'Phoenix 模拟器');
    await user.click(dialog.getByRole('button', { name: '测试连接' }));
    expect(await dialog.findByDisplayValue('SIM-A')).toHaveAttribute('readonly');
    expect(api.testConnection).toHaveBeenCalledWith({
      host: '127.0.0.1', port: 7000, deviceSource: 'physical', model: 'Lambda 35 Peak',
    });
    await user.click(simulatorCheckbox);
    expect(dialog.queryByDisplayValue('SIM-A')).not.toBeInTheDocument();
    await user.click(dialog.getByRole('button', { name: '测试连接' }));
    expect(await dialog.findByDisplayValue('SIM-A')).toBeInTheDocument();
    expect(api.testConnection).toHaveBeenLastCalledWith({
      host: '127.0.0.1', port: 7000, deviceSource: 'simulator', model: 'Lambda 35 Peak',
    });
    await user.clear(port);
    await user.type(port, '7001');
    expect(dialog.queryByDisplayValue('SIM-A')).not.toBeInTheDocument();
    expect(dialog.getByRole('status')).toHaveTextContent('连接参数已变更');
    await user.click(dialog.getByRole('button', { name: '新增仪器' }));
    await waitFor(() => expect(api.register).toHaveBeenCalledWith(expect.objectContaining({
      model: 'Lambda 35 Peak', tier: 'mid-range', displayName: 'Phoenix 模拟器',
      port: 7001, deviceSource: 'simulator', verificationId: undefined,
    })));
    expect(await screen.findByRole('button', { name: '验证连接 Phoenix 模拟器' })).toBeEnabled();
  });

  it('requires disconnecting the current instrument before opening a test connection', async () => {
    const api = {
      list: vi.fn<InstrumentApiClient['list']>().mockResolvedValue([]),
      select: vi.fn(), register: vi.fn(), update: vi.fn(), testConnection: vi.fn(), setDefault: vi.fn(), archive: vi.fn(),
    };
    const user = userEvent.setup();
    renderPanel(api, 'another-instrument');
    await user.click(screen.getByRole('button', { name: '新增仪器' }));
    const dialog = within(screen.getByRole('dialog'));
    expect(dialog.getByRole('button', { name: '测试连接' })).toBeDisabled();
    expect(dialog.getByRole('status')).toHaveTextContent('请先断开当前仪器');
  });

  it('edits a registration without exposing or submitting its enabled state', async () => {
    const api = {
      list: vi.fn<InstrumentApiClient['list']>().mockResolvedValue([{ ...simulator, isEnabled: false }]),
      update: vi.fn<InstrumentApiClient['update']>().mockResolvedValue(simulator),
      select: vi.fn(), register: vi.fn(), testConnection: vi.fn(), setDefault: vi.fn(), archive: vi.fn(),
    };
    const user = userEvent.setup();
    renderPanel(api);
    await user.click(await screen.findByRole('button', { name: /更多操作/ }));
    await user.click(screen.getByRole('menuitem', { name: '编辑' }));
    const dialog = within(screen.getByRole('dialog', { name: '编辑仪器' }));
    expect(dialog.queryByRole('checkbox', { name: '已启用' })).not.toBeInTheDocument();
    expect(dialog.getByRole('checkbox', { name: '模拟器' })).toBeChecked();
    await user.click(dialog.getByRole('button', { name: '保存仪器' }));
    await waitFor(() => expect(api.update).toHaveBeenCalledOnce());
    expect(api.update.mock.calls[0][1]).not.toHaveProperty('isEnabled');
  });
});
