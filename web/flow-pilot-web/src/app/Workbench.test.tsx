import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { Workbench } from './Workbench';
import { createHttpApiClient } from '../features/measurement/acquisitionApi';
import { SpectrumPlot, spectrumDisplaySeries } from '../features/measurement/SpectrumPlot';

it('opens only the workflow designer in offline mode without contacting the acquisition API', async () => {
  const fetchAcquisition = vi.fn<typeof fetch>();
  render(<Workbench offlineWorkflow apiClient={createHttpApiClient(fetchAcquisition)} />);

  expect(await screen.findByRole('toolbar', { name: '工作流命令' }, { timeout: 10_000 })).toBeInTheDocument();
  const sidebar = within(screen.getByRole('complementary', { name: '工作区导航' }));
  expect(await sidebar.findByRole('group', { name: '节点库' })).toBeInTheDocument();
  const activity = within(screen.getByRole('navigation', { name: '工作台活动栏' }));
  const workflowButton = activity.getByRole('button', { name: '打开工作流设计器' });
  const collapseButton = activity.getByRole('button', { name: '收起系统导航' });
  expect(activity.getAllByRole('button')).toEqual([workflowButton, collapseButton]);
  expect(workflowButton).toHaveAttribute('aria-pressed', 'true');
  expect(activity.getByText('工作流')).toBeInTheDocument();
  expect(activity.queryByText('实验室')).not.toBeInTheDocument();
  expect(activity.queryByText('设备与系统')).not.toBeInTheDocument();
  const tabs = within(screen.getByRole('tablist', { name: '工作台文档' }));
  const workflowTab = tabs.getByRole('tab', { name: '工作流设计器' });
  expect(tabs.getAllByRole('tab')).toEqual([workflowTab]);
  expect(workflowTab).toHaveAttribute('aria-selected', 'true');
  expect(fetchAcquisition).not.toHaveBeenCalled();
}, 15_000);

it('toggles and persists the system sidebar collapse state via button and Ctrl+B', async () => {
  localStorage.removeItem('flow-pilot-sidebar-collapsed-v1');
  const user = userEvent.setup();
  render(<Workbench offlineWorkflow />);
  await screen.findByRole('toolbar', { name: '工作流命令' }, { timeout: 10_000 });

  const sidebar = screen.getByRole('navigation', { name: '工作台活动栏' });
  expect(sidebar).not.toHaveAttribute('data-collapsed');
  expect(within(sidebar).getByText('工作流')).toBeInTheDocument();

  await user.click(within(sidebar).getByRole('button', { name: '收起系统导航' }));
  expect(sidebar).toHaveAttribute('data-collapsed', 'true');
  expect(within(sidebar).queryByText('工作流')).not.toBeInTheDocument();
  expect(localStorage.getItem('flow-pilot-sidebar-collapsed-v1')).toBe('true');

  fireEvent.keyDown(window, { key: 'b', ctrlKey: true });
  expect(sidebar).not.toHaveAttribute('data-collapsed');
  expect(within(sidebar).getByText('工作流')).toBeInTheDocument();
  expect(localStorage.getItem('flow-pilot-sidebar-collapsed-v1')).toBe('false');
  localStorage.removeItem('flow-pilot-sidebar-collapsed-v1');
}, 15_000);

it('keeps the offline workflow as the only document when saving or discarding its draft on close', async () => {
  const user = userEvent.setup();
  render(<Workbench offlineWorkflow />);
  const field = () => screen.getByRole('textbox', { name: '节点名称' });
  const close = () => user.click(screen.getByRole('button', { name: '关闭 工作流设计器' }));
  const confirm = async (name: string) => {
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  };

  fireEvent.change(await screen.findByRole('textbox', { name: '节点名称' }, { timeout: 10_000 }), { target: { value: '可见光扫描 V1' } });
  await close();
  await confirm('保存并关闭');
  expect(field()).toHaveValue('可见光扫描 V1');

  fireEvent.change(field(), { target: { value: '未保存节点名称' } });
  await close();
  await confirm('取消关闭');
  expect(field()).toHaveValue('未保存节点名称');
  await close();
  await confirm('放弃更改');
  expect(field()).toHaveValue('可见光扫描 V1');
  expect(screen.getAllByRole('tab', { name: '工作流设计器' })).toHaveLength(1);
}, 15_000);

it('leaves missing samples and wavelength gaps visible in the plot', () => {
  const points = [
    { wavelengthNm: 452, signalValue: 0.42 },
    { wavelengthNm: 451, signalValue: null },
    { wavelengthNm: 449, signalValue: 0 },
  ];
  expect(spectrumDisplaySeries(points, 1)).toEqual([[452, 0.42], [451, null], [450, null], [449, 0]]);
  expect(points).toHaveLength(3);
});

it('keeps the original discrete coordinate pairs and preserves non-finite signals as gaps', () => {
  expect(spectrumDisplaySeries([
    { wavelengthNm: 599.94, signalValue: 0.1125 },
    { wavelengthNm: 598.03, signalValue: Number.NaN },
    { wavelengthNm: 595.98, signalValue: 0.2891 },
  ], 2)).toEqual([[599.94, 0.1125], [598.03, null], [595.98, 0.2891]]);
});

it('shows an empty state before any spectrum data is available', () => {
  render(<SpectrumPlot points={[]} />);
  expect(screen.getByText('暂无光谱数据')).toBeInTheDocument();
});

it('renders the brand logo image instead of an icon fallback in the workbench header', async () => {
  render(<Workbench offlineWorkflow />);
  await screen.findByRole('toolbar', { name: '工作流命令' }, { timeout: 5_000 });
  const mark = document.querySelector('.wb-mark');
  expect(mark).not.toBeNull();
  const logo = mark?.querySelector('img');
  expect(logo).not.toBeNull();
  expect(mark?.querySelector('img')?.getAttribute('src')).toBeTruthy();
  expect(mark?.querySelector('svg')).toBeNull();
});

it('replaces the top desktop menu bar with the instrument status readout area', async () => {
  render(<Workbench offlineWorkflow />);
  await screen.findByRole('toolbar', { name: '工作流命令' }, { timeout: 5_000 });
  const banner = document.querySelector<HTMLElement>('header.wb-top');
  expect(banner).not.toBeNull();
  expect(within(banner!).queryByRole('navigation', { name: '桌面菜单' })).not.toBeInTheDocument();
  expect(within(banner!).getByRole('status', { name: '仪器状态' })).toBeInTheDocument();
});
