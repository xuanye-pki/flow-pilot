import { createJsonRequester } from '../../../../web/flow-pilot-web/src/infrastructure/http/jsonRequest';
import type {
  ChiantiDefinition,
  ChiantiHistoryItem,
  ChiantiRun,
  ChiantiSample,
  ChiantiVersion,
} from './types/chiantiReplay';

export function createChiantiReplayApiClient(fetchImpl: typeof fetch = fetch) {
  const requestJson = createJsonRequester(fetchImpl);
  const base = '/api/chianti-replay';

  function post<T>(path: string, body: object) {
    return requestJson<T>(base + path, { method: 'POST', body: JSON.stringify(body) });
  }

  return {
    definition: () => requestJson<ChiantiDefinition>(base + '/definition'),
    publish: () => post<ChiantiVersion>('/publish', {}),
    samples: () => requestJson<ChiantiSample[]>(base + '/samples'),
    createSample: (number: string, name: string) => post<ChiantiSample>('/samples', { number, name }),
    start: (sampleId: string, versionId: string) => post<ChiantiRun>('/runs', { sampleId, versionId }),
    run: (id: string) => requestJson<ChiantiRun>(base + '/runs/' + encodeURIComponent(id)),
    confirm: (id: string, operatorName: string) =>
      post<ChiantiRun>('/runs/' + encodeURIComponent(id) + '/confirm-preparation', { operatorName }),
    results: () => requestJson<ChiantiHistoryItem[]>(base + '/results'),
    result: (id: string) => requestJson<ChiantiRun>(base + '/results/' + encodeURIComponent(id)),
  };
}
