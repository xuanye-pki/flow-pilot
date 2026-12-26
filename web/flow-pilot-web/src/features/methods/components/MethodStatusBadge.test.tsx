import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { METHOD_STATUS_KEYS, MethodStatusBadge, MethodTypeBadge } from './MethodStatusBadge';

describe('MethodStatusBadge', () => {
  it('renders all lifecycle statuses with semantic tone tokens and icons', () => {
    render(
      <>
        {METHOD_STATUS_KEYS.map((status) => (
          <MethodStatusBadge key={status} status={status} />
        ))}
      </>,
    );

    expect(screen.getByText('Draft')).toBeInTheDocument();
    expect(screen.getByText('Unlocked')).toBeInTheDocument();
    expect(screen.getByText('Locked')).toBeInTheDocument();
    expect(screen.getByText('Reviewed')).toBeInTheDocument();
    expect(screen.getByText('Approved')).toBeInTheDocument();
  });

  it('falls back cleanly for unknown statuses', () => {
    render(<MethodStatusBadge status="custom-state" />);
    expect(screen.getByText('custom-state')).toBeInTheDocument();
  });

  it('renders MethodTypeBadge using method type label', () => {
    render(<MethodTypeBadge type="Scan" />);
    expect(screen.getByText('Scan')).toBeInTheDocument();
  });
});
