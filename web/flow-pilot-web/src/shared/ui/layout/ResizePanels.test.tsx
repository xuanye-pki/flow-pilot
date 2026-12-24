import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Panel } from 'react-resizable-panels';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { PanelToggle, ResizeGroup, ResizeHandle, useWorkspacePanels } from './ResizePanels';

function WorkspaceFixture() {
  const panels = useWorkspacePanels('editor', true);
  return (
    <div>
      <PanelToggle side="left" name="Navigation" open={panels.leftOpen} onToggle={panels.toggleLeft} />
      <ResizeGroup {...panels.groupProps}>
        {panels.leftOpen && (
          <>
            <Panel panelRef={panels.left} id="left" defaultSize={220}>
              <div>Nav Panel</div>
            </Panel>
            <ResizeHandle />
          </>
        )}
        <Panel id="main">
          <div>Main Panel</div>
        </Panel>
        <ResizeHandle />
        <Panel panelRef={panels.right} id="right" defaultSize={280}>
          <div>Right Panel</div>
        </Panel>
      </ResizeGroup>
    </div>
  );
}

describe('ResizePanels', () => {
  beforeEach(() => {
    localStorage.clear();
  });

  it('toggles left panel and persists open state to localStorage', async () => {
    const user = userEvent.setup();
    render(<WorkspaceFixture />);

    expect(screen.getByText('Nav Panel')).toBeInTheDocument();
    const toggle = screen.getByRole('button', { name: 'Hide Navigation' });
    expect(toggle).toHaveAttribute('aria-expanded', 'true');

    await user.click(toggle);
    expect(screen.queryByText('Nav Panel')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Show Navigation' })).toHaveAttribute('aria-expanded', 'false');
    expect(localStorage.getItem('flow-pilot.panel.editor-left-open')).toBe('false');
  });

  it('degrades safely when localStorage throws', async () => {
    const user = userEvent.setup();
    const getSpy = vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    const setSpy = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    try {
      render(<WorkspaceFixture />);
      expect(screen.getByText('Nav Panel')).toBeInTheDocument();
      await user.click(screen.getByRole('button', { name: 'Hide Navigation' }));
      expect(screen.queryByText('Nav Panel')).not.toBeInTheDocument();
    } finally {
      getSpy.mockRestore();
      setSpy.mockRestore();
    }
  });
});
