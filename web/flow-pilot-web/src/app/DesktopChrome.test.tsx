import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { DesktopChrome, isWailsWindow } from './DesktopChrome';

const host = vi.hoisted(() => ({
  IsMaximised: vi.fn(async () => false),
  Minimise: vi.fn(async () => {}),
  ToggleMaximise: vi.fn(async () => {}),
  Close: vi.fn(async () => {}),
}));
vi.mock('@wailsio/runtime', () => ({ Window: host }));

it('keeps browser and independent demo routes separate from the desktop host', () => {
  expect(isWailsWindow(new URL('http://127.0.0.1:5173/?host=wails'))).toBe(false);
  expect(isWailsWindow(new URL('http://wails.localhost:5173/?demo=workflow'))).toBe(false);
  expect(isWailsWindow(new URL('http://wails.localhost:5173/?host=wails'))).toBe(true);
});

it('dispatches native controls and reflects the host window state', async () => {
  const user = userEvent.setup();
  render(<DesktopChrome area="controls" />);
  const controls = screen.getByRole('group', { name: '窗口控制' });
  await waitFor(() => expect(host.IsMaximised).toHaveBeenCalled());
  host.IsMaximised.mockResolvedValue(true);
  await user.click(within(controls).getByRole('button', { name: '最大化' }));
  expect(await within(controls).findByRole('button', { name: '还原窗口' })).toBeInTheDocument();
  expect(host.ToggleMaximise).toHaveBeenCalledOnce();
  await user.click(within(controls).getByRole('button', { name: '最小化' }));
  expect(host.Minimise).toHaveBeenCalledOnce();
  await user.click(within(controls).getByRole('button', { name: '关闭窗口' }));
  expect(host.Close).toHaveBeenCalledOnce();
});

it('routes menu items through existing document callbacks', async () => {
  const user = userEvent.setup();
  const closeDocument = vi.fn();
  render(<DesktopChrome area="menu" closeDocument={closeDocument} />);
  await user.click(screen.getByRole('button', { name: '文件' }));
  await user.click(screen.getByRole('menuitem', { name: '关闭当前文档' }));
  expect(closeDocument).toHaveBeenCalledOnce();
});
