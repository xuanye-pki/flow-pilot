import { useState } from 'react';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { MethodAccessories } from '../domain/methodAccessories';
import { MethodAccessoriesWorkspace, type AccessoryPane } from './MethodAccessoriesWorkspace';

function Harness({ initialAccessories }: { initialAccessories?: MethodAccessories | null }) {
  const [selected, setSelected] = useState<AccessoryPane>('cellChanger');
  const [accessories, setAccessories] = useState<MethodAccessories>(initialAccessories ?? {});
  return (
    <MethodAccessoriesWorkspace
      available={['cellChanger', 'autoSampler', 'peltier', 'sipper', 'stirrer']}
      selected={selected}
      onSelect={setSelected}
      accessories={accessories}
      cellCounts={[8]}
      samplerCapability={{
        models: [{ model: 'S23', trayPositions: [60, 90] }],
        minProbeDepthMm: 0,
        maxProbeDepthMm: 152,
        minDurationSeconds: 0,
        maxDurationSeconds: 9999,
      }}
      temperature={{ controllerKind: 'Routine', linkedCellChangerSlotCounts: [] }}
      fluidicCapability={{
        sipperAvailable: true,
        sipperPumpSpeed: { minRpm: 0.01, maxRpm: 100 },
        stirrerSpeeds: ['Stop', 'Low', 'Medium', 'High'],
      }}
      readOnly={false}
      fieldErrors={{}}
      focusRef={() => () => undefined}
      onCellChangerChange={(linearCellChanger) => setAccessories((prev) => ({ ...prev, linearCellChanger }))}
      onAutoSamplerChange={(legacyAutoSampler) => setAccessories((prev) => ({ ...prev, legacyAutoSampler }))}
      onPeltierChange={(peltier) => setAccessories((prev) => ({ ...prev, peltier }))}
      onSipperChange={(sipper) => setAccessories((prev) => ({ ...prev, sipper }))}
      onStirrerChange={(stirrer) => setAccessories((prev) => ({ ...prev, stirrer }))}
    />
  );
}

describe('MethodAccessoriesWorkspace', () => {
  it('renders vertical selector rail with all 5 accessories, switches panes, shows live summaries, and enforces holder/autosampler conflict', async () => {
    const user = userEvent.setup();
    render(<Harness />);

    expect(screen.getByRole('heading', { level: 2, name: 'Accessories' })).toBeVisible();
    const rail = within(screen.getByRole('group', { name: 'Accessory selection' }));
    expect(rail.getByRole('button', { name: /Cell Changer/i })).toHaveAttribute('aria-pressed', 'true');
    expect(rail.getByRole('button', { name: /AutoSampler/i })).toBeVisible();
    expect(rail.getByRole('button', { name: /Peltier/i })).toBeVisible();
    expect(rail.getByRole('button', { name: /Sipper/i })).toBeVisible();
    expect(rail.getByRole('button', { name: /Magnetic Stirrer/i })).toBeVisible();

    await user.click(rail.getByRole('switch', { name: 'Enable Cell Changer' }));
    expect(rail.getByText('8+1 · 8/8 active')).toBeVisible();
    expect(rail.getByRole('switch', { name: 'Enable AutoSampler' })).toBeDisabled();

    await user.click(rail.getByRole('button', { name: /AutoSampler/i }));
    expect(screen.getByText(/Disable Linear Cell Changer and linked PTCK first/i)).toBeVisible();

    await user.click(rail.getByRole('switch', { name: 'Enable Cell Changer' }));
    expect(rail.getByRole('switch', { name: 'Enable AutoSampler' })).toBeEnabled();

    await user.click(rail.getByRole('button', { name: /Sipper/i }));
    expect(screen.getByRole('heading', { level: 3, name: 'Sipper' })).toBeVisible();
    expect(screen.queryByRole('heading', { level: 3, name: 'Magnetic Stirrer' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Enable Sipper' }));
    expect(rail.getByRole('switch', { name: 'Enable Sipper' })).toBeChecked();

    await user.click(rail.getByRole('button', { name: /Magnetic Stirrer/i }));
    expect(screen.getByRole('heading', { level: 3, name: 'Magnetic Stirrer' })).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Enable Magnetic Stirrer' }));
    expect(rail.getByRole('switch', { name: 'Enable Magnetic Stirrer' })).toBeChecked();
  });
});
