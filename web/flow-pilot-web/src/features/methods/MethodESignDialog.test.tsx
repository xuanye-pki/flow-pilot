import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { MethodESignDialog, type MethodESignRequest } from './MethodESignDialog';

const lockRequest: MethodESignRequest = {
  action: 'lock',
  actionLabel: 'Lock Method',
  description: 'Lock "UV Scan" v1 as read-only for controlled execution and review.',
  methodName: 'UV Scan',
  methodVersion: 1,
};

describe('MethodESignDialog', () => {
  it('validates required actor name and reason and displays pre-security notice', async () => {
    const user = userEvent.setup();
    const onConfirm = vi.fn(async () => true);
    const onClose = vi.fn();

    render(
      <MethodESignDialog
        request={lockRequest}
        onClose={onClose}
        onConfirm={onConfirm}
      />,
    );

    expect(screen.getByText(/Pre-security audit event/i)).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Confirm' }));
    expect(screen.getByRole('alert')).toHaveTextContent('Actor name is required.');
    expect(onConfirm).not.toHaveBeenCalled();

    await user.type(screen.getByRole('textbox', { name: /Actor name/i }), '  alice  ');
    await user.click(screen.getByRole('button', { name: 'Confirm' }));
    expect(screen.getByRole('alert')).toHaveTextContent('Reason is required.');
    expect(onConfirm).not.toHaveBeenCalled();

    await user.type(screen.getByRole('textbox', { name: /Reason/i }), '  Ready for QA  ');
    await user.click(screen.getByRole('button', { name: 'Confirm' }));

    await waitFor(() => expect(onConfirm).toHaveBeenCalledTimes(1));
    expect(onConfirm).toHaveBeenCalledWith(expect.objectContaining({
      actorName: 'alice',
      reason: 'Ready for QA',
      requestId: expect.any(String),
    }));
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('keeps dialog open and shows serverError when confirmation fails', async () => {
    const user = userEvent.setup();
    const onConfirm = vi.fn(async () => false);
    const onClose = vi.fn();

    const { rerender } = render(
      <MethodESignDialog
        request={lockRequest}
        onClose={onClose}
        onConfirm={onConfirm}
      />,
    );

    await user.type(screen.getByRole('textbox', { name: /Actor name/i }), 'bob');
    await user.type(screen.getByRole('textbox', { name: /Reason/i }), 'Locking for run');
    await user.click(screen.getByRole('button', { name: 'Confirm' }));

    await waitFor(() => expect(onConfirm).toHaveBeenCalledTimes(1));
    expect(onClose).not.toHaveBeenCalled();

    rerender(
      <MethodESignDialog
        request={lockRequest}
        serverError="Lifecycle version conflict"
        onClose={onClose}
        onConfirm={onConfirm}
      />,
    );
    expect(screen.getByRole('alert')).toHaveTextContent('Lifecycle version conflict');
  });

  it('disables actions while busy', () => {
    render(
      <MethodESignDialog
        request={lockRequest}
        busy
        onClose={vi.fn()}
        onConfirm={vi.fn(async () => true)}
      />,
    );

    expect(screen.getByRole('button', { name: 'Cancel' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Recording…' })).toBeDisabled();
    expect(screen.getByRole('textbox', { name: /Actor name/i })).toBeDisabled();
    expect(screen.getByRole('textbox', { name: /Reason/i })).toBeDisabled();
  });
});
