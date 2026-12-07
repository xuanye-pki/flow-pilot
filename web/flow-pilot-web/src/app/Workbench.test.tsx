import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it } from 'vitest';
import { QueryClient } from '@tanstack/react-query';
import { Workbench } from './Workbench';
import { createMockRuntime } from '../features/measurement/mockMeasurement';
import { SpectrumPlot, spectrumDisplaySeries } from '../features/measurement/SpectrumPlot';

it('retains independent demo drafts and handles save, discard and cancel without exposing execution', async () => {
  const user = userEvent.setup();
  render(<Workbench simulationOnly />);
  const navigation = within(screen.getByRole('navigation', { name: '测量演示' }));
  const field = () => within(screen.getByRole('tabpanel')).getByRole('spinbutton', { name: '起始波长 (nm)' });

  expect(await screen.findByRole('button', { name: '执行测量' }, { timeout: 5_000 })).toBeDisabled();
  const activity = within(screen.getByRole('navigation', { name: '工作台活动栏' }));
  expect(activity.getByRole('button', { name: '打开测量演示' })).toHaveAttribute('aria-pressed', 'true');
  expect(within(screen.getByRole('tabpanel')).getByRole('region', { name: '样品表' })).toBeInTheDocument();
  expect(within(screen.getByRole('complementary', { name: '检查器' })).getByRole('spinbutton', { name: '起始波长 (nm)' })).toBe(field());
  fireEvent.change(field(), { target: { value: '700' } });
  expect(field()).toHaveValue(700);
  await user.click(navigation.getByRole('button', { name: 'TASK-002' }));
  expect(field()).toHaveValue(850);
  await user.click(navigation.getByRole('button', { name: 'TASK-001' }));
  expect(screen.getAllByRole('tab')).toHaveLength(2);
  expect(field()).toHaveValue(700);

  await user.click(screen.getByRole('button', { name: '关闭 TASK-001' }));
  await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: '取消关闭' }));
  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  expect(field()).toHaveValue(700);
  await user.click(screen.getByRole('button', { name: '关闭 TASK-001' }));
  await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: '保存并关闭' }));
  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  expect(screen.getByRole('tab', { name: 'TASK-002' })).toHaveAttribute('aria-selected', 'true');

  await user.click(navigation.getByRole('button', { name: 'TASK-001' }));
  expect(field()).toHaveValue(700);
  fireEvent.change(field(), { target: { value: '900' } });
  await user.click(screen.getByRole('button', { name: '关闭 TASK-001' }));
  await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: '放弃更改' }));
  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  await user.click(navigation.getByRole('button', { name: 'TASK-001' }));
  expect(field()).toHaveValue(700);
}, 12_000);

it('keeps a failed close on its original draft when another document is active', async () => {
  const user = userEvent.setup();
  render(<Workbench simulationOnly />);
  const field = () => within(screen.getByRole('tabpanel')).getByRole('spinbutton', { name: '起始波长 (nm)' });

  await screen.findByRole('spinbutton', { name: '起始波长 (nm)' });
  fireEvent.change(field(), { target: { value: '100' } });
  await user.click(within(screen.getByRole('navigation', { name: '测量演示' })).getByRole('button', { name: 'TASK-002' }));
  fireEvent.change(field(), { target: { value: '710' } });

  await user.click(screen.getByRole('button', { name: '关闭 TASK-001' }));
  const dialog = screen.getByRole('dialog');
  expect(within(dialog).getByText('保存 TASK-001 的草稿？')).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: '保存并关闭' }));

  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  expect(screen.getByRole('tab', { name: 'TASK-001' })).toHaveAttribute('aria-selected', 'true');
  expect(screen.getByRole('alert')).toHaveTextContent('输入两个不同的波长');
  expect(field()).toHaveValue(100);
  await user.click(screen.getByRole('tab', { name: 'TASK-002' }));
  expect(field()).toHaveValue(710);
  fireEvent.keyDown(field(), { key: 's', ctrlKey: true });
  await waitFor(() => expect(within(screen.getByRole('tabpanel')).getByText('TASK-002 · 草稿版本 2')).toBeInTheDocument());
}, 12_000);

it('opens the workflow designer in the shared workbench and retains its draft across tabs and close actions', async () => {
  const user = userEvent.setup();
  render(<Workbench simulationOnly />);
  const activity = within(screen.getByRole('navigation', { name: '工作台活动栏' }));
  const openWorkflow = activity.getByRole('button', { name: '打开工作流设计器' });
  const sidebar = within(screen.getByRole('complementary', { name: '工作区导航' }));
  const tabs = within(screen.getByRole('tablist', { name: '工作台文档' }));
  const field = () => screen.getByRole('spinbutton', { name: '起始波长 (nm)' });

  expect(sidebar.getAllByRole('navigation')).toEqual([sidebar.getByRole('navigation', { name: '测量演示' })]);
  await user.click(openWorkflow);
  expect(await screen.findByRole('toolbar', { name: '工作流命令' }, { timeout: 5_000 })).toBeInTheDocument();
  expect(await sidebar.findByRole('group', { name: '节点库' })).toBeInTheDocument();
  expect(sidebar.queryByRole('navigation', { name: '测量演示' })).not.toBeInTheDocument();
  expect(tabs.getByRole('tab', { name: '工作流设计器' })).toHaveAttribute('aria-selected', 'true');
  fireEvent.change(field(), { target: { value: '770' } });

  await user.click(tabs.getByRole('tab', { name: 'TASK-001' }));
  expect(sidebar.getByRole('button', { name: 'TASK-001' })).toHaveAttribute('aria-current', 'page');
  expect(sidebar.queryByRole('group', { name: '节点库' })).not.toBeInTheDocument();
  await user.click(openWorkflow);
  await user.click(openWorkflow);
  expect(tabs.getAllByRole('tab')).toHaveLength(2);
  expect(field()).toHaveValue(770);

  const closeWorkflow = screen.getByRole('button', { name: '关闭 工作流设计器' });
  await user.click(closeWorkflow);
  await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: '保存并关闭' }));
  await waitFor(() => expect(tabs.queryByRole('tab', { name: '工作流设计器' })).not.toBeInTheDocument());
  await user.click(openWorkflow);
  expect(await screen.findByRole('spinbutton', { name: '起始波长 (nm)' })).toHaveValue(770);

  fireEvent.change(field(), { target: { value: '760' } });
  await user.click(screen.getByRole('button', { name: '关闭 工作流设计器' }));
  await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: '放弃更改' }));
  await waitFor(() => expect(tabs.queryByRole('tab', { name: '工作流设计器' })).not.toBeInTheDocument());
  await user.click(openWorkflow);
  expect(await screen.findByRole('spinbutton', { name: '起始波长 (nm)' })).toHaveValue(770);
}, 12_000);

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

it('captures a demo save after the active cell editor has committed', async () => {
  const runtime = createMockRuntime(new QueryClient());
  const store = runtime.session('TASK-001');
  let complete = () => {};
  runtime.registerEditor('TASK-001', () => new Promise<void>((resolve) => { complete = resolve; }));

  const save = runtime.save('TASK-001');
  store.getState().update((draft) => ({ ...draft, from: '700' }));
  complete();

  expect(await save).toBe(true);
  expect(store.getState().base).toMatchObject({ revision: 2, draft: { from: '700' } });
});

it('renders the brand logo image instead of an icon fallback in the workbench header', async () => {
  render(<Workbench simulationOnly />);
  await screen.findByRole('button', { name: '执行测量' }, { timeout: 5_000 });
  const mark = document.querySelector('.wb-mark');
  expect(mark).not.toBeNull();
  const logo = mark?.querySelector('img');
  expect(logo).not.toBeNull();
  expect(logo?.getAttribute('src')).toBeTruthy();
  expect(mark?.querySelector('svg')).toBeNull();
});
