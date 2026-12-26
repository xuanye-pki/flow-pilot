import { queryOptions } from '@tanstack/react-query';
import type { FlowPilotApiClient } from './acquisitionApi';

export const acquisitionQueryKeys = {
  list: ['acquisitions', 'list'] as const,
  status: ['acquisitions', 'status'] as const,
  instruments: ['instruments', 'list'] as const,
  all: (acquisitionId: string) => ['acquisition', acquisitionId] as const,
  detail: (acquisitionId: string) => ['acquisition', acquisitionId, 'detail'] as const,
  spectrum: (acquisitionId: string) => ['acquisition', acquisitionId, 'spectrum'] as const,
  preview: (acquisitionId: string) => ['acquisition', acquisitionId, 'preview'] as const,
  artifact: (acquisitionId: string, artifactId?: string | null) =>
    ['acquisition', acquisitionId, 'artifact', artifactId ?? null] as const,
};

export function createAcquisitionQueries(api: FlowPilotApiClient) {
  return {
    list: () =>
      queryOptions({
        queryKey: acquisitionQueryKeys.list,
        queryFn: () => api.listAcquisitions(50, 0),
        retry: false,
      }),
    status: () =>
      queryOptions({
        queryKey: acquisitionQueryKeys.status,
        queryFn: () => api.getSystemStatus(),
        retry: false,
      }),
    detail: (acquisitionId: string) =>
      queryOptions({
        queryKey: acquisitionQueryKeys.detail(acquisitionId),
        queryFn: () => api.getAcquisition(acquisitionId),
      }),
    spectrum: (acquisitionId: string) =>
      queryOptions({
        queryKey: acquisitionQueryKeys.spectrum(acquisitionId),
        queryFn: () => api.getSpectrum(acquisitionId),
      }),
    artifact: (acquisitionId: string, artifactId?: string | null) =>
      queryOptions({
        queryKey: acquisitionQueryKeys.artifact(acquisitionId, artifactId),
        enabled: Boolean(artifactId),
        queryFn: () => api.getArtifactInfo(acquisitionId),
      }),
  };
}
