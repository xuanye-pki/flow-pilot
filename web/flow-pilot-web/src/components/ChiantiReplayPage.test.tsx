import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { ChiantiReplayPage } from './ChiantiReplayPage';
import type { ChiantiRun } from '../types/chiantiReplay';

const api = vi.hoisted(() => ({
  definition: vi.fn(), samples: vi.fn(), results: vi.fn(), run: vi.fn(), confirm: vi.fn(), result: vi.fn(),
}));
vi.mock('../services/apiClient', async importOriginal => ({
  ...await importOriginal<typeof import('../services/apiClient')>(),
  createChiantiReplayApiClient: () => api,
}));

it('restores preparation, gates the confirmation and displays the registered spectrum', async () => {
  const user = userEvent.setup();
  const sample = { sampleId: 'sample', number: 'W-045', name: 'Chianti' };
  const plan = {
    name: 'Chianti', steps: [], scan: { startWavelengthNm: 780, endWavelengthNm: 380, intervalNm: 1 },
    binding: { spectrumStepId: 'scan', spectrumOutput: 'sp', pathLengthMm: 2, wavelengthsNm: [420, 520, 620], algorithmVersion: 'v1' },
    simulatorSource: 'fixture',
  };
  const now = '2026-12-01T00:00:00Z';
  const workflow = { versionId: 'method', revision: 1, publishedAtUtc: now, plan };
  const waiting: ChiantiRun = {
    runId: 'run', sample, workflow, state: 'AwaitingPreparation', steps: [], failureReason: null,
    acquisitionId: null, scanOutput: null, result: null,
    preparation: { waitId: 'wait', reason: 'Prepare sample', waitingSinceUtc: now, confirmedAtUtc: null, operatorName: null },
  };
  const spectrum = { acquisitionId: 'acq', operationId: 'op', artifactId: 'spectrum', pointCount: 401 };
  const completed: ChiantiRun = {
    ...waiting, state: 'Completed', acquisitionId: 'acq', scanOutput: { spectrum, simulatorSource: 'fixture' },
    result: { ...spectrum, resultId: 'result', calculationId: 'calc', simulatorSource: 'fixture', contentSha256: 'hash',
      pathLengthMm: 2, algorithmVersion: 'v1', colourIntensity: 7.6999999798964485, registeredAtUtc: now },
  };
  api.definition.mockResolvedValue({ draft: plan, published: workflow });
  api.samples.mockResolvedValue([sample]);
  api.results.mockResolvedValueOnce([]).mockResolvedValue([{ sample, revision: 1, resultId: 'result', registeredAtUtc: now }]);
  api.run.mockResolvedValueOnce(waiting).mockResolvedValue(completed);
  api.confirm.mockResolvedValue({ ...waiting, state: 'Scanning' });
  api.result.mockResolvedValue(completed);
  history.replaceState(null, '', '/chianti-replay?run=run');
  render(<ChiantiReplayPage />);
  const submit = await screen.findByRole('button', { name: '确认准备并扫描' });
  await user.type(screen.getByLabelText('准备确认人'), ' Lin ');
  expect(submit).toBeDisabled();
  for (const check of screen.getAllByRole('checkbox')) await user.click(check);
  await user.click(submit);
  expect(api.confirm).toHaveBeenCalledWith('run', 'Lin');
  await screen.findByRole('heading', { name: '结果登记' });
  await user.click(screen.getByText('结果历史（1）'));
  await user.click(screen.getByRole('button', { name: /W-045/ }));
  const article = await screen.findByRole('article');
  expect(within(article).getByText('7.6999999798964485')).toBeInTheDocument();
  expect(within(article).getByRole('link', { name: /下载原始光谱/ })).toHaveAttribute('href', '/api/acquisitions/acq/sp');
  await user.click(screen.getByRole('button', { name: '分析下一份样品' }));
  expect(screen.getByRole('heading', { name: '选择样品' })).toBeInTheDocument();
  expect(location.search).toBe('');
});
