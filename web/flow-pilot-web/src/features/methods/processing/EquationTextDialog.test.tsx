import { useState } from 'react';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import type { EquationTextDraft } from '../methodEditorStore';
import { EquationTextDialog } from './EquationTextDialog';
import { newProcessingStep } from './processingChains';

function fixture() {
  const step = newProcessingStep('Equation', []);
  step.equation = { kind: 'Formula', text: '2', operands: [{ name: 'Alpha', shape: 'Scalar', scope: 'Sample' }] };
  const draft: EquationTextDraft = {
    chain: 'preProcessChain', step, configuration: { preProcessChain: [step], postProcessChain: [] },
    methodId: 'method', editSeq: 0, draftVersion: 1, processingRevision: null,
    originalText: '2', text: '2', visible: true,
  };
  const finish = vi.fn();
  function Harness() {
    const [state, setState] = useState(draft);
    return <EquationTextDialog draft={state} active onEdit={(text) => setState({ ...state, text })} onFinish={finish} />;
  }
  const modal = () => within(screen.getByRole('dialog', { name: 'Edit Formula separately' }));
  const confirm = () => within(screen.getByRole('dialog', { name: 'Discard separate Formula changes?' }));
  render(<Harness />);
  return { user: userEvent.setup(), finish, modal, confirm };
}

describe('separate Formula dialog', () => {
  it('dismisses an open operand suggestion before showing the dirty discard confirmation', async () => {
    const { modal, confirm, user, finish } = fixture();
    const input = modal().getByRole('textbox', { name: 'Formula' });
    await user.click(input);
    await user.keyboard('[[');
    expect(modal().getByRole('option', { name: '[Alpha]' })).toBeInTheDocument();
    await user.keyboard('{Escape}');
    expect(modal().queryByRole('listbox')).not.toBeInTheDocument();
    expect(finish).not.toHaveBeenCalled();
    await user.keyboard('{Escape}');
    await user.click(confirm().getByRole('button', { name: 'Keep editing' }));
    const restored = await screen.findByRole('dialog', { name: 'Edit Formula separately' });
    expect(input).toHaveValue('2[]');
    await user.click(within(restored).getByRole('button', { name: 'Cancel' }));
    await user.click(confirm().getByRole('button', { name: 'Discard' }));
    expect(finish.mock.calls).toEqual([[false]]);
  });

  it('closes an unchanged edit without confirmation and does not offer variable renames', async () => {
    const { modal, user, finish } = fixture();
    expect(modal().getByText(/Inputs: Alpha/)).toBeInTheDocument();
    expect(modal().getAllByRole('textbox')).toHaveLength(1);
    await user.click(modal().getByRole('button', { name: 'Cancel' }));
    expect(finish.mock.calls).toEqual([[false]]);
  });
});
