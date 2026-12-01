export interface ChiantiSample {
  sampleId: string;
  number: string;
  name: string;
}

export interface ChiantiStep {
  id: string;
  name: string;
}

interface ChiantiPlan {
  name: string;
  steps: ChiantiStep[];
  scan: {
    startWavelengthNm: number;
    endWavelengthNm: number;
    intervalNm: number;
  };
  binding: {
    spectrumStepId: string;
    spectrumOutput: string;
    pathLengthMm: number;
    wavelengthsNm: number[];
    algorithmVersion: string;
  };
  simulatorSource: string;
}

export interface ChiantiVersion {
  versionId: string;
  revision: number;
  publishedAtUtc: string;
  plan: ChiantiPlan;
}

export interface ChiantiDefinition {
  draft: ChiantiPlan;
  published: ChiantiVersion | null;
}

export interface ChiantiRun {
  runId: string;
  sample: ChiantiSample;
  workflow: ChiantiVersion;
  state: 'AwaitingPreparation' | 'Scanning' | 'Calculating' | 'Completed' | 'Failed';
  failureReason: string | null;
  acquisitionId: string | null;
  scanOutput: {
    simulatorSource: string;
    spectrum: {
      acquisitionId: string;
      artifactId: string;
      operationId: string;
      pointCount: number;
    };
  } | null;
  steps: { step: ChiantiStep; state: string }[];
  preparation: {
    waitId: string;
    reason: string;
    waitingSinceUtc: string;
    confirmedAtUtc: string | null;
    operatorName: string | null;
  };
  result: {
    resultId: string;
    calculationId: string;
    acquisitionId: string;
    artifactId: string;
    operationId: string;
    contentSha256: string;
    simulatorSource: string;
    pointCount: number;
    pathLengthMm: number;
    algorithmVersion: string;
    colourIntensity: number;
    registeredAtUtc: string;
  } | null;
}

export interface ChiantiHistoryItem {
  resultId: string;
  runId: string;
  sample: ChiantiSample;
  revision: number;
  registeredAtUtc: string;
}
