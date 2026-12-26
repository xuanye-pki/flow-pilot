import type {
  AcquisitionSpectrumResult,
  SpectrumChunkStagedHubEvent,
  SpectrumPoint,
} from './acquisitionTypes';

export interface IndexedSpectrumPreview {
  acquisitionId: string;
  xUnit: string;
  yUnit: string;
  pointsByIndex: Map<number, SpectrumPoint>;
  totalReceivedPoints: number;
}

export function materializeIndexedPreview(buffer: IndexedSpectrumPreview): AcquisitionSpectrumResult {
  const orderedIndices = Array.from(buffer.pointsByIndex.keys()).sort((a, b) => a - b);
  const points = orderedIndices.map((index) => buffer.pointsByIndex.get(index)!);
  return {
    acquisitionId: buffer.acquisitionId,
    artifactId: null,
    isPartial: true,
    pointCount: Math.max(buffer.totalReceivedPoints, points.length),
    xUnit: buffer.xUnit,
    yUnit: buffer.yUnit,
    points,
  };
}

export function seedIndexedPreview(persisted: AcquisitionSpectrumResult): IndexedSpectrumPreview {
  const pointsByIndex = new Map<number, SpectrumPoint>();
  for (let i = 0; i < persisted.points.length; i += 1) {
    pointsByIndex.set(i, persisted.points[i]);
  }
  return {
    acquisitionId: persisted.acquisitionId,
    xUnit: persisted.xUnit || 'nm',
    yUnit: persisted.yUnit || 'A',
    pointsByIndex,
    totalReceivedPoints: Math.max(persisted.pointCount, persisted.points.length),
  };
}

export function mergePreviewChunk(
  current: IndexedSpectrumPreview | undefined,
  persistedBaseline: AcquisitionSpectrumResult | null | undefined,
  evt: SpectrumChunkStagedHubEvent,
  fallbackUnit: string,
): { buffer: IndexedSpectrumPreview; result: AcquisitionSpectrumResult } {
  let base: IndexedSpectrumPreview;
  if (current && current.acquisitionId === evt.acquisitionId) {
    base = {
      ...current,
      pointsByIndex: new Map(current.pointsByIndex),
    };
  } else if (persistedBaseline && persistedBaseline.acquisitionId === evt.acquisitionId) {
    base = seedIndexedPreview(persistedBaseline);
  } else {
    base = {
      acquisitionId: evt.acquisitionId,
      xUnit: 'nm',
      yUnit: fallbackUnit,
      pointsByIndex: new Map<number, SpectrumPoint>(),
      totalReceivedPoints: 0,
    };
  }

  for (let i = 0; i < evt.points.length; i += 1) {
    const idx = evt.startIndex + i;
    if (idx >= 0) {
      base.pointsByIndex.set(idx, evt.points[i]);
    }
  }

  base.yUnit = evt.yUnit ?? base.yUnit;
  base.totalReceivedPoints = Math.max(
    base.totalReceivedPoints,
    evt.totalReceivedPoints,
    base.pointsByIndex.size,
  );

  return { buffer: base, result: materializeIndexedPreview(base) };
}

export function reconcilePreviewWithAuthoritative(
  current: IndexedSpectrumPreview,
  persisted: AcquisitionSpectrumResult,
): { buffer: IndexedSpectrumPreview; result: AcquisitionSpectrumResult } {
  const pointsByIndex = new Map(current.pointsByIndex);
  for (let i = 0; i < persisted.points.length; i += 1) {
    pointsByIndex.set(i, persisted.points[i]);
  }
  const buffer: IndexedSpectrumPreview = {
    acquisitionId: current.acquisitionId,
    xUnit: persisted.xUnit || current.xUnit,
    yUnit: persisted.yUnit || current.yUnit,
    pointsByIndex,
    totalReceivedPoints: Math.max(
      current.totalReceivedPoints,
      persisted.pointCount,
      pointsByIndex.size,
    ),
  };
  return { buffer, result: materializeIndexedPreview(buffer) };
}
