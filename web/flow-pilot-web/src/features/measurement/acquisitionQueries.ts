import { queryOptions } from '@tanstack/react-query';
import type { FlowPilotApiClient } from './acquisitionApi';

export const acquisitionQueryKeys = {
  all: (acquisitionId: string) => ['acquisition', acquisitionId] as const,
  detail: (acquisitionId: string) => ['acquisition', acquisitionId, 'detail'] as const,
  spectrum: (acquisitionId: string) => ['acquisition', acquisitionId, 'spectrum'] as const,
  artifact: (acquisitionId: string, artifactId?: string | null) =>
    ['acquisition', acquisitionId, 'artifact', artifactId ?? null] as const,
};

export function createAcquisitionQueries(api: FlowPilotApiClient) {
  return {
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
